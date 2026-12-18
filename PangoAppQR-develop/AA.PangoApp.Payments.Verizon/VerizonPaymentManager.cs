using AA.PangoApp.Payments.Interface;
using AA.PangoApp.Payments.Interface.Dtos;
using log4net;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AA.PangoApp.Payments.Verizon
{
    /// <summary>
    ///  Payment provider for the Verizon/Evertec datafono, driven through Evertec's
    ///  "ECR API" (see: ECR API Documentation 01.01.10.postman_collection.json). The terminal is
    ///  reached over IP (host:port, default port 2030), not over a serial COM port, so ComPort/Bauds
    ///  on GeneratePaymentRequest are unused here - Verizon-specific connection settings are read
    ///  from AppSettings instead, following the same convention AMP/GlobalCom use for their own
    ///  provider-specific settings.
    /// </summary>
    public class VerizonPaymentManager : PaymentManagerAbstract
    {
        private static readonly ILog log = LogManager.GetLogger("VerizonPaymentManager");

        // The ECR session_id from /logon is valid for multiple transactions, so it is cached
        // for the lifetime of the process instead of logging on before every sale.
        private static readonly object _sessionLock = new object();
        private static string _sessionId = null;
        private static readonly object _referenceLock = new object();

        // How many sales are on the terminal right now. The daily batch close reads this to
        // stay out of the way, and a sale reads _settleInFlight for the same reason going the
        // other way: the terminal takes one command at a time.
        private static int _salesInFlight;
        private static volatile bool _settleInFlight;

        /// <summary>True while a sale is on the terminal.</summary>
        internal static bool IsSaleInFlight
        {
            get { return Interlocked.CompareExchange(ref _salesInFlight, 0, 0) > 0; }
        }

        public VerizonPaymentManager()
        {
            // TerminalController caches one provider instance for the life of the process
            // (PaymentProcessorService), and only builds this one when PaymentProcessor is
            // "Verizon" - so this is the natural place to start the daily batch close, and it
            // never runs on an AMP or GlobalCom installation.
            AutoSettle.Start(RunSettle);
        }
        // -1 means "not read from disk yet"; NextReference loads it on first use.
        private static int _lastReference = -1;

        /// <summary>Que hacer con el "reference" de la proxima venta. Lo pone quien pide el
        /// cobro y solo se usa durante la certificacion de Evertec; vacio es lo normal.</summary>
        private static string _referenceMode;

        public override GeneratePaymentResponse ProcessPayment(GeneratePaymentRequest request)
        {
            CurrentReaderStatus = CurrentReaderStatus.Idle;

            string host = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-Host"];
            int port = int.Parse(ConfigurationManager.AppSettings["PaymentProcessor-Verizon-Port"] ?? "2030");
            string apiKey = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-ApiKey"];
            string terminalId = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-TerminalId"];
            string stationNumber = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-StationNumber"] ?? "1";
            string cashierId = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-CashierId"] ?? "0001";
            string receiptOutput = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-ReceiptOutput"] ?? "html";

            int timeoutInSeconds = int.Parse(ConfigurationManager.AppSettings["PaymentProcessor-Verizon-PurchaseTimeout"] ?? "60");
            if (request.TimeoutInSeconds > 0)
            {
                timeoutInSeconds = request.TimeoutInSeconds;
            }

            // TerminalController passes paymentAttempt.ShowTime as TimeoutInSeconds (e.g. 30s
            // from Pango's "showTime" template param, meant to control how long the "waiting
            // for card" screen is shown - not how long to wait for the datafono). That's fine
            // for AMP/GlobalCom, which poll for a result, but /sale here is a single blocking
            // HTTP call: cutting it early risks abandoning a charge the terminal is still
            // processing, with no way to know afterwards whether it went through. So Verizon
            // enforces its own floor regardless of what ShowTime says.
            int minTimeoutInSeconds = int.Parse(ConfigurationManager.AppSettings["PaymentProcessor-Verizon-MinPurchaseTimeout"] ?? "70");
            if (timeoutInSeconds < minTimeoutInSeconds)
            {
                timeoutInSeconds = minTimeoutInSeconds;
            }

            log.Debug("Transaction Type: Sale for " + request.Amount.ToString("N2"));
            log.Debug("Host: " + host + ":" + port + " Terminal: " + terminalId);

            var client = new EcrClient(host, port, apiKey, timeoutInSeconds);

            // Instruccion que viene desde arriba solo durante la certificacion.
            _referenceMode = request.ReferenceMode;

            // A batch close may have just started. Rather than letting the terminal reject the
            // sale - which at a kiosk means a driver stuck at the barrier - wait briefly for it
            // to finish. A settle takes seconds.
            WaitForSettleToFinish();

            Interlocked.Increment(ref _salesInFlight);
            try
            {
                EnsureSession(client, terminalId, stationNumber, cashierId);

                CurrentReaderStatus = CurrentReaderStatus.WaitingForCard;

                var result = DoSale(client, terminalId, stationNumber, cashierId, receiptOutput, request.Amount);

                CurrentReaderStatus = CurrentReaderStatus.Idle;

                return result;
            }
            catch (Exception ex)
            {
                log.Error("Error occured when processing the Verizon/ECR payment - " + ex.Message, ex);
                CurrentReaderStatus = CurrentReaderStatus.InError;

                // The session may be stale or the terminal may have been rebooted; drop the
                // cached session_id so the next attempt starts with a fresh logon.
                lock (_sessionLock)
                {
                    _sessionId = null;
                }

                return new GeneratePaymentResponse
                {
                    TransactionApproved = false,
                    TransactionStatus = (int)ProcessPaymentStatus.Error,
                    TransactionNumber = "",
                    HasError = true,
                    ErrorMessage = "Verizon-ERR#" + ex.Message,
                    UIErrorMessage = "Communication error with the payment terminal.",
                    Data = null,
                };
            }
            finally
            {
                Interlocked.Decrement(ref _salesInFlight);
            }
        }

        private static void WaitForSettleToFinish()
        {
            var limit = (int)ParseDecimalSetting("PaymentProcessor-Verizon-SettleWaitSeconds", 90m);

            for (var waited = 0; _settleInFlight && waited < limit; waited++)
            {
                if (waited == 0)
                {
                    log.Info("A batch close is running; holding the sale until it finishes.");
                }
                Thread.Sleep(1000);
            }
        }

        /// <summary>Closes the terminal's batch. Called by AutoSettle on its schedule; see that
        /// class for why the schedule works the way it does.</summary>
        private static void RunSettle()
        {
            string host = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-Host"];
            int port = int.Parse(ConfigurationManager.AppSettings["PaymentProcessor-Verizon-Port"] ?? "2030");
            string apiKey = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-ApiKey"];
            string terminalId = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-TerminalId"];
            string stationNumber = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-StationNumber"] ?? "1";
            string cashierId = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-CashierId"] ?? "0001";
            int timeout = (int)ParseDecimalSetting("PaymentProcessor-Verizon-SettleTimeout", 120m);

            _settleInFlight = true;
            try
            {
                var client = new EcrClient(host, port, apiKey, timeout);
                var manager = new VerizonPaymentManager();

                Func<JObject> enviarCierre = () =>
                {
                    // Same logon the sales use; the cached session is reused when it is still good.
                    manager.EnsureSessionForSettle(client, terminalId, stationNumber, cashierId);

                    string sessionId;
                    lock (_sessionLock)
                    {
                        sessionId = _sessionId;
                    }

                    return client.Post("settle", new
                    {
                        terminal_id = terminalId,
                        station_number = stationNumber,
                        cashier_id = cashierId,
                        reference = NextReference(),
                        session_id = sessionId,
                        receipt_output = "NO",   // nobody is at the kiosk to take a settlement slip
                    }, timeout);
                };

                var response = enviarCierre();

                // The same recovery the sales have had all along, which the settle was missing:
                // the session expires on its own, and the app is not the only thing that logs on
                // to the terminal. Without this the stale session_id stayed cached and every
                // retry failed the same way - measured on 2026-11-03, when the nightly close
                // failed 26 times between 00:15 and 07:00 and the batch never closed.
                // Resending is safe: the terminal rejects these before it touches the batch.
                if (IsStaleSessionRejection(response))
                {
                    log.Warn("Verizon/ECR rejected the settle with '" + (string)response["response_message"]
                        + "'. Renewing the session and retrying once.");

                    lock (_sessionLock)
                    {
                        _sessionId = null;
                    }

                    response = enviarCierre();
                }

                var approvalCode = (string)response["approval_code"];
                var message = ((string)response["response_message"] ?? "").Trim();

                if (string.Equals(approvalCode, "00", StringComparison.OrdinalIgnoreCase))
                {
                    log.Info("Verizon/ECR batch closed. " + response.ToString(Newtonsoft.Json.Formatting.None));
                }
                else if (IsNothingToSettle(message))
                {
                    // A quiet day is not a failure. The terminal answers "NO TRANSACTIONS." when
                    // the batch is already empty (measured against the real terminal), and the
                    // goal - no open batch left over - is exactly what we wanted. Treating it as
                    // an error would log one every night the kiosk sold nothing, and leave the
                    // close permanently due, retrying until morning.
                    log.Info("Verizon/ECR had no open batch to close: " + message);
                }
                else
                {
                    // Surfaced as an error so it shows up in the log review: a batch that will
                    // not close is what eventually stops the kiosk taking cards.
                    throw new InvalidOperationException("The terminal did not close the batch: "
                        + message + " (approval_code " + approvalCode + ")");
                }
            }
            finally
            {
                _settleInFlight = false;
            }
        }

        /// <summary>The receipts to print for this sale, in printing order. This mirrors the
        /// run Evertec certified: the customer copy first, unless it is an ATH Movil sale which
        /// never gets one, and then the merchant copy - which IS printed for ATH Movil too.
        /// Both come straight from the terminal; anything it did not return is left out rather
        /// than printed blank. Null means there is nothing to print at all.</summary>
        private static string[] BuildReceiptTexts(VerizonReceiptData receiptData)
        {
            var textos = new List<string>();

            if (CustomerReceipt.ShouldPrint(receiptData))
            {
                var cliente = CustomerReceipt.Compose(receiptData);
                if (!string.IsNullOrEmpty(cliente))
                {
                    textos.Add(cliente);
                }
            }
            else
            {
                log.Debug("Verizon/ECR: no Customer Copy for this transaction (ATH Movil).");
            }

            if (CustomerReceipt.ShouldPrintMerchantCopy())
            {
                var comercio = CustomerReceipt.ComposeMerchant(receiptData);
                if (!string.IsNullOrEmpty(comercio))
                {
                    textos.Add(comercio);
                }
                else
                {
                    log.Warn("A Merchant Copy was requested but the terminal returned none - check PaymentProcessor-Verizon-ReceiptOutput.");
                }
            }

            return textos.Count == 0 ? null : textos.ToArray();
        }

        /// <summary>Whether the terminal is saying there was simply nothing in the batch. Both
        /// wordings have been seen: "NO TRANSACTIONS." from the terminal itself, and "NO BATCH
        /// TO SETTLE." Neither is a problem to fix.</summary>
        private static bool IsNothingToSettle(string message)
        {
            var m = (message ?? "").Trim();
            return m.StartsWith("NO TRANSACTIONS", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("NO BATCH", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>EnsureSession is an instance method only because the sale path happens to
        /// call it that way; the session it manages is static. This exposes it to the static
        /// settle path without changing the sale path.</summary>
        private void EnsureSessionForSettle(EcrClient client, string terminalId, string stationNumber, string cashierId)
        {
            EnsureSession(client, terminalId, stationNumber, cashierId);
        }

        private void EnsureSession(EcrClient client, string terminalId, string stationNumber, string cashierId)
        {
            lock (_sessionLock)
            {
                if (!string.IsNullOrEmpty(_sessionId))
                {
                    return;
                }

                var reference = NextReference();

                var logonBody = new
                {
                    terminal_id = terminalId,
                    station_number = stationNumber,
                    cashier_id = cashierId,
                    reference = reference,
                };

                var response = client.Post("logon", logonBody);

                var approvalCode = (string)response["approval_code"];
                if (approvalCode != "00")
                {
                    var message = (string)response["response_message"] ?? "Logon rejected by terminal.";
                    throw new Exception("Logon failed: " + message);
                }

                _sessionId = (string)response["session_id"];
                log.Info("Verizon/ECR logon OK, session_id=" + _sessionId);
            }
        }

        private GeneratePaymentResponse DoSale(EcrClient client, string terminalId, string stationNumber, string cashierId, string receiptOutput, decimal amount)
        {
            string reference;
            var response = PostSale(client, terminalId, stationNumber, cashierId, receiptOutput, amount, out reference);

            // EcrClient deliberately turns the terminal's HTTP error bodies into plain JSON, so a
            // rejection for a dead session arrives looking like an ordinary declined sale and the
            // stale session_id would be reused forever - every payment failing until someone
            // restarts the app. Renewing the session and sending the sale once more is safe here:
            // the terminal rejects these before it ever reads the card, so nothing was charged.
            if (IsStaleSessionRejection(response))
            {
                log.Warn("Verizon/ECR rejected the sale with '" + (string)response["response_message"]
                    + "'. Renewing the session and retrying once.");

                lock (_sessionLock)
                {
                    _sessionId = null;
                }

                EnsureSession(client, terminalId, stationNumber, cashierId);
                response = PostSale(client, terminalId, stationNumber, cashierId, receiptOutput, amount, out reference);
            }

            return MapSaleResponse(response, reference);
        }

        /// <summary>The two response_message values Evertec documents for a session the terminal
        /// no longer accepts (both come back under the generic "ZY" code, which it also uses for
        /// ordinary outcomes like DECLINED or MUST SETTLE - so the message is what identifies
        /// them, not the code).</summary>
        private static bool IsStaleSessionRejection(JObject response)
        {
            var message = ((string)response["response_message"] ?? "").Trim();

            return message.StartsWith("NOT LOGGED ON", StringComparison.OrdinalIgnoreCase)
                || message.StartsWith("INVALID SESSION ID", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Builds and sends one /sale. Each call takes a fresh reference, so a retry
        /// never collides with the previous attempt ("INVALID REFERENCE NUM ALREADY IN USE").</summary>
        private JObject PostSale(EcrClient client, string terminalId, string stationNumber, string cashierId, string receiptOutput, decimal amount, out string reference)
        {
            string sessionId;
            lock (_sessionLock)
            {
                sessionId = _sessionId;
            }

            reference = NextReference();
            var amountText = amount.ToString("F2", CultureInfo.InvariantCulture);

            // Rates live in config so a change in the IVU doesn't need a rebuild; the defaults
            // are Puerto Rico's current 10.5% state + 1% municipal.
            var stateTaxRate = ParseDecimalSetting("PaymentProcessor-Verizon-StateTaxRate", 10.5m);
            var cityTaxRate = ParseDecimalSetting("PaymentProcessor-Verizon-CityTaxRate", 1m);

            decimal baseAmount, stateTax, cityTax;
            ComputeTaxBreakdown(amount, stateTaxRate, cityTaxRate, out baseAmount, out stateTax, out cityTax);

            var saleBody = new
            {
                terminal_id = terminalId,
                station_number = stationNumber,
                cashier_id = cashierId,
                reference = reference,
                // Evertec's certification feedback: every /sale Request must include this
                // field (blank is fine - they only require it present, and this manager
                // has no "previous reference" concept to chain to anyway).
                last_reference = "",
                receipt_email = "no",
                process_cashback = "no",
                amounts = new
                {
                    total = amountText,
                    // The terminal composes the printed receipt from these fields, so sending
                    // the breakdown as zeros made it print "AMOUNT: $0.00" with the charge only
                    // on the TOTAL line. The fee is tax-inclusive, so the breakdown is derived
                    // backwards from it. "tip" is intentionally omitted (not just zeroed) -
                    // merchants with tip disabled on their Evertec config reject any sale that
                    // includes the field at all, even at "0.00" (confirmed against a real
                    // terminal: "TIP DISABLED CALL PROVIDER.").
                    base_state_tax = baseAmount.ToString("F2", CultureInfo.InvariantCulture),
                    // Reduced tax covers specific goods (prepared food and the like), never parking.
                    base_reduced_tax = "0.00",
                    state_tax = stateTax.ToString("F2", CultureInfo.InvariantCulture),
                    reduced_tax = "0.00",
                    city_tax = cityTax.ToString("F2", CultureInfo.InvariantCulture),
                },
                receipt_output = receiptOutput,
                manual_entry_indicator = "no",
                session_id = sessionId,
            };

            return PostSaleWatchingStatus(client, saleBody, terminalId, stationNumber, cashierId, sessionId);
        }

        /// <summary>Sends the /sale while watching /status next to it, the way Evertec's own
        /// reference client does.
        ///
        /// Their model is a watchdog, not a deadline. /status is a long poll: the terminal holds
        /// the request open and answers only when it has something to report, with
        /// approval_code "ST" meaning "still working" (measured against the real terminal: it
        /// took 16-19 seconds to answer, carrying messages like "TAP INSERT OR SWIPE CARD."").
        /// Every answer resets the clock, so a sale can take as long as the customer needs and
        /// only a terminal that has genuinely gone quiet trips the timeout.
        ///
        /// One long blocking call - what this used to be - cannot tell those apart: it abandons
        /// a live sale at the deadline, and still waits the whole time for a terminal that died
        /// in the first second.</summary>
        private JObject PostSaleWatchingStatus(EcrClient client, object saleBody, string terminalId, string stationNumber, string cashierId, string sessionId)
        {
            var silenceTimeout = (int)ParseDecimalSetting("PaymentProcessor-Verizon-StatusTimeout", 32m);
            var hardCeiling = (int)ParseDecimalSetting("PaymentProcessor-Verizon-SaleMaxSeconds", 600m);

            var sale = Task.Factory.StartNew(() => client.Post("sale", saleBody, hardCeiling));

            var lastProgressTicks = DateTime.UtcNow.Ticks;

            // The long poll paces itself, so this loop carries no delay of its own - exactly how
            // the reference client drives it.
            var watcher = Task.Factory.StartNew(() =>
            {
                while (!sale.IsCompleted)
                {
                    if (TryReadStatus(client, terminalId, stationNumber, cashierId, sessionId, silenceTimeout))
                    {
                        Interlocked.Exchange(ref lastProgressTicks, DateTime.UtcNow.Ticks);
                    }
                    else
                    {
                        // A failed poll is not proof the terminal is gone (it answers /status with
                        // a plain-text 500 when no transaction is in flight, for instance). Pause
                        // briefly and let the silence timer be what decides.
                        Thread.Sleep(1000);
                    }
                }
            });

            while (!sale.Wait(500))
            {
                var lastProgress = new DateTime(Interlocked.Read(ref lastProgressTicks), DateTimeKind.Utc);
                var silence = (DateTime.UtcNow - lastProgress).TotalSeconds;

                if (silence >= silenceTimeout)
                {
                    // The /sale task keeps its own ceiling; what matters here is that the caller
                    // stops waiting on a terminal that has stopped reporting.
                    throw new TimeoutException("The terminal stopped reporting progress for "
                        + (int)silence + "s while the sale was in flight.");
                }
            }

            try
            {
                return sale.Result;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        }

        /// <summary>One /status long poll. True means the terminal reported something - "ST"
        /// while it works, or a final code as the sale wraps up - and either way it is alive.
        /// False means the poll gave nothing back, which on its own proves nothing.</summary>
        private static bool TryReadStatus(EcrClient client, string terminalId, string stationNumber, string cashierId, string sessionId, int timeoutSeconds)
        {
            try
            {
                var response = client.Post("status", new
                {
                    terminal_id = terminalId,
                    station_number = stationNumber,
                    cashier_id = cashierId,
                    session_id = sessionId,
                }, timeoutSeconds);

                var code = (string)response["approval_code"];
                if (string.Equals(code, "ST", StringComparison.OrdinalIgnoreCase))
                {
                    log.Debug("Verizon/ECR still working: " + (string)response["response_message"]);
                }

                return !string.IsNullOrEmpty(code);
            }
            catch (Exception ex)
            {
                log.Debug("Verizon/ECR status poll gave nothing back: " + ex.Message);
                return false;
            }
        }

        private GeneratePaymentResponse MapSaleResponse(JObject response, string reference)
        {
            var approvalCode = (string)response["approval_code"];
            var responseMessage = (string)response["response_message"] ?? "";

            bool approved = approvalCode == "00" &&
                responseMessage.IndexOf("APPROVED", StringComparison.OrdinalIgnoreCase) >= 0;

            var traceNumber = (string)response["trace_number"];
            var invoiceNumber = (string)response["invoice_number"];

            // The terminal returns both finished copies here when we ask for them. The kiosk
            // is unattended, so only the Customer Copy is ever printed; the Merchant Copy is
            // still carried in XmlData for diagnostics.
            string receiptHtml = null, customerHtml = null;
            var receiptToken = response["receipt_output"];
            if (receiptToken != null)
            {
                if (receiptToken.Type == JTokenType.Object)
                {
                    receiptHtml = (string)receiptToken["merchant"];
                    customerHtml = (string)receiptToken["customer"];
                }
                else
                {
                    receiptHtml = receiptToken.ToString();
                }
            }

            var data = new Dictionary<string, string>();
            foreach (var property in response.Properties())
            {
                data[property.Name] = property.Value.Type == JTokenType.Object || property.Value.Type == JTokenType.Array
                    ? property.Value.ToString(Newtonsoft.Json.Formatting.None)
                    : (string)property.Value;
            }

            // Built once: the provider is what decides whether there is a receipt to print
            // and what it says, so the caller never has to know an Evertec rule.
            var receiptData = approved ? BuildReceiptData(response, customerHtml, receiptHtml) : null;
            var receiptTexts = approved ? BuildReceiptTexts(receiptData) : null;

            return new GeneratePaymentResponse
            {
                TransactionApproved = approved,
                TransactionStatus = (int)(approved ? ProcessPaymentStatus.Approved : ProcessPaymentStatus.Denied),
                TransactionNumber = !string.IsNullOrEmpty(invoiceNumber) ? invoiceNumber : reference,
                // Leave null (not the short numeric "reference") when the terminal didn't
                // return a trace_number - which happens on early rejections that never got to
                // card processing (timeout, tip disabled, invalid terminal, etc.). When it IS
                // present it's real but only 6 digits (e.g. "000047") - pad it to 9 characters
                // so it's never too short either. Either way this satisfies
                // TerminalController.ProcessPaymentToApi's ticketId.Substring(0, 8/9), which
                // assumes at least 9 chars and only guards against null/empty, not "too short".
                // Null still falls back to that code's own Guid.NewGuid(), which is exactly the
                // case it's designed for; a padded trace_number keeps the real value (as the
                // tail) while guaranteeing the length that code needs.
                TransactionId = string.IsNullOrEmpty(traceNumber) ? null : traceNumber.PadLeft(9, '0'),
                Data = data,
                XmlData = receiptHtml,
                HasError = !approved,
                ErrorMessage = approved
                    ? "Verizon-00#Successful"
                    : "Verizon-" + (approvalCode ?? "ERR") + "#" + responseMessage,
                UIErrorMessage = approved ? "Payment Approved Successful" : responseMessage,
                // Null, not false, on a decline: there is no Verizon receipt at all then,
                // which is the "provider has no receipt of its own" case the caller falls
                // back from. False is reserved for an approved sale that Evertec says must
                // not get a Customer Copy.
                PrintProviderReceipts = approved ? (receiptTexts != null) : (bool?)null,
                ReceiptTexts = receiptTexts,
            };
        }

        /// <summary>Builds the Customer Copy receipt data straight from the real /sale
        /// response - every value here is what the datafono actually returned, nothing is
        /// invented. CustomerReceipt turns it into the text that gets printed. Mirrors
        /// AA.Pango.Payments.Verizon.CertConsole's BuildReceiptData (same field mapping,
        /// validated against the Evertec Pre-lite certification).</summary>
        private static VerizonReceiptData BuildReceiptData(JObject response, string customerHtml, string merchantHtml)
        {
            var emv = response["emv_data"] as JObject;

            return new VerizonReceiptData
            {
                CustomerCopyText = ReceiptHtml.ToPlainText(customerHtml),
                MerchantCopyText = ReceiptHtml.ToPlainText(merchantHtml),
                Host = (string)response["payment_host"],
                Batch = Pad6((string)response["batch_number"]),
                TerminalIdMasked = MaskId((string)response["terminal_id"]),
                MerchantIdMasked = MaskId((string)response["merchant_id"]),
                CardBinType = (string)response["card_bin_type"],
                PanCardNumber = MaskPan((string)response["pan_card_number"]),
                EntryType = MapEntryType((string)response["entry_type"]),
                PinOrCardAcceptor = (string)response["card_acceptor_id"],
                AuthCode = (string)response["authorization_code"],
                Invoice = (string)response["invoice_number"],
                Trace = (string)response["trace_number"],
                Reference = Pad6((string)response["reference"]),
                Amount = ParseDecimal(response["amounts"]?["base_state_tax"]) + ParseDecimal(response["amounts"]?["base_reduced_tax"]),
                StateTax = ParseDecimal(response["amounts"]?["state_tax"]),
                ReducedStateTax = ParseDecimal(response["amounts"]?["reduced_tax"]),
                MunicipalTax = ParseDecimal(response["amounts"]?["city_tax"]),
                TipOrCashback = ParseDecimal(response["amounts"]?["tip"]),
                Total = ParseDecimal(response["amounts"]?["total"]),
                SignatureIndicator = (string)response["signature_indicator"],
                ControlLine1 = ((string)response["ivu"]?["control_line1"])?.Trim(),
                ControlLine2 = ((string)response["ivu"]?["control_line2"])?.Trim(),
                EmvCardDescription = emv == null ? null : ((string)emv["50"] ?? (string)emv["9F12"]),
                EmvAid = emv == null ? null : (string)emv["84"],
                EmvAc = emv == null ? null : (string)emv["9F26"],
                EmvUn = emv == null ? null : (string)emv["9F37"],
                EmvTvr = emv == null ? null : (string)emv["95"],
                EmvTsi = emv == null ? null : (string)emv["9B"],
                TransactionDateTime = ParseTransactionDateTime((string)response["transaction_date"], (string)response["transaction_time"]),
            };
        }

        /// <summary>Evertec's certification feedback: the receipt must show the single-letter entry-type code they use on their own sample receipts (S=swipe, M=manual/keyed), not the raw ECR "MSR"/"MANUAL" values. CTLS/CHIP were not flagged as wrong, so they pass through unchanged.</summary>
        private static string MapEntryType(string rawEntryType)
        {
            if (string.Equals(rawEntryType, "MSR", StringComparison.OrdinalIgnoreCase)) return "S";
            if (string.Equals(rawEntryType, "MANUAL", StringComparison.OrdinalIgnoreCase)) return "M";
            return rawEntryType;
        }

        /// <summary>Splits a tax-inclusive charge into the base and the IVU components the
        /// terminal expects. Pango quotes a single final price, but the datafono builds the
        /// printed receipt from these fields, so they have to add up to the amount charged.
        ///
        /// The base takes the rounding residue on purpose: it's the free variable here, while
        /// each tax has to stay the correctly rounded percentage. Deriving all three
        /// independently leaves them a cent short of the total for some amounts (verified over
        /// every cent from $0.05 to $200.00), which would make the receipt not add up.
        ///
        /// Both rates at zero means "no IVU": the whole charge is reported as the base.</summary>
        private static void ComputeTaxBreakdown(decimal total, decimal stateRatePercent, decimal cityRatePercent,
            out decimal baseAmount, out decimal stateTax, out decimal cityTax)
        {
            if (stateRatePercent <= 0m && cityRatePercent <= 0m)
            {
                baseAmount = total;
                stateTax = 0m;
                cityTax = 0m;
                return;
            }

            var stateRate = stateRatePercent / 100m;
            var cityRate = cityRatePercent / 100m;

            var estimatedBase = Math.Round(total / (1m + stateRate + cityRate), 2, MidpointRounding.AwayFromZero);
            stateTax = Math.Round(estimatedBase * stateRate, 2, MidpointRounding.AwayFromZero);
            cityTax = Math.Round(estimatedBase * cityRate, 2, MidpointRounding.AwayFromZero);
            baseAmount = total - stateTax - cityTax;
        }

        private static decimal ParseDecimalSetting(string key, decimal defaultValue)
        {
            decimal parsed;
            var raw = ConfigurationManager.AppSettings[key];
            return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : defaultValue;
        }

        private static string MaskId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length <= 4)
            {
                return id ?? "";
            }
            return new string('*', id.Length - 4) + id.Substring(id.Length - 4);
        }

        /// <summary>The datafono only returns the card's last 4 digits, so the mask is added here. Evertec's receipt guide shows a fixed 13 asterisks before those digits regardless of card brand or real card length - unlike MaskId, which preserves the id's own length.</summary>
        private static string MaskPan(string pan)
        {
            return new string('*', 13) + (pan ?? "");
        }

        /// <summary>Evertec's receipt guide prints BATCH and REFERENCE zero-padded to 6 digits (their own example: batch_number "8" renders as "000008", reference "1623" as "001623"). Values already 6 digits or longer - like this integration's 8-digit references - pass through untouched.</summary>
        private static string Pad6(string value)
        {
            return string.IsNullOrEmpty(value) ? (value ?? "") : value.PadLeft(6, '0');
        }

        private static decimal ParseDecimal(JToken token)
        {
            decimal parsed;
            if (token != null && decimal.TryParse((string)token, NumberStyles.Any, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return 0m;
        }

        private static DateTime ParseTransactionDateTime(string transactionDate, string transactionTime)
        {
            DateTime parsed;
            if (!string.IsNullOrEmpty(transactionDate) && !string.IsNullOrEmpty(transactionTime)
                && DateTime.TryParseExact(transactionDate + transactionTime, "MMddyyyyHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                return parsed;
            }
            return DateTime.Now;
        }

        /// <summary>Next value for the /sale "reference" field. Evertec's ECR docs are explicit
        /// about what this is: "counter that is incremented by the ECR. The value of this
        /// parameter MUST be unique by terminal_id. Value must be between 0 - 999,999" - so it
        /// is a counter, capped at six digits, and it wraps rather than growing.
        ///
        /// It is kept on disk because the terminal remembers every reference it has seen since
        /// its last /settle: an in-memory counter would restart after every reboot and collide
        /// ("INVALID REFERENCE NUM ALREADY IN USE.", hit for real during integration). Deriving
        /// it from the clock instead - what this used to do - has the same flaw one day later,
        /// since the same second comes around again every 24 hours.
        ///
        /// Losing the file must never stop the terminal from taking payments, so anything
        /// unreadable falls back to seeding from the time of day (HHmmss, which is at most
        /// 235959 and therefore still inside the allowed range).</summary>
        private static string NextReference()
        {
            lock (_referenceLock)
            {
                if (_lastReference < 0)
                {
                    _lastReference = ReadPersistedReference();
                }

                // La certificacion de Evertec ejercita dos casos que el contador normal, por
                // diseno, nunca produce: reenviar una venta con la MISMA referencia (el caso de
                // "se cayo la comunicacion y no se si el cobro paso"), y enviarla sin numero.
                // Se piden desde arriba y valen para una sola venta: el modo se consume aqui.
                var modo = (_referenceMode ?? "").Trim();
                _referenceMode = null;

                if (string.Equals(modo, "REPEAT", StringComparison.OrdinalIgnoreCase))
                {
                    var repetida = _lastReference.ToString("D6", CultureInfo.InvariantCulture);
                    log.Warn("Verizon/ECR REUSA a proposito la referencia " + repetida
                        + " (pedido por el modo REPEAT). El terminal deberia verla como duplicada.");
                    return repetida;
                }

                if (string.Equals(modo, "EMPTY", StringComparison.OrdinalIgnoreCase))
                {
                    // El campo tiene que ir presente - sin el, el terminal responde
                    // "MISSING REQUEST FIELDS." - pero vacio lo acepta (medido contra el equipo real).
                    log.Warn("Verizon/ECR envia la venta SIN numero de referencia (pedido por el modo EMPTY).");
                    return "";
                }

                _lastReference = _lastReference >= MaxReference ? 1 : _lastReference + 1;
                PersistReference(_lastReference);

                return _lastReference.ToString("D6", CultureInfo.InvariantCulture);
            }
        }

        private const int MaxReference = 999999;

        private static string ReferenceFilePath()
        {
            var configured = ConfigurationManager.AppSettings["PaymentProcessor-Verizon-ReferenceFile"];
            if (string.IsNullOrEmpty(configured))
            {
                configured = "verizon-reference.txt";
            }

            return Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configured);
        }

        private static int ReadPersistedReference()
        {
            try
            {
                var path = ReferenceFilePath();
                if (File.Exists(path))
                {
                    int stored;
                    if (int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out stored)
                        && stored >= 0 && stored <= MaxReference)
                    {
                        return stored;
                    }

                    log.Warn("Verizon/ECR reference file at " + path + " is unreadable; seeding from the clock instead.");
                }
            }
            catch (Exception ex)
            {
                log.Warn("Could not read the Verizon/ECR reference file; seeding from the clock instead. " + ex.Message);
            }

            var now = DateTime.Now;
            return now.Hour * 10000 + now.Minute * 100 + now.Second;
        }

        private static void PersistReference(int reference)
        {
            try
            {
                File.WriteAllText(ReferenceFilePath(), reference.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                // Never block a sale over this: the in-memory counter still advances for the rest
                // of this run, and the next start re-seeds from the clock.
                log.Warn("Could not persist the Verizon/ECR reference counter. " + ex.Message);
            }
        }

        protected override void OnPaymentResponseObtained(EventArgs e)
        {
            base.OnPaymentResponseObtained(e);
        }
    }
}
