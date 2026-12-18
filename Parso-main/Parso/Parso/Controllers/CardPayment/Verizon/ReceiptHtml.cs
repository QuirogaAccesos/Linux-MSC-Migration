#nullable disable
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Parso.Controllers.CardPayment.Verizon
{
    /// <summary>
    ///  Turns the finished receipt the datafono returns in the /sale response
    ///  (receipt_output.merchant / receipt_output.customer) into the plain lines this tool
    ///  prints on the 58mm thermal printer.
    ///
    ///  Why parse it instead of composing the receipt ourselves: everything Evertec kept
    ///  rejecting us for - which field goes on which copy, the exact labels, the PAN mask, the
    ///  zero-padding, the legal text, the store name - is already decided by the terminal in
    ///  that HTML. Reading it means we stop guessing; the only thing left to us is fitting the
    ///  lines to the paper width.
    ///
    ///  The parsing is deliberately structure-aware rather than a blind tag strip: the receipt
    ///  is laid out as HTML tables, so the cells of one row have to end up on ONE line.
    ///  Stripping tags naively would put "AMOUNT:", "$" and "1.00" on three separate lines.
    /// </summary>
    public static class ReceiptHtml
    {
        public static string ToPlainText(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return "";
            }

            var text = html;
            text = Regex.Replace(text, "<style.*?</style>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            // The logo is the terminal's own ath_logo.png, which we don't have and don't need -
            // this tool prints its own configured logo/QR separately.
            text = Regex.Replace(text, "<img[^>]*>", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);

            text = Regex.Replace(text, "<tr[^>]*>(.*?)</tr>", RowToLine, RegexOptions.Singleline | RegexOptions.IgnoreCase);

            text = Regex.Replace(text, "</(p|div|table)>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", "");
            text = WebUtility.HtmlDecode(text);

            // The currency symbol sits in its own table cell, so joining a row yields
            // "TOTAL: $ 1.12"; put it back against the number.
            text = Regex.Replace(text, @"\$\s+(?=[0-9])", "$$");

            return Normalize(text);
        }

        /// <summary>Collapses one table row into a single line by joining its cells.</summary>
        private static string RowToLine(Match row)
        {
            var cells = Regex.Matches(row.Groups[1].Value, "<t[dh][^>]*>(.*?)</t[dh]>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            var parts = new List<string>();
            foreach (Match cell in cells)
            {
                var value = Regex.Replace(cell.Groups[1].Value, "<[^>]+>", "");
                value = WebUtility.HtmlDecode(value);
                value = Regex.Replace(value, @"\s+", " ").Trim();
                if (value.Length > 0)
                {
                    parts.Add(value);
                }
            }

            // The layout is full of empty spacer rows; dropping them (instead of emitting a
            // blank line each) is what keeps the printed receipt from coming out double-spaced.
            if (parts.Count == 0)
            {
                return "";
            }

            return "\n" + string.Join(" ", parts.ToArray());
        }

        /// <summary>Trims each line and collapses runs of blank lines to one, so the spacer
        /// rows and empty cells the layout is full of don't turn into a receipt full of gaps.</summary>
        private static string Normalize(string text)
        {
            var lines = new List<string>();
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = Regex.Replace(raw, @"\s+", " ").Trim();
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
                else if (lines.Count > 0 && lines[lines.Count - 1].Length > 0)
                {
                    lines.Add("");
                }
            }

            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            return string.Join("\n", lines.ToArray());
        }

        /// <summary>Inserts a test-only label (Evertec asks for one on row 1D) right after the
        /// SALE heading, which is where our own templates used to carry it.</summary>
        public static string WithNote(string text, string note)
        {
            if (string.IsNullOrEmpty(note) || string.IsNullOrEmpty(text))
            {
                return text;
            }

            var lines = new List<string>(text.Split('\n'));
            var index = lines.FindIndex(l => l.Trim().Equals("SALE", StringComparison.OrdinalIgnoreCase));
            lines.Insert(index >= 0 ? index + 1 : 0, note);
            return string.Join("\n", lines.ToArray());
        }
    }
}
