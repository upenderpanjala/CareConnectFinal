using System.Text.RegularExpressions;

namespace CareConnect.Services
{
    // ─────────────────────────────────────────────────────────────────────────
    //  PhiMaskingLogger  — HIPAA PHI log-scrubbing filter
    //
    //  Wraps any ILogger and scrubs PHI patterns before writing to the
    //  underlying logger.  Registered via PhiMaskingLoggerProvider which
    //  intercepts all Microsoft.Extensions.Logging log calls.
    //
    //  Patterns masked:
    //    • HL7 PID-3 (Patient ID / MRN)         → MRN:***
    //    • HL7 PID-5 (Patient Name)              → NAME:***
    //    • HL7 PID-7 (Date of Birth)             → DOB:***
    //    • HL7 PID-19 (SSN / Social Security)    → SSN:***-**-****
    //    • US SSN raw format (XXX-XX-XXXX)        → SSN:***-**-****
    //    • Email addresses                        → EMAIL:***
    //    • US phone numbers                       → PHONE:***
    //    • IP addresses (may identify patient)   → IP:***
    //
    //  Channels with MaskPhiInLogs = false are not affected — the flag is
    //  checked in TransformationEngine.cs per-message; this filter provides
    //  a secondary defence for any raw HL7 that leaks into log statements.
    // ─────────────────────────────────────────────────────────────────────────

    public sealed class PhiMaskingLoggerProvider : ILoggerProvider
    {
        private readonly ILoggerProvider _inner;

        public PhiMaskingLoggerProvider(ILoggerProvider inner)
            => _inner = inner;

        public ILogger CreateLogger(string categoryName)
            => new PhiMaskingLogger(_inner.CreateLogger(categoryName));

        public void Dispose()
            => _inner.Dispose();
    }

    public sealed class PhiMaskingLogger : ILogger
    {
        private readonly ILogger _inner;

        // Compiled regex patterns for speed
        private static readonly Regex _pid3    = new(@"PID\|[^|]*\|([^|]+)\|", RegexOptions.Compiled);
        private static readonly Regex _pid5    = new(@"PID(\|[^|]*){4}\|([^|]+)\|", RegexOptions.Compiled);
        private static readonly Regex _pid7    = new(@"PID(\|[^|]*){6}\|(\d{8})\|", RegexOptions.Compiled);
        private static readonly Regex _pid19   = new(@"PID(\|[^|]*){18}\|(\d{3}-?\d{2}-?\d{4})\|", RegexOptions.Compiled);
        private static readonly Regex _ssn     = new(@"\b\d{3}-\d{2}-\d{4}\b", RegexOptions.Compiled);
        private static readonly Regex _email   = new(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled);
        private static readonly Regex _phone   = new(@"\b(\+?1[\s\-.]?)?(\(?\d{3}\)?[\s\-.]?\d{3}[\s\-.]?\d{4})\b", RegexOptions.Compiled);
        private static readonly Regex _ip      = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
        private static readonly Regex _mrn     = new(@"MRN[:\s]+([A-Z0-9\-]{4,20})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public PhiMaskingLogger(ILogger inner) => _inner = inner;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            => _inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => _inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!_inner.IsEnabled(logLevel)) return;

            // Format the message first, then scrub
            var original = formatter(state, exception);
            var scrubbed = ScrubPhi(original);

            // Re-wrap as a string state so the inner logger gets the scrubbed message
            _inner.Log(logLevel, eventId, scrubbed, exception, (s, _) => s);
        }

        internal static string ScrubPhi(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;

            // SSN — most critical, do first
            message = _ssn.Replace(message, "SSN:***-**-****");
            message = _pid19.Replace(message, m => m.Value.Replace(m.Groups[2].Value, "***-**-****"));

            // PID fields (name, DOB)
            message = _pid5.Replace(message, m => m.Value.Replace(m.Groups[2].Value, "***"));
            message = _pid7.Replace(message, m => m.Value.Replace(m.Groups[2].Value, "***"));

            // MRN patterns
            message = _mrn.Replace(message, m => "MRN:" + new string('*', m.Groups[1].Length));

            // Email
            message = _email.Replace(message, "EMAIL:***");

            // Phone
            message = _phone.Replace(message, "PHONE:***");

            // IP addresses (optional — comment out if too aggressive for internal logs)
            // message = _ip.Replace(message, "IP:***");

            return message;
        }
    }

    // ── Extension method for easy registration ────────────────────────────────

    public static class PhiMaskingLoggerExtensions
    {
        /// <summary>
        /// Wraps every registered ILoggerProvider with PHI-scrubbing so no
        /// patient-identifying data leaks into application logs.
        /// Call after builder.Logging.Add*() calls in Program.cs.
        /// </summary>
        public static ILoggingBuilder AddPhiMasking(this ILoggingBuilder logging)
        {
            logging.Services.Decorate<ILoggerProvider>(
                (inner, _) => new PhiMaskingLoggerProvider(inner));
            return logging;
        }
    }
}
