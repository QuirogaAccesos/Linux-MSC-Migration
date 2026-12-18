#nullable disable
using Parso.Utils;
using Serilog;
using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Parso.Controllers.CardPayment.Verizon
{
    /// <summary>
    ///  Closes the terminal's batch once a day, unattended.
    ///
    ///  Evertec's ECR documentation puts the batch close on the integrator: the terminal does
    ///  not do it on its own. An open batch keeps growing, and once it is full the terminal
    ///  starts rejecting sales with "MUST SETTLE." - at a parking kiosk that means every car
    ///  at the barrier is declined until someone notices and settles by hand.
    ///
    ///  The schedule is deliberately expressed as "overdue since", not "fire at 23:59". A kiosk
    ///  gets restarted, loses power, or is simply switched off overnight; a timer that only
    ///  fires while the app happens to be running at one exact minute would silently skip
    ///  precisely the days it is most needed. Instead the date of the last successful settle is
    ///  kept on disk and compared against the most recent scheduled time that has already
    ///  passed, so a machine that comes back up at 7am settles yesterday's batch straight away.
    /// </summary>
    internal static class AutoSettle
    {

        private static readonly object _startLock = new object();
        private static Timer _timer;   // held in a static field so it is not collected

        private const int CheckIntervalSeconds = 60;

        // A terminal that is switched off, or a batch that refuses to close, would otherwise be
        // retried every minute all night and bury the log under ~1.400 identical errors a day.
        private static DateTime _retryNotBefore = DateTime.MinValue;

        // Insistir hasta la mañana no arregla nada y esconde el problema: si el cierre no sale
        // en unos cuantos intentos, no va a salir. Medido el 2026-11-03: 26 intentos entre las
        // 00:15 y las 07:00, todos con el mismo error. Se cuenta por ocurrencia, de modo que
        // rendirse esta noche no impide intentarlo mañana.
        private static DateTime _failedOccurrence = DateTime.MinValue;
        private static int _failedAttempts;
        private static DateTime _abandonedOccurrence = DateTime.MinValue;

        /// <summary>Starts the daily check, once per process. Does nothing when the feature is
        /// switched off in configuration, which is also what happens when the key is missing -
        /// an installation that deploys this build without touching its appsettings.json keeps
        /// behaving exactly as before.</summary>
        public static void Start(Action settle)
        {
            lock (_startLock)
            {
                if (_timer != null)
                {
                    return;
                }

                if (!IsEnabled())
                {
                    Log.Information("Verizon/ECR automatic settle is off (CardReader:Verizon:AutoSettle).");
                    return;
                }

                var scheduled = ScheduledTime();
                Log.Information("Verizon/ECR automatic settle is on, scheduled for "
                    + scheduled.ToString(@"hh\:mm") + " every day.");

                // First run on a machine that has never settled: record today as the baseline
                // instead of settling right away. Deploying a new build is not a reason to
                // close somebody's batch in the middle of the afternoon.
                if (ReadLastSettle() == null)
                {
                    WriteLastSettle(DateTime.Now);
                    Log.Information("No previous settle on record; today is taken as the starting point.");
                }

                _timer = new Timer(_ => Tick(settle), null,
                    TimeSpan.Zero, TimeSpan.FromSeconds(CheckIntervalSeconds));
            }
        }

        private static void Tick(Action settle)
        {
            var due = DateTime.MinValue;
            try
            {
                if (!IsEnabled())
                {
                    return;
                }

                due = MostRecentOccurrencePassed(DateTime.Now, ScheduledTime());
                var last = ReadLastSettle();

                if (last != null && last.Value >= due)
                {
                    return;   // already settled for this occurrence
                }

                // A sale in flight owns the terminal. Skipping simply leaves the settle overdue,
                // so the next tick - a minute later - tries again.
                if (VerizonPaymentManager.IsSaleInFlight)
                {
                    Log.Debug("Settle is due but a sale is in progress; will try again shortly.");
                    return;
                }

                if (_abandonedOccurrence == due)
                {
                    return;   // ya se agotaron los intentos de este cierre; se espera al siguiente
                }

                if (DateTime.Now < _retryNotBefore)
                {
                    return;   // an attempt failed recently; wait before trying again
                }

                Log.Information("Verizon/ECR settle is due (scheduled " + due.ToString("yyyy-MM-dd HH:mm")
                    + ", last settle " + (last == null ? "never" : last.Value.ToString("yyyy-MM-dd HH:mm")) + ").");

                settle();

                WriteLastSettle(DateTime.Now);
                _failedAttempts = 0;
            }
            catch (Exception ex)
            {
                // Never let this kill the timer: a settle that fails tonight must still be
                // attempted on the next tick, and a broken batch close must never take the
                // payment application down with it.
                var gap = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_SETTLE_RETRY_MINUTES;
                _retryNotBefore = DateTime.Now.AddMinutes(gap);

                if (_failedOccurrence != due)
                {
                    _failedOccurrence = due;
                    _failedAttempts = 0;
                }
                _failedAttempts++;

                var maxAttempts = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_SETTLE_MAX_ATTEMPTS;

                if (maxAttempts > 0 && _failedAttempts >= maxAttempts)
                {
                    // Se deja de intentar hasta el cierre de mañana. El lote queda ABIERTO: eso
                    // es lo que hay que arreglar a mano, y por eso el mensaje lo dice asi de
                    // claro. Insistir toda la noche solo llenaba el log y daba la impresion de
                    // que algo se estaba haciendo.
                    _abandonedOccurrence = due;

                    Log.Error(ex, "Verizon/ECR automatic settle failed " + _failedAttempts
                        + " times for the " + due.ToString("yyyy-MM-dd HH:mm")
                        + " close; giving up until the next scheduled time. THE BATCH IS STILL"
                        + " OPEN - settle it by hand, or the terminal will start answering"
                        + " MUST SETTLE.");
                }
                else
                {
                    Log.Error(ex, "Verizon/ECR automatic settle failed (attempt " + _failedAttempts
                        + (maxAttempts > 0 ? " of " + maxAttempts : "")
                        + "); it stays due and will be retried in " + gap + " minutes.");
                }
            }
        }

        /// <summary>The last time the scheduled hour came around on or before <paramref name="now"/>:
        /// today's if it has already passed, otherwise yesterday's.</summary>
        internal static DateTime MostRecentOccurrencePassed(DateTime now, TimeSpan scheduled)
        {
            var today = now.Date + scheduled;
            return now >= today ? today : today.AddDays(-1);
        }

        private static bool IsEnabled()
        {
            return ProjectConstants.Instance.CARD_PAYMENT_VERIZON_AUTO_SETTLE;
        }

        internal static TimeSpan ScheduledTime()
        {
            var configured = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_AUTO_SETTLE_TIME;
            TimeSpan parsed;
            if (!string.IsNullOrEmpty(configured)
                && TimeSpan.TryParseExact(configured.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }

            if (!string.IsNullOrEmpty(configured))
            {
                Log.Warning("CardReader:Verizon:AutoSettleTime is not a valid HH:mm value ('"
                    + configured + "'); falling back to 23:59.");
            }

            return new TimeSpan(23, 59, 0);
        }

        private static string FilePath()
        {
            return VerizonPaymentManager.StateFilePath(ProjectConstants.Instance.CARD_PAYMENT_VERIZON_SETTLE_FILE, "verizon-last-settle.txt");
        }

        private static DateTime? ReadLastSettle()
        {
            try
            {
                var path = FilePath();
                if (!File.Exists(path))
                {
                    return null;
                }

                DateTime stored;
                if (DateTime.TryParseExact(File.ReadAllText(path).Trim(), "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out stored))
                {
                    return stored;
                }

                Log.Warning("The Verizon/ECR settle file at " + path + " is unreadable; treating it as never settled.");
            }
            catch (Exception ex)
            {
                Log.Warning("Could not read the Verizon/ECR settle file. " + ex.Message);
            }

            return null;
        }

        private static void WriteLastSettle(DateTime when)
        {
            try
            {
                File.WriteAllText(FilePath(), when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                // The settle itself already succeeded. Losing the record only means it may be
                // attempted again, which is harmless - the terminal answers that there is no
                // open batch.
                Log.Warning("Could not record the Verizon/ECR settle date. " + ex.Message);
            }
        }
    }
}
