#nullable disable
using Parso.Utils;
using System;
using System.Globalization;
using System.Text;

namespace Parso.Controllers.CardPayment.Verizon
{
    /// <summary>
    ///  Composes the Customer Copy for a Verizon/Evertec sale, and decides whether there is
    ///  one to print at all.
    ///
    ///  This belongs next to the provider rather than in TerminalController. The field order,
    ///  the labels, the legal text and the rule about which transactions get a receipt are all
    ///  Evertec's, and every one of them used to sit in the controller shared with AMP and
    ///  GlobalCom - so anything Evertec asked for meant editing the common code and re-testing
    ///  two providers that were never involved.
    /// </summary>
    public static class CustomerReceipt
    {
        /// <summary>Evertec certification requirement: an ATH Movil transaction never gets a
        /// Customer Copy. The controller used to test the card type itself; now it only asks
        /// the provider whether to print.
        ///
        /// Note this covers the CUSTOMER copy only. The merchant copy is printed for every
        /// transaction including ATH Movil - that is what the certified run did, and what
        /// Evertec approved.</summary>
        public static bool ShouldPrint(VerizonReceiptData receipt)
        {
            return receipt != null
                && !string.Equals(receipt.CardBinType, "ATH_MOVIL", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether the merchant copy is printed alongside the customer's. Off by
        /// default: at an unattended kiosk nobody collects it and it only wastes paper.
        /// Evertec requires one per transaction during certification, hence the switch.</summary>
        public static bool ShouldPrintMerchantCopy()
        {
            return ProjectConstants.Instance.CARD_PAYMENT_VERIZON_PRINT_MERCHANT_COPY;
        }

        /// <summary>The Merchant Copy exactly as the datafono composed it, or null when the
        /// terminal returned none. There is deliberately no hand-built fallback: this copy has
        /// only ever come from the terminal, and composing one ourselves would reintroduce the
        /// formatting mismatches that got the receipt rejected four times.</summary>
        public static string ComposeMerchant(VerizonReceiptData receipt)
        {
            if (receipt == null || string.IsNullOrEmpty(receipt.MerchantCopyText))
            {
                return null;
            }

            var sb = new StringBuilder();
            sb.AppendLine(receipt.MerchantCopyText);
            return sb.ToString();
        }

        /// <summary>The finished Customer Copy, ready to send to the printer as-is - trailing
        /// newline included, exactly as the caller used to produce it.</summary>
        public static string Compose(VerizonReceiptData receipt)
        {
            if (receipt == null)
            {
                return null;
            }

            // When the datafono returned the Customer Copy already composed (its
            // receipt_output), that is what gets printed: the field order, labels, PAN mask,
            // store name and legal text are then Evertec's own instead of ours. Everything
            // below only runs when the terminal didn't return a receipt.
            var sb = new StringBuilder();

            if (!string.IsNullOrEmpty(receipt.CustomerCopyText))
            {
                sb.AppendLine(receipt.CustomerCopyText);
                return sb.ToString();
            }

            var storeName = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_STORE_NAME ?? "";
            var storeAddress = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_STORE_ADDRESS ?? "";
            var city = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_CITY ?? "";
            var dateFormat = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_DATE_FORMAT;
            if (string.IsNullOrEmpty(dateFormat)) dateFormat = "MMM dd, yy";
            var timeFormat = ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_TIME_FORMAT;
            if (string.IsNullOrEmpty(timeFormat)) timeFormat = "HH:mm:ss";

            sb.AppendLine(storeName);
            sb.AppendLine(storeAddress);
            sb.AppendLine(city);
            sb.AppendLine(receipt.TransactionDateTime.ToString(dateFormat, CultureInfo.InvariantCulture).ToUpperInvariant() + " " + receipt.TransactionDateTime.ToString(timeFormat, CultureInfo.InvariantCulture));
            sb.AppendLine("HOST: " + receipt.Host + "  BATCH: " + receipt.Batch);
            sb.AppendLine("TERMINAL ID: " + receipt.TerminalIdMasked);
            sb.AppendLine("MERCHANT ID: " + receipt.MerchantIdMasked);
            sb.AppendLine("");
            sb.AppendLine("        SALE");
            sb.AppendLine("");
            sb.AppendLine(receipt.CardBinType + " " + receipt.PanCardNumber);
            // Evertec's receipt guide: this field prints the label "PIN Verified Online" only
            // when the customer entered a PIN - never the raw card_acceptor_id value, which is
            // what was being printed before (a stray "ONLINE"/"NONE" line that appears in none
            // of their examples).
            if (string.Equals(receipt.PinOrCardAcceptor, "ONLINE", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("PIN Verified Online");
            }
            sb.AppendLine("ENTRY: " + receipt.EntryType);
            sb.AppendLine("");
            sb.AppendLine("AUTH.CODE:" + receipt.AuthCode);
            sb.AppendLine("INVOICE:" + receipt.Invoice);
            sb.AppendLine("TRACE:" + receipt.Trace);
            sb.AppendLine("REFERENCE:" + receipt.Reference);
            sb.AppendLine("");
            sb.AppendLine("AMOUNT: $" + receipt.Amount.ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("STATE TAX: $" + receipt.StateTax.ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("REDUCED STATE TAX: $" + receipt.ReducedStateTax.ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("MUNICIPAL TAX: $" + receipt.MunicipalTax.ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("SUBTOTAL: $" + (receipt.Amount + receipt.StateTax + receipt.ReducedStateTax + receipt.MunicipalTax).ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("TIP: $" + receipt.TipOrCashback.ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("TOTAL: $" + receipt.Total.ToString("F2", CultureInfo.InvariantCulture));
            sb.AppendLine("");
            // Evertec's receipt guide: the signature line belongs to the Merchant Copy only;
            // the Customer Copy carries the Control Number in its place (verified in the PDF's
            // HTML for all three example transactions).
            sb.AppendLine(receipt.ControlLine1);
            sb.AppendLine(receipt.ControlLine2);
            sb.AppendLine("");
            if (!string.IsNullOrEmpty(receipt.EmvAid))
            {
                if (!string.IsNullOrEmpty(receipt.EmvCardDescription))
                {
                    sb.AppendLine(receipt.EmvCardDescription + " " + receipt.EntryType);
                }
                sb.AppendLine("AID:" + receipt.EmvAid);
                sb.AppendLine("AC:" + receipt.EmvAc);
                sb.AppendLine("UN:" + receipt.EmvUn);
                sb.AppendLine("TVR:" + receipt.EmvTvr + " TSI:" + receipt.EmvTsi);
                sb.AppendLine("");
            }
            // Evertec's own official receipt template guide (Informacion de recibos para los
            // integradores) shows the legal acknowledgement text only on the Merchant Copy -
            // the Customer Copy examples go straight from the EMV block to the footer.
            // Confirmed directly against the PDF's HTML templates (Contactless/Debit/Manual
            // Entry) and by Hans Corujo.
            sb.AppendLine(ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_FOOTER1 ?? "*** CUSTOMER COPY ***");
            sb.AppendLine(ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_FOOTER2 ?? "Thank you for being our");
            sb.AppendLine(ProjectConstants.Instance.CARD_PAYMENT_VERIZON_RECEIPT_FOOTER3 ?? "valued customer");

            return sb.ToString();
        }
    }
}
