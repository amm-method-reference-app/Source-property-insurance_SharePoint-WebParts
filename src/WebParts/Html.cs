// Output encoding and input parsing helpers for the web parts. Every value rendered goes through Html.Enc unless it is a
// SafeHtml built by this class from encoded pieces.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web;
using PropertyInsurance.Core;

namespace PropertyInsurance.Web
{
    public sealed class SafeHtml
    {
        public readonly string Value;
        public SafeHtml(string value) { Value = value; }
    }

    public static class Html
    {
        public static string Enc(string s)
        {
            return HttpUtility.HtmlEncode(s ?? string.Empty);
        }

        public static SafeHtml Link(string text, string url)
        {
            return new SafeHtml("<a href=\"" + HttpUtility.HtmlAttributeEncode(url) + "\">" + Enc(text) + "</a>");
        }

        public static string Cell(object value)
        {
            if (value == null) return string.Empty;
            SafeHtml safe = value as SafeHtml;
            if (safe != null) return safe.Value;
            if (value is decimal) return Enc(Money.Format((decimal)value));
            if (value is DateTime) return Enc(Text.Fmt((DateTime)value));
            if (value is bool) return (bool)value ? "Yes" : "No";
            return Enc(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        public static string Notice(string message, bool ok)
        {
            return "<div class=\"" + (ok ? "pi-ok" : "pi-error") + "\" role=\"" + (ok ? "status" : "alert") + "\">" + Enc(message) + "</div>";
        }

        public static string Heading(string text)
        {
            return "<h3 class=\"pi-h\">" + Enc(text) + "</h3>";
        }

        public static string Paragraph(string text)
        {
            return "<p>" + Enc(text) + "</p>";
        }

        public static string Pairs(params string[] labelsAndValues)
        {
            StringBuilder sb = new StringBuilder("<table class=\"pi-pairs\">");
            for (int i = 0; i + 1 < labelsAndValues.Length; i += 2)
            {
                sb.Append("<tr><th scope=\"row\">").Append(Enc(labelsAndValues[i])).Append("</th><td>").Append(Enc(labelsAndValues[i + 1])).Append("</td></tr>");
            }
            return sb.Append("</table>").ToString();
        }
    }

    /// <summary>Result table: strings are encoded, SafeHtml is passed through, money and dates are formatted.</summary>
    public sealed class HtmlTable
    {
        private readonly string[] headers;
        private readonly List<object[]> rows = new List<object[]>();
        private readonly string emptyText;

        public HtmlTable(string emptyText, params string[] headers)
        {
            this.emptyText = emptyText;
            this.headers = headers;
        }

        public int Count { get { return rows.Count; } }

        public HtmlTable Add(params object[] cells)
        {
            rows.Add(cells);
            return this;
        }

        public override string ToString()
        {
            if (rows.Count == 0) return "<p class=\"pi-empty\">" + Html.Enc(emptyText) + "</p>";
            StringBuilder sb = new StringBuilder("<table class=\"pi-table\"><thead><tr>");
            foreach (string h in headers) sb.Append("<th scope=\"col\">").Append(Html.Enc(h)).Append("</th>");
            sb.Append("</tr></thead><tbody>");
            foreach (object[] row in rows)
            {
                sb.Append("<tr>");
                foreach (object cell in row) sb.Append("<td>").Append(Html.Cell(cell)).Append("</td>");
                sb.Append("</tr>");
            }
            return sb.Append("</tbody></table>").ToString();
        }
    }

    /// <summary>Parses form text into typed values, reporting problems as ValidationException (shown to the user).</summary>
    public static class Input
    {
        private static ValidationException Bad(string field, string what)
        {
            return new ValidationException(new string[] { field + " must be " + what + "." });
        }

        public static decimal Decimal(string raw, string field)
        {
            decimal v;
            if (raw == null || !decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v)) throw Bad(field, "a number such as 1250.00");
            return v;
        }

        public static int Int(string raw, string field)
        {
            int v;
            if (raw == null || !int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) throw Bad(field, "a whole number");
            return v;
        }

        public static DateTime Date(string raw, string field)
        {
            DateTime v;
            if (raw == null || !DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out v)) throw Bad(field, "a date written yyyy-mm-dd");
            return v;
        }

        public static DateTime? OptionalDate(string raw, string field)
        {
            return Text.IsBlank(raw) ? (DateTime?)null : Date(raw, field);
        }

        public static string Trim(string raw)
        {
            return raw == null ? string.Empty : raw.Trim();
        }
    }
}
