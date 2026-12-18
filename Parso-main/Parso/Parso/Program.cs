using Microsoft.Extensions.Configuration;
using Parso.Classes;
using Parso.Classes.Helpers;
using Parso.Controllers.CardPayment.Verizon;
using Parso.Utils;
using Serilog;
using System.Globalization;
using System.Runtime.InteropServices;

internal class Program
{
    private static void Main(string[] args)
    {
        // Enable Serilog self-logging for debugging (optional)
        // Serilog.Debugging.SelfLog.Enable(msg => Console.WriteLine($"SERILOG INTERNAL: {msg}"));

        // Initialize logging and configuration FIRST
        string basePath = AppContext.BaseDirectory;
        string logDirectory = Path.Combine(basePath, "logs");
        string logFilePath = Path.Combine(logDirectory, "log-.txt");

        // Ensure the log directory exists and set up logging with fallback
        try
        {
            Directory.CreateDirectory(logDirectory);
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .WriteTo.File(
                    logFilePath,
                    rollingInterval: RollingInterval.Day
                )
                .CreateLogger();
        }
        catch (Exception ex)
        {
            // Fallback to console if file logging fails
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .WriteTo.Console()
                .CreateLogger();
            Log.Warning($"Could not create log directory at {logDirectory}. Using console only. Error: {ex.Message}");
        }

        Log.Information($"--------STARTING SERVICE----------");
        Log.Information($"Log directory: {logDirectory}");

        // Determine OS and load configuration
        string os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Windows" : "Linux";
        var config = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
            .Build();

        // Initialize ProjectConstants BEFORE creating any dependent objects
        ProjectConstants _projectConstants = ProjectConstants.Instance;
        try
        {
            //Picob
            _projectConstants.PICOB_COM_PORT = config[$"AppSettings:Picob:{os}"];
            _projectConstants.PICOB_REPONSE_TIMEOUT_MS = int.Parse(config[$"AppSettings:Picob:ResponseTimeoutMs"]);
            _projectConstants.PICOB_BAUD_RATE = int.Parse(config[$"AppSettings:Picob:BaudRate"]);
            _projectConstants.PICOB_AUTO_SET_TIME_ENABLED = config[$"AppSettings:Picob:AutoSetTimeEnabled"] == "TRUE";
            _projectConstants.PICOB_PERSISTENT_CONNECTION = ReadBool(config, "AppSettings:Picob:PersistentConnection", false);
            _projectConstants.PICOB_DTR_ENABLE = ReadBool(config, "AppSettings:Picob:DtrEnable", true);
            _projectConstants.PICOB_RTS_ENABLE = ReadBool(config, "AppSettings:Picob:RtsEnable", true);
            _projectConstants.PICOB_MIN_COMMAND_INTERVAL_MS = ReadInt(config, "AppSettings:Picob:MinCommandIntervalMs", 800);
            _projectConstants.PICOB_POLL_INTERVAL_MS = ReadInt(config, "AppSettings:Picob:PollIntervalMs", 1000);
            _projectConstants.PICOB_DISCONNECT_AFTER_FAILURES = ReadInt(config, "AppSettings:Picob:DisconnectAfterFailures", 3);
            _projectConstants.PICOB_FIRE_AND_FORGET_COMMANDS = (config["AppSettings:Picob:FireAndForgetCommands"] ?? "H")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(c => c.ToUpperInvariant())
                .ToArray();

            // The firmware needs at least 800 ms between commands
            if (_projectConstants.PICOB_PERSISTENT_CONNECTION && _projectConstants.PICOB_MIN_COMMAND_INTERVAL_MS < 800)
            {
                Log.Warning($"Picob:MinCommandIntervalMs {_projectConstants.PICOB_MIN_COMMAND_INTERVAL_MS} is below the 800 ms the firmware needs. Using 800.");
                _projectConstants.PICOB_MIN_COMMAND_INTERVAL_MS = 800;
            }

            //Card Payment
            _projectConstants.CARD_PAYMENT_CARD_READER_TYPE = int.Parse(config[$"AppSettings:CardReader:CardReaderType"]);
            _projectConstants.CARD_PAYMENT_COM_PORT = config[$"AppSettings:CardReader:{os}"];
            _projectConstants.CARD_PAYMENT_ETHERNET_PORT_NUMBER = int.Parse(config[$"AppSettings:CardReader:EthernetPortNumber"]);
            _projectConstants.CARD_PAYMENT_BAUD_RATE = int.Parse(config[$"AppSettings:CardReader:BaudRate"]);
            _projectConstants.CARD_PAYMENT_CURRENCY_CODE = int.Parse(config[$"AppSettings:CardReader:CurrencyCode"]);
            _projectConstants.CARD_PAYMENT_EMODE = int.Parse(config[$"AppSettings:CardReader:EMode"]);
            _projectConstants.CARD_PAYMENT_LANGUAGE = int.Parse(config[$"AppSettings:CardReader:Language"]);
            _projectConstants.CARD_PAYMENT_TIMEOUT_SECOND = int.Parse(config[$"AppSettings:CardReader:TimeoutSeconds"]);
            _projectConstants.CARD_PAYMENT_SCAN_TIMER_MS = int.Parse(config[$"AppSettings:CardReader:ScanTimerMs"]);
            _projectConstants.CARD_PAYMENT_INCLUDE_RP_LOG = config["AppSettings:CardReader:IncludeRPlog"] == "TRUE";
            _projectConstants.CARD_PAYMENT_SEND_RP_CARD_INSERTED_NOTIFICATION = config["AppSettings:CardReader:SendRPCardInsertedNotification"] == "TRUE";
            _projectConstants.CARD_PAYMENT_RP_CARD_INSERTED_MESSAGE = config["AppSettings:CardReader:RPCardInsertedMessage"];
            string resultsFile = ReadString(config, "AppSettings:CardReader:ResultsFile", "payment-results.json");
            _projectConstants.CARD_PAYMENT_RESULTS_FILE = Path.IsPathRooted(resultsFile) ? resultsFile : Path.Combine(basePath, resultsFile);
            _projectConstants.CARD_PAYMENT_RESULTS_DAYS = ReadInt(config, "AppSettings:CardReader:ResultsDays", 7);

            //Verizon (Evertec ECR) terminal, CardReaderType 2
            _projectConstants.CARD_PAYMENT_VERIZON_HOST = config["AppSettings:CardReader:Verizon:Host"]?.Trim() ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_PORT = ReadInt(config, "AppSettings:CardReader:Verizon:Port", 2030);
            _projectConstants.CARD_PAYMENT_VERIZON_API_KEY = config["AppSettings:CardReader:Verizon:ApiKey"] ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_TERMINAL_ID = config["AppSettings:CardReader:Verizon:TerminalId"] ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_STATION_NUMBER = ReadString(config, "AppSettings:CardReader:Verizon:StationNumber", "1");
            _projectConstants.CARD_PAYMENT_VERIZON_CASHIER_ID = ReadString(config, "AppSettings:CardReader:Verizon:CashierId", "0001");
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_OUTPUT = ReadString(config, "AppSettings:CardReader:Verizon:ReceiptOutput", "html");
            _projectConstants.CARD_PAYMENT_VERIZON_PURCHASE_TIMEOUT = ReadInt(config, "AppSettings:CardReader:Verizon:PurchaseTimeout", 70);
            _projectConstants.CARD_PAYMENT_VERIZON_STATUS_TIMEOUT = ReadInt(config, "AppSettings:CardReader:Verizon:StatusTimeout", 32);
            _projectConstants.CARD_PAYMENT_VERIZON_SALE_MAX_SECONDS = ReadInt(config, "AppSettings:CardReader:Verizon:SaleMaxSeconds", 600);
            _projectConstants.CARD_PAYMENT_VERIZON_STATE_TAX_RATE = ReadDecimal(config, "AppSettings:CardReader:Verizon:StateTaxRate", 10.5m);
            _projectConstants.CARD_PAYMENT_VERIZON_CITY_TAX_RATE = ReadDecimal(config, "AppSettings:CardReader:Verizon:CityTaxRate", 1m);
            _projectConstants.CARD_PAYMENT_VERIZON_PRINT_MERCHANT_COPY = ReadBool(config, "AppSettings:CardReader:Verizon:PrintMerchantCopy", false);
            _projectConstants.CARD_PAYMENT_VERIZON_AUTO_SETTLE = ReadBool(config, "AppSettings:CardReader:Verizon:AutoSettle", false);
            _projectConstants.CARD_PAYMENT_VERIZON_AUTO_SETTLE_TIME = ReadString(config, "AppSettings:CardReader:Verizon:AutoSettleTime", "23:59");
            _projectConstants.CARD_PAYMENT_VERIZON_SETTLE_TIMEOUT = ReadInt(config, "AppSettings:CardReader:Verizon:SettleTimeout", 120);
            _projectConstants.CARD_PAYMENT_VERIZON_SETTLE_WAIT_SECONDS = ReadInt(config, "AppSettings:CardReader:Verizon:SettleWaitSeconds", 90);
            _projectConstants.CARD_PAYMENT_VERIZON_SETTLE_RETRY_MINUTES = ReadInt(config, "AppSettings:CardReader:Verizon:SettleRetryMinutes", 15);
            _projectConstants.CARD_PAYMENT_VERIZON_SETTLE_MAX_ATTEMPTS = ReadInt(config, "AppSettings:CardReader:Verizon:SettleMaxAttempts", 4);
            string verizonStateFolder = config["AppSettings:CardReader:Verizon:StateFolder"]?.Trim() ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_STATE_FOLDER = verizonStateFolder == "" || Path.IsPathRooted(verizonStateFolder) ? verizonStateFolder : Path.Combine(basePath, verizonStateFolder);
            _projectConstants.CARD_PAYMENT_VERIZON_REFERENCE_FILE = ReadString(config, "AppSettings:CardReader:Verizon:ReferenceFile", "verizon-reference.txt");
            _projectConstants.CARD_PAYMENT_VERIZON_SETTLE_FILE = ReadString(config, "AppSettings:CardReader:Verizon:SettleFile", "verizon-last-settle.txt");
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_STORE_NAME = config["AppSettings:CardReader:Verizon:Receipt:StoreName"] ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_STORE_ADDRESS = config["AppSettings:CardReader:Verizon:Receipt:StoreAddress"] ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_CITY = config["AppSettings:CardReader:Verizon:Receipt:City"] ?? "";
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_DATE_FORMAT = ReadString(config, "AppSettings:CardReader:Verizon:Receipt:DateFormat", "MMM dd, yy");
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_TIME_FORMAT = ReadString(config, "AppSettings:CardReader:Verizon:Receipt:TimeFormat", "HH:mm:ss");
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_FOOTER1 = config["AppSettings:CardReader:Verizon:Receipt:Footer1"] ?? "*** CUSTOMER COPY ***";
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_FOOTER2 = config["AppSettings:CardReader:Verizon:Receipt:Footer2"] ?? "Thank you for being our";
            _projectConstants.CARD_PAYMENT_VERIZON_RECEIPT_FOOTER3 = config["AppSettings:CardReader:Verizon:Receipt:Footer3"] ?? "valued customer";

            //Other settings
            _projectConstants.ENABLE_PAYMENT_TEST = config["AppSettings:TestingMode:EnablePaymentTest"] == "TRUE";
            _projectConstants.ENABLE_PICOB_TEST = config["AppSettings:TestingMode:EnablePicobTest"] == "TRUE";
            _projectConstants.ENABLE_PRINTER_TEST = config["AppSettings:TestingMode:EnablePrinterTest"] == "TRUE";
            _projectConstants.CUSTOM_PROCESSOR = config["AppSettings:CustomProcessor"] == "TRUE";
            // A relative folder is resolved against the app folder
            string templateFolder = config[$"AppSettings:PrintingTemplatesAbsoluteLocation"] ?? "";
            _projectConstants.PRINTING_TEMPLATE_FOLDER_LOCATION = templateFolder == "" || Path.IsPathRooted(templateFolder) ? templateFolder : Path.Combine(basePath, templateFolder);
            _projectConstants.PRINTING_CONFIG_FILE_NAME = config[$"AppSettings:PrintingConfigFileName"];
            _projectConstants.PRINTING_PAPER_SIZE_MM = ReadInt(config, "AppSettings:Printing:PaperSizeMm", 58);
            _projectConstants.PRINTING_PRINTER_NAME = config["AppSettings:Printing:PrinterName"]?.Trim() ?? "";
            _projectConstants.PRINTING_QR_PIXELS_PER_MODULE = ReadInt(config, "AppSettings:Printing:QrPixelsPerModule", 6);
            if (_projectConstants.PRINTING_QR_PIXELS_PER_MODULE < 1)
            {
                Log.Warning($"Printing:QrPixelsPerModule {_projectConstants.PRINTING_QR_PIXELS_PER_MODULE} is not valid. Using 6.");
                _projectConstants.PRINTING_QR_PIXELS_PER_MODULE = 6;
            }
            string qrEccLevel = (config["AppSettings:Printing:QrEccLevel"] ?? "L").Trim().ToUpperInvariant();
            if (qrEccLevel is not ("L" or "M" or "Q" or "H"))
            {
                Log.Warning($"Printing:QrEccLevel '{qrEccLevel}' is not valid, it must be L, M, Q or H. Using L.");
                qrEccLevel = "L";
            }
            _projectConstants.PRINTING_QR_ECC_LEVEL = qrEccLevel;
            string? listenAddress = config["AppSettings:ListenAddress"];
            _projectConstants.LISTEN_ADDRESS = string.IsNullOrWhiteSpace(listenAddress) ? "0.0.0.0" : listenAddress.Trim();
        }
        catch (Exception ex)
        {
            Log.Error($"CRITICAL ERROR: {ex.Message}");
            throw; // Critical error should halt execution
        }

        Log.Information($"DetectedOS: {os}");
        Log.Information($"Picob COM Port: {_projectConstants.PICOB_COM_PORT}");
        Log.Information($"Printing templates folder: {_projectConstants.PRINTING_TEMPLATE_FOLDER_LOCATION}. Paper: {_projectConstants.PRINTING_PAPER_SIZE_MM} mm. Printer: '{_projectConstants.PRINTING_PRINTER_NAME}'");
        Log.Information($"Picob persistent connection: {_projectConstants.PICOB_PERSISTENT_CONNECTION}. Listen address: {_projectConstants.LISTEN_ADDRESS}");

        if (_projectConstants.PICOB_PERSISTENT_CONNECTION && !_projectConstants.ENABLE_PICOB_TEST)
        {
            Log.Information($"Starting persistent Picob session");
            PicobSession.Instance.Start();
        }

        if (_projectConstants.PICOB_AUTO_SET_TIME_ENABLED && _projectConstants.PICOB_PERSISTENT_CONNECTION)
        {
            Log.Information($"Automatic Picob time set skipped: the persistent connection does not use it");
        }
        else if (_projectConstants.PICOB_AUTO_SET_TIME_ENABLED)
        {
            CommandProcessor processor = new CommandProcessor();

            Log.Information($"Setting Time automatically for Picob Device");
            try
            {
                string setResponse = processor.processCommand($"{{\"2\":{{\"Z\":\"{DateTime.Now:HH:mm:ss}\"}}}}");
                Log.Information($"Time set correctly. Response: {setResponse}");
            }
            catch (Exception ex)
            {
                Log.Error($"CRITICAL ERROR - AUTOMATIC TIME SET COULD NOT BE COMPLETE: {ex.Message}");
            }
        }

        // Reports payments that a restart interrupted
        if (!_projectConstants.ENABLE_PAYMENT_TEST)
        {
            _ = PaymentResultStore.Instance;
        }

        if (_projectConstants.CARD_PAYMENT_CARD_READER_TYPE == 2 && !_projectConstants.ENABLE_PAYMENT_TEST)
        {
            Log.Information($"Verizon terminal: {_projectConstants.CARD_PAYMENT_VERIZON_HOST}:{_projectConstants.CARD_PAYMENT_VERIZON_PORT}, terminal {_projectConstants.CARD_PAYMENT_VERIZON_TERMINAL_ID}");
            VerizonPaymentManager.StartAutoSettle();
        }

        // NOW start the server (after constants are set)
        ServerListener.Instance.StartServer();
    }

    // Optional settings: a missing or invalid value gives the default instead of aborting startup
    private static bool ReadBool(IConfiguration config, string key, bool defaultValue)
    {
        string? value = config[key];
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadString(IConfiguration config, string key, string defaultValue)
    {
        string? value = config[key];
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
    }

    private static decimal ReadDecimal(IConfiguration config, string key, decimal defaultValue)
    {
        string? value = config[key];
        if (string.IsNullOrWhiteSpace(value)) return defaultValue;
        if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal result)) return result;

        Log.Warning($"Invalid value '{value}' for {key}. Using {defaultValue}.");
        return defaultValue;
    }

    private static int ReadInt(IConfiguration config, string key, int defaultValue)
    {
        string? value = config[key];
        if (string.IsNullOrWhiteSpace(value)) return defaultValue;
        if (int.TryParse(value, out int result)) return result;

        Log.Warning($"Invalid value '{value}' for {key}. Using {defaultValue}.");
        return defaultValue;
    }
}