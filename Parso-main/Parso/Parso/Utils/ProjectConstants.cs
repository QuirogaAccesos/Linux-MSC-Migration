using Parso.Utils.Objects;
using System.Configuration;

namespace Parso.Utils
{
    internal class ProjectConstants
    {
        private static ProjectConstants _instance;
        public static ProjectConstants Instance => _instance ??= new ProjectConstants();
        private ProjectConstants() { }

        //Picob settings
        public string PICOB_COM_PORT { get; set; } = "";
        public int PICOB_REPONSE_TIMEOUT_MS { get; set; } = 1500;
        public int PICOB_BAUD_RATE { get; set; } = 115200;
        public bool PICOB_AUTO_SET_TIME_ENABLED = false; 
        public bool PICOB_PERSISTENT_CONNECTION { get; set; } = false;
        public bool PICOB_DTR_ENABLE { get; set; } = true;
        public bool PICOB_RTS_ENABLE { get; set; } = true;
        public int PICOB_MIN_COMMAND_INTERVAL_MS { get; set; } = 800;
        public int PICOB_POLL_INTERVAL_MS { get; set; } = 1000;
        public int PICOB_DISCONNECT_AFTER_FAILURES { get; set; } = 3;
        public string[] PICOB_FIRE_AND_FORGET_COMMANDS { get; set; } = { "H" };

        //Card payment settings
        public int CARD_PAYMENT_CARD_READER_TYPE { get; set; } = 0;
        public string CARD_PAYMENT_COM_PORT { get; set; } = "";
        public int CARD_PAYMENT_ETHERNET_PORT_NUMBER { get; set; } = 0;
        public int CARD_PAYMENT_BAUD_RATE { get; set; } = 115200;
        public int CARD_PAYMENT_CURRENCY_CODE { get; set; } = 840;
        public int CARD_PAYMENT_EMODE { get; set; } = 48;
        public int CARD_PAYMENT_LANGUAGE { get; set; } = 0;
        public int CARD_PAYMENT_TIMEOUT_SECOND { get; set; } = 30;
        public int CARD_PAYMENT_SCAN_TIMER_MS { get; set; } = 2500;
        public bool CARD_PAYMENT_INCLUDE_RP_LOG { get; set; } = false;
        public bool CARD_PAYMENT_SEND_RP_CARD_INSERTED_NOTIFICATION { get; set; } = false;
        public string CARD_PAYMENT_RP_CARD_INSERTED_MESSAGE { get; set; } = "CARDINSERTED";
        public string CARD_PAYMENT_RESULTS_FILE { get; set; } = "payment-results.json";
        public int CARD_PAYMENT_RESULTS_DAYS { get; set; } = 7;

        //Verizon (Evertec ECR) terminal, CardReaderType 2
        public string CARD_PAYMENT_VERIZON_HOST { get; set; } = "";
        public int CARD_PAYMENT_VERIZON_PORT { get; set; } = 2030;
        public string CARD_PAYMENT_VERIZON_API_KEY { get; set; } = "";
        public string CARD_PAYMENT_VERIZON_TERMINAL_ID { get; set; } = "";
        public string CARD_PAYMENT_VERIZON_STATION_NUMBER { get; set; } = "1";
        public string CARD_PAYMENT_VERIZON_CASHIER_ID { get; set; } = "0001";
        public string CARD_PAYMENT_VERIZON_RECEIPT_OUTPUT { get; set; } = "html";
        public int CARD_PAYMENT_VERIZON_PURCHASE_TIMEOUT { get; set; } = 70;
        public int CARD_PAYMENT_VERIZON_STATUS_TIMEOUT { get; set; } = 32;
        public int CARD_PAYMENT_VERIZON_SALE_MAX_SECONDS { get; set; } = 600;
        public decimal CARD_PAYMENT_VERIZON_STATE_TAX_RATE { get; set; } = 10.5m;
        public decimal CARD_PAYMENT_VERIZON_CITY_TAX_RATE { get; set; } = 1m;
        public bool CARD_PAYMENT_VERIZON_PRINT_MERCHANT_COPY { get; set; } = false;
        public bool CARD_PAYMENT_VERIZON_AUTO_SETTLE { get; set; } = false;
        public string CARD_PAYMENT_VERIZON_AUTO_SETTLE_TIME { get; set; } = "23:59";
        public int CARD_PAYMENT_VERIZON_SETTLE_TIMEOUT { get; set; } = 120;
        public int CARD_PAYMENT_VERIZON_SETTLE_WAIT_SECONDS { get; set; } = 90;
        public int CARD_PAYMENT_VERIZON_SETTLE_RETRY_MINUTES { get; set; } = 15;
        public int CARD_PAYMENT_VERIZON_SETTLE_MAX_ATTEMPTS { get; set; } = 4;
        public string CARD_PAYMENT_VERIZON_STATE_FOLDER { get; set; } = "";
        public string CARD_PAYMENT_VERIZON_REFERENCE_FILE { get; set; } = "verizon-reference.txt";
        public string CARD_PAYMENT_VERIZON_SETTLE_FILE { get; set; } = "verizon-last-settle.txt";
        public string CARD_PAYMENT_VERIZON_RECEIPT_STORE_NAME { get; set; } = "";
        public string CARD_PAYMENT_VERIZON_RECEIPT_STORE_ADDRESS { get; set; } = "";
        public string CARD_PAYMENT_VERIZON_RECEIPT_CITY { get; set; } = "";
        public string CARD_PAYMENT_VERIZON_RECEIPT_DATE_FORMAT { get; set; } = "MMM dd, yy";
        public string CARD_PAYMENT_VERIZON_RECEIPT_TIME_FORMAT { get; set; } = "HH:mm:ss";
        public string CARD_PAYMENT_VERIZON_RECEIPT_FOOTER1 { get; set; } = "*** CUSTOMER COPY ***";
        public string CARD_PAYMENT_VERIZON_RECEIPT_FOOTER2 { get; set; } = "Thank you for being our";
        public string CARD_PAYMENT_VERIZON_RECEIPT_FOOTER3 { get; set; } = "valued customer";

        //Other settings
        public string LISTEN_ADDRESS { get; set; } = "0.0.0.0";
        public bool ENABLE_PAYMENT_TEST { get; set; } = false;
        public bool ENABLE_PICOB_TEST { get; set; } = false;
        public bool ENABLE_PRINTER_TEST { get; set; } = false;
        public bool CUSTOM_PROCESSOR { get; set; } = true;
        public string PRINTING_TEMPLATE_FOLDER_LOCATION { get; set; } = "";
        public string PRINTING_CONFIG_FILE_NAME { get; set; } = "";
        public int PRINTING_PAPER_SIZE_MM { get; set; } = 58;
        public string PRINTING_PRINTER_NAME { get; set; } = "";
        public int PRINTING_QR_PIXELS_PER_MODULE { get; set; } = 6;
        public string PRINTING_QR_ECC_LEVEL { get; set; } = "L";
    }
}
