using AA.Pango.Model;
using System.Collections.Generic;

namespace AA.PangoApp.Payments.Interface.Dtos
{
    public class GeneratePaymentResponse
    {
        public bool TransactionApproved { get; set; }

        public int TransactionStatus { get; set; }

        public string TransactionNumber { get; set; }

        public string TransactionId { get; set; }

        public Dictionary<string, string> Data { get; set; }

        public Payment PaymentResult { get; set; }
        public string XmlData { get; set; }
        public bool HasError { get; set; }
        public string ErrorMessage { get; set; }
        public string UIErrorMessage { get; set; }

        /// <summary>Whether this provider composes its own customer receipt, and what to do
        /// with it:
        ///   null  - it does not (AMP/GlobalCom); the caller falls back to building the receipt
        ///           itself from the Payment, exactly as it always has.
        ///   true  - print every entry of <see cref="ReceiptTexts"/>, in order.
        ///   false - this particular transaction produces no receipt at all. That is the
        ///           provider's rule to apply, not the caller's: Evertec, for one, forbids a
        ///           Customer Copy on ATH Movil sales.
        /// Deliberately neutral. A provider-specific type here would mean the next processor
        /// has to hang one of its own off this contract too, until it knows all of them.</summary>
        public bool? PrintProviderReceipts { get; set; }

        /// <summary>The receipts this transaction produces, already composed by the provider and
        /// ready to print as-is, in the order they should come out of the printer. Usually just
        /// the customer's copy; a provider may add more - Evertec's certification asks for the
        /// merchant copy next to it. Null when <see cref="PrintProviderReceipts"/> is null.</summary>
        public string[] ReceiptTexts { get; set; }
    }
}
