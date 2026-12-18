namespace Parso.Utils.Objects
{
    // Same field names as the kiosk's GeneratePaymentResponse, so the client copies them as they are
    internal class VerizonPaymentResult
    {
        public const int StatusApproved = 0;
        public const int StatusDenied = 1;
        public const int StatusError = 2;

        public string Provider { get; set; } = "Verizon";
        public bool TransactionApproved { get; set; }
        public int TransactionStatus { get; set; }
        public string? TransactionNumber { get; set; }
        public string? TransactionId { get; set; }
        public Dictionary<string, string>? Data { get; set; }
        public string? XmlData { get; set; }
        public bool HasError { get; set; }
        public string? ErrorMessage { get; set; }
        public string? UIErrorMessage { get; set; }
        public bool? PrintProviderReceipts { get; set; }
        public string[]? ReceiptTexts { get; set; }
    }
}
