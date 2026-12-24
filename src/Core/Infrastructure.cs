// Shared infrastructure: exceptions, clock, validation, money helpers and CSV output.
// Language level: C# 3.0 (Visual Studio 2010 / .NET Framework 3.5 SP1 profile).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PropertyInsurance.Core
{
    /// <summary>Base class for all expected application errors.</summary>
    public class PropertyInsuranceException : Exception
    {
        public PropertyInsuranceException(string message) : base(message) { }
        public PropertyInsuranceException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>One or more field validation failures.</summary>
    public class ValidationException : PropertyInsuranceException
    {
        private readonly List<string> errors;
        public ValidationException(IEnumerable<string> errors)
            : base(string.Join("; ", new List<string>(errors).ToArray()))
        {
            this.errors = new List<string>(errors);
        }
        public IList<string> Errors { get { return errors; } }
    }

    /// <summary>A business rule (status transition, limit, approval) was violated.</summary>
    public class BusinessRuleException : PropertyInsuranceException
    {
        public BusinessRuleException(string message) : base(message) { }
    }

    /// <summary>The caller lacks the permission required at the service boundary.</summary>
    public class AccessDeniedException : PropertyInsuranceException
    {
        public AccessDeniedException(string message) : base(message) { }
    }

    /// <summary>Optimistic concurrency failure: the row changed since it was read.</summary>
    public class ConcurrencyException : PropertyInsuranceException
    {
        public ConcurrencyException(string message) : base(message) { }
    }

    /// <summary>The datastore is unreachable, not the demo store, or otherwise unusable.</summary>
    public class DatastoreException : PropertyInsuranceException
    {
        public DatastoreException(string message) : base(message) { }
        public DatastoreException(string message, Exception inner) : base(message, inner) { }
    }

    public interface IClock
    {
        DateTime Now { get; }
        DateTime Today { get; }
    }

    public sealed class SystemClock : IClock
    {
        public DateTime Now { get { return DateTime.Now; } }
        public DateTime Today { get { return DateTime.Today; } }
    }

    /// <summary>Settable clock used by tests and by batch jobs run "as of" a date.</summary>
    public sealed class FixedClock : IClock
    {
        private DateTime now;
        public FixedClock(DateTime now) { this.now = now; }
        public DateTime Now { get { return now; } }
        public DateTime Today { get { return now.Date; } }
        public void Set(DateTime value) { now = value; }
        public void AdvanceDays(int days) { now = now.AddDays(days); }
    }

    /// <summary>Money helpers. All amounts are System.Decimal rounded to two places.</summary>
    public static class Money
    {
        public static decimal Round(decimal value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>Splits an amount into n parts that sum exactly to the amount.</summary>
        public static decimal[] Split(decimal total, int parts)
        {
            if (parts < 1) throw new ArgumentOutOfRangeException("parts");
            decimal[] result = new decimal[parts];
            decimal each = Math.Floor(total * 100m / parts) / 100m;
            decimal assigned = 0m;
            for (int i = 0; i < parts - 1; i++)
            {
                result[i] = each;
                assigned += each;
            }
            result[parts - 1] = Round(total - assigned);
            return result;
        }

        public static string Format(decimal value)
        {
            return value.ToString("N2", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Collects field-level validation messages and throws them together.</summary>
    public sealed class Validator
    {
        private readonly List<string> errors = new List<string>();

        public bool IsValid { get { return errors.Count == 0; } }
        public IList<string> Errors { get { return errors; } }

        public Validator Required(string field, string value, int maxLength)
        {
            if (value == null || value.Trim().Length == 0)
            {
                errors.Add(field + " is required");
            }
            else if (value.Length > maxLength)
            {
                errors.Add(field + " must be at most " + maxLength + " characters");
            }
            return this;
        }

        public Validator Optional(string field, string value, int maxLength)
        {
            if (value != null && value.Length > maxLength)
            {
                errors.Add(field + " must be at most " + maxLength + " characters");
            }
            return this;
        }

        public Validator Positive(string field, decimal value)
        {
            if (value <= 0m) errors.Add(field + " must be greater than zero");
            return this;
        }

        public Validator NonNegative(string field, decimal value)
        {
            if (value < 0m) errors.Add(field + " must not be negative");
            return this;
        }

        public Validator Range(string field, int value, int min, int max)
        {
            if (value < min || value > max)
            {
                errors.Add(field + " must be between " + min + " and " + max);
            }
            return this;
        }

        public Validator MaxDecimals(string field, decimal value, int places)
        {
            if (Math.Round(value, places) != value)
            {
                errors.Add(field + " must have at most " + places + " decimal places");
            }
            return this;
        }

        public Validator Email(string field, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                int at = value.IndexOf('@');
                bool ok = at > 0 && at == value.LastIndexOf('@') && value.IndexOf('.', at) > at + 1
                    && !value.EndsWith(".") && value.IndexOf(' ') < 0 && value.Length <= 120;
                if (!ok) errors.Add(field + " is not a valid e-mail address");
            }
            return this;
        }

        public Validator PostalCode(string field, string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 5) { errors.Add(field + " must be five digits"); return this; }
            foreach (char c in value)
            {
                if (c < '0' || c > '9') { errors.Add(field + " must be five digits"); break; }
            }
            return this;
        }

        public Validator State(string field, string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 2 || !char.IsUpper(value[0]) || !char.IsUpper(value[1]))
            {
                errors.Add(field + " must be a two-letter upper-case state code");
            }
            return this;
        }

        public Validator Date(string field, DateTime value, DateTime min, DateTime max)
        {
            if (value < min || value > max)
            {
                errors.Add(field + " must be between " + min.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    + " and " + max.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            return this;
        }

        public Validator That(bool condition, string message)
        {
            if (!condition) errors.Add(message);
            return this;
        }

        public void ThrowIfInvalid()
        {
            if (errors.Count > 0) throw new ValidationException(errors);
        }
    }

    /// <summary>Builds RFC 4180 style CSV with formula-injection neutralisation.</summary>
    public static class Csv
    {
        public static string Escape(string value)
        {
            if (value == null) return string.Empty;
            string v = value;
            if (v.Length > 0 && (v[0] == '=' || v[0] == '+' || v[0] == '-' || v[0] == '@'))
            {
                v = "'" + v;
            }
            bool quote = v.IndexOf(',') >= 0 || v.IndexOf('"') >= 0 || v.IndexOf('\r') >= 0 || v.IndexOf('\n') >= 0;
            if (!quote) return v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        public static string Line(IEnumerable<string> cells)
        {
            StringBuilder sb = new StringBuilder();
            bool first = true;
            foreach (string cell in cells)
            {
                if (!first) sb.Append(',');
                sb.Append(Escape(cell));
                first = false;
            }
            return sb.ToString();
        }

        public static string Build(IList<string> header, IList<IList<string>> rows)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Line(header)).Append("\r\n");
            foreach (IList<string> row in rows)
            {
                sb.Append(Line(row)).Append("\r\n");
            }
            return sb.ToString();
        }
    }

    public static class Text
    {
        public static string Truncate(string value, int max)
        {
            if (value == null) return string.Empty;
            return value.Length <= max ? value : value.Substring(0, max - 3) + "...";
        }

        public static string Fmt(DateTime? value)
        {
            return value.HasValue ? value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
        }

        public static string Fmt(DateTime value)
        {
            return value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static string Fmt(decimal value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static bool IsBlank(string value)
        {
            return value == null || value.Trim().Length == 0;
        }

        /// <summary>Escapes % _ [ for use inside a SQL LIKE pattern with ESCAPE '\'.</summary>
        public static string EscapeLike(string value)
        {
            return value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
        }
    }
}
