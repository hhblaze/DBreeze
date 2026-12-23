using System;
using System.Globalization;
using System.Text;

namespace DBreeze.Utils
{
    public static partial class Biser
    {
        // JS numbers are milliseconds. The JSON number is an unsigned rendering
        // of a signed tick delta, truncated to whole milliseconds toward zero.
        private static class Dates
        {
            private const long LastMillisecond = 253402300799999L;
            private const long Unit = TimeSpan.TicksPerMillisecond;
            private const long PastEnd = (LastMillisecond + 1) * Unit;

            internal static long JsMilliseconds(DateTime value)
            {
                if (value.Kind != DateTimeKind.Utc)
                    value = value.ToUniversalTime();
                // Preserve the established rounding (including half-to-even).
                long milliseconds = Convert.ToInt64((value - DateTime.UnixEpoch).TotalMilliseconds);
                return Math.Min(milliseconds, LastMillisecond);
            }

            internal static DateTime ReadJs(long milliseconds)
            {
                // Validate before integer multiplication, including Int64 extremes.
                if (milliseconds < -62135596800000L || milliseconds > LastMillisecond)
                {
                    if (milliseconds != LastMillisecond + 1)
                        throw new ArgumentOutOfRangeException(nameof(milliseconds));
                    // Older encoders rounded the last fraction of 9999 into year 10000.
                    milliseconds = LastMillisecond;
                }
                return DateTime.UnixEpoch.AddTicks(milliseconds * Unit);
            }

            internal static void AppendTicks(StringBuilder builder, DateTime value)
            {
                // A short remaining StringBuilder chunk would otherwise cause a
                // temporary decimal string. UInt64 needs at most 20 digits.
                Span<char> digits = stackalloc char[20];
                JsonTicks(value).TryFormat(digits, out int length, provider: CultureInfo.InvariantCulture);
                builder.Append(digits[..length]);
            }

            internal static void AppendIso(StringBuilder builder, DateTime value)
            {
                // The longest round-trip form ends in a six-character UTC offset.
                Span<char> text = stackalloc char[33];
                value.TryFormat(text, out int length, "O", CultureInfo.InvariantCulture);
                builder.Append('"').Append(text[..length]).Append('"');
            }

            private static ulong JsonTicks(DateTime value)
            {
                if (value.Kind != DateTimeKind.Utc)
                    value = value.ToUniversalTime();
                long ticks = value.Ticks - DateTime.UnixEpoch.Ticks;
                return unchecked((ulong)(ticks - ticks % Unit));
            }

            internal static DateTime ReadJson(ulong raw, string wrapper = null)
            {
                if (raw < PastEnd)
                    return DateTime.UnixEpoch.AddTicks((long)raw / Unit * Unit);

                // Recover only the two forms the old writer could emit outside
                // the positive range. Arbitrary unsigned values remain invalid.
                if (wrapper != null && (!wrapper.StartsWith("/Date(", StringComparison.Ordinal) ||
                    !wrapper.EndsWith(")/", StringComparison.Ordinal)))
                    throw new ArgumentOutOfRangeException(nameof(raw));
                if (raw == PastEnd)
                    return DateTime.UnixEpoch.AddTicks(PastEnd - Unit);
                long delta = unchecked((long)raw);
                if (delta < 0 && delta >= -DateTime.UnixEpoch.Ticks && delta % Unit == 0)
                    return DateTime.UnixEpoch.AddTicks(delta);
                throw new ArgumentOutOfRangeException(nameof(raw));
            }

            internal static DateTime ParseIso(string text)
            {
                // Only numeric offsets near a calendar end can overflow either
                // conversion. Z, unqualified clocks and other formats keep the CLR parser.
                if (text.Length >= 25 && (text[0] == '0' || text[0] == '9') &&
                    (text[^6] == '+' || text[^6] == '-') && text[^3] == ':')
                {
                    ReadOnlySpan<char> date = text.AsSpan(0, 10);
                    // Two offsets of opposite signs can differ by up to 28 hours.
                    if (date.SequenceEqual("0001-01-01") || date.SequenceEqual("0001-01-02") ||
                        date.SequenceEqual("9999-12-30") || date.SequenceEqual("9999-12-31"))
                    {
                        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
                        {
                            DateTime utc = instant.UtcDateTime;
                            DateTime local = utc.ToLocalTime();
                            if ((local == DateTime.MinValue || local == DateTime.MaxValue) && local.ToUniversalTime() != utc)
                                return utc;
                            return local;
                        }
                        // A local value at a calendar endpoint can be valid even
                        // when its UTC equivalent cannot fit in a DateTimeOffset.
                        if (DateTime.TryParseExact(text.AsSpan(0, text.Length - 6), "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime clock) &&
                            TimeSpan.TryParseExact(text.AsSpan(text.Length - 5), @"hh\:mm",
                                CultureInfo.InvariantCulture, out TimeSpan offset) && offset.TotalHours <= 14)
                            return AtBoundary(clock.Ticks, text[^6] == '-' ? -offset.Ticks : offset.Ticks);
                    }
                }
                return DateTime.Parse(text, null, DateTimeStyles.RoundtripKind);
            }

            private static DateTime AtBoundary(long clockTicks, long offsetTicks)
            {
                long utcTicks = clockTicks - offsetTicks;
                var utc = new DateTime(Math.Clamp(utcTicks, 0, DateTime.MaxValue.Ticks), DateTimeKind.Utc);
                long localTicks = utcTicks + TimeZoneInfo.Local.GetUtcOffset(utc).Ticks;
                if (localTicks >= 0 && localTicks <= DateTime.MaxValue.Ticks)
                    return new DateTime(localTicks, DateTimeKind.Local);
                throw new FormatException("The date is outside both the UTC and local DateTime ranges.");
            }
        }
    }
}
