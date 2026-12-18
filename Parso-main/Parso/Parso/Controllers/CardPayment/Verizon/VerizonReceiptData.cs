#nullable disable
using System;

namespace Parso.Controllers.CardPayment.Verizon
{
    /// <summary>
    ///  Receipt fields Evertec's certification requires on the Customer Copy (see their
    ///  "Informacion de Recibos de POS" integrator guide), taken directly from a real,
    ///  approved /sale ECR response. It lives in this project, not in the contract shared
    ///  by every provider: nothing outside Verizon has any use for an Evertec field, and a
    ///  second provider would otherwise have to hang its own type off that contract too.
    ///  CustomerReceipt turns it into the text the kiosk prints.
    /// </summary>
    public class VerizonReceiptData
    {
        /// <summary>The Customer Copy exactly as the datafono composed it (its
        /// receipt_output.customer, converted to plain lines). When this is present it is what
        /// gets printed - the individual fields below are only used to build the receipt
        /// ourselves when the terminal doesn't return one.</summary>
        public string CustomerCopyText { get; set; }

        /// <summary>The Merchant Copy exactly as the datafono composed it (its
        /// receipt_output.merchant, converted to plain lines).</summary>
        public string MerchantCopyText { get; set; }

        public string Host;
        public string Batch;
        public string TerminalIdMasked;
        public string MerchantIdMasked;
        public string CardBinType;
        public string PanCardNumber;
        public string EntryType;
        public string PinOrCardAcceptor;
        public string AuthCode;
        public string Invoice;
        public string Trace;
        public string Reference;
        public decimal Amount;
        public decimal StateTax;
        public decimal ReducedStateTax;
        public decimal MunicipalTax;
        public decimal TipOrCashback;
        public decimal Total;
        public string SignatureIndicator; // "SIGN" or "NOSIGN"
        public string ControlLine1;
        public string ControlLine2;
        public string EmvCardDescription; // null if the transaction has no EMV data (e.g. debit MSR, ATH Movil)
        public string EmvAid;
        public string EmvAc;
        public string EmvUn;
        public string EmvTvr;
        public string EmvTsi;
        public DateTime TransactionDateTime;
    }
}
