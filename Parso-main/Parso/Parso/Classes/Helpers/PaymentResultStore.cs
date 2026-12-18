using Newtonsoft.Json;
using Parso.Utils;
using Parso.Utils.Objects;
using Serilog;

namespace Parso.Classes.Helpers
{
    // Keeps the reply of every payment by clientTransactionID, so a client that lost the
    // connection can ask for it again instead of charging the card a second time
    internal class PaymentResultStore
    {
        private static readonly Lazy<PaymentResultStore> _instance = new Lazy<PaymentResultStore>(() => new PaymentResultStore());
        public static PaymentResultStore Instance => _instance.Value;

        public const string InterruptedMessage = "ERROR: PAYMENT INTERRUPTED - OUTCOME UNKNOWN";

        private class Entry
        {
            public int AmountInPennies { get; set; }
            public bool Done { get; set; }
            public string? Reply { get; set; }
            public DateTime Time { get; set; }

            [JsonIgnore]
            public ManualResetEventSlim Finished { get; } = new ManualResetEventSlim(false);
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, Entry> _entries;
        private readonly string _filePath;
        private readonly int _keepDays;

        private PaymentResultStore()
        {
            _filePath = ProjectConstants.Instance.CARD_PAYMENT_RESULTS_FILE;
            _keepDays = ProjectConstants.Instance.CARD_PAYMENT_RESULTS_DAYS;
            _entries = Load();
        }

        public string Run(string clientTransactionId, int amountInPennies, Func<string> payment)
        {
            Entry entry;
            bool isNew = false;

            lock (_lock)
            {
                if (!_entries.TryGetValue(clientTransactionId, out entry!))
                {
                    if (_entries.Values.Any(e => !e.Done))
                    {
                        Log.Warning($"Payment clientTransactionID {clientTransactionId} rejected, another payment is in progress");
                        return JsonConvert.SerializeObject(new Response(true, 500, false, "ERROR: BUSY - ANOTHER PAYMENT IS ALREADY IN PROGRESS"), Formatting.None);
                    }

                    entry = new Entry { AmountInPennies = amountInPennies, Time = DateTime.Now };
                    _entries[clientTransactionId] = entry;
                    isNew = true;
                    Save();
                }
            }

            if (!isNew)
            {
                if (entry.AmountInPennies != amountInPennies)
                {
                    Log.Warning($"Payment clientTransactionID {clientTransactionId} was already used for {entry.AmountInPennies} pennies, request for {amountInPennies} rejected");
                    return JsonConvert.SerializeObject(new Response(false, 400, false, "ERROR: clientTransactionID ALREADY USED WITH ANOTHER AMOUNT"), Formatting.None);
                }

                Log.Information($"Payment clientTransactionID {clientTransactionId} was already received, sending its result");
                entry.Finished.Wait();
                return entry.Reply!;
            }

            string reply;
            try
            {
                reply = payment();
            }
            catch (Exception ex)
            {
                Log.Error($"Payment clientTransactionID {clientTransactionId} failed: {ex.Message}");
                reply = JsonConvert.SerializeObject(new Response(false, 500, false, $"FATAL ERROR: EXCEPTION ENCOUNTERED - {ex.Message}"), Formatting.None);
            }

            lock (_lock)
            {
                entry.Reply = reply;
                entry.Done = true;
                entry.Time = DateTime.Now;
                Save();
            }
            entry.Finished.Set();

            return reply;
        }

        public string Query(string clientTransactionId)
        {
            Entry? entry;
            lock (_lock)
            {
                _entries.TryGetValue(clientTransactionId, out entry);
            }

            if (entry == null)
            {
                Log.Information($"Payment clientTransactionID {clientTransactionId} queried but not found");
                return JsonConvert.SerializeObject(new Response(true, 404, false, "NOT FOUND: NO PAYMENT WITH THAT clientTransactionID"), Formatting.None);
            }

            if (!entry.Done)
                Log.Information($"Payment clientTransactionID {clientTransactionId} queried while in progress, waiting for it");

            entry.Finished.Wait();
            Log.Information($"Payment clientTransactionID {clientTransactionId} queried, sending its result");
            return entry.Reply!;
        }

        private Dictionary<string, Entry> Load()
        {
            var entries = new Dictionary<string, Entry>();
            try
            {
                if (File.Exists(_filePath))
                    entries = JsonConvert.DeserializeObject<Dictionary<string, Entry>>(File.ReadAllText(_filePath)) ?? entries;
            }
            catch (Exception ex)
            {
                Log.Error($"Cannot read payment results file {_filePath}: {ex.Message}");
            }

            DateTime limit = DateTime.Now.AddDays(-_keepDays);
            foreach (var id in entries.Where(e => e.Value.Time < limit).Select(e => e.Key).ToList())
                entries.Remove(id);

            // A payment that was running when the service stopped may or may not have been charged
            foreach (var pair in entries.Where(e => !e.Value.Done))
            {
                Log.Warning($"Payment clientTransactionID {pair.Key} was interrupted by a restart, its outcome is unknown");
                pair.Value.Done = true;
                pair.Value.Reply = JsonConvert.SerializeObject(new Response(true, 500, false, InterruptedMessage), Formatting.None);
            }

            foreach (var entry in entries.Values)
                entry.Finished.Set();

            Log.Information($"Payment results file {_filePath}: {entries.Count} payments kept");
            return entries;
        }

        private void Save()
        {
            try
            {
                DateTime limit = DateTime.Now.AddDays(-_keepDays);
                foreach (var id in _entries.Where(e => e.Value.Done && e.Value.Time < limit).Select(e => e.Key).ToList())
                    _entries.Remove(id);

                string? folder = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);

                string tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, JsonConvert.SerializeObject(_entries, Formatting.Indented));
                File.Move(tempPath, _filePath, true);
            }
            catch (Exception ex)
            {
                Log.Error($"Cannot write payment results file {_filePath}: {ex.Message}");
            }
        }
    }
}
