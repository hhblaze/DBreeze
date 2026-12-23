using DBreeze.Utils;
using Style = DBreeze.Utils.Biser.JsonSettings.DateTimeStyle;

internal static class BiserDateTests
{
    private static readonly DateTime Epoch = DateTime.UnixEpoch;
    private static readonly DateTime Last = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
    private static readonly DateTime LastMillisecond = Last.AddTicks(-9999);

    internal static void Run()
    {
        foreach (var date in new[] { DateTime.MinValue, Epoch.AddTicks(-1), Epoch, Last, LastMillisecond })
        {
            var bytes = new Biser.Encoder().Add(date).Add((DateTime?)date).Add((DateTime?)null).Encode();
            var reader = new Biser.Decoder(bytes);
            Check(reader.GetDateTime().Ticks == date.Ticks && reader.GetDateTime_NULL()?.Ticks == date.Ticks &&
                reader.GetDateTime_NULL() == null, "Binary dates must keep exact ticks.");
        }
        CheckJs();
        foreach (var format in new[] { Style.Default, Style.EpochTime })
            CheckNumeric(format);
        foreach (var format in new[] { Style.ISO, Style.Javascript })
            CheckText(format);
    }

    private static void CheckJs()
    {
        foreach (var (value, milliseconds) in new (DateTime, long)[]
        {
            (DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), -62135596800000L),
            (Epoch.AddTicks(-15000), -2), (Epoch.AddTicks(-5000), 0),
            (Epoch.AddTicks(5000), 0), (Epoch.AddTicks(15000), 2),
            (Last.AddTicks(-5001), 253402300799999L), (Last, 253402300799999L)
        })
        {
            var bytes = new Biser.Encoder().JSAdd(value).JSAdd(7L).Encode();
            Check(new Biser.Decoder(bytes).JSGetLong() == milliseconds, "JS rounding or units.");
            var reader = new Biser.Decoder(bytes);
            var utc = reader.JSGetDate();
            Check(utc == Epoch.AddMilliseconds(milliseconds) && utc.Kind == DateTimeKind.Utc &&
                reader.JSGetLong() == 7, "JS date or next field.");
        }
        byte[] old = { 0x80, 0xF0, 0xFE, 0xA1, 0xFA, 0x9D, 0x73 };
        Check(new Biser.Decoder(old).JSGetDate() == LastMillisecond, "Legacy JS overflow.");
        foreach (long ms in new[] { -62135596800001L, 253402300800001L })
            Throws<ArgumentOutOfRangeException>(() => new Biser.Decoder(new Biser.Encoder().JSAdd(ms).Encode()).JSGetDate());
        // Int64 extremes must fail before the scale conversion can wrap.
        foreach (long ms in new[] { long.MinValue, long.MaxValue, 1L << 60 })
            Throws<ArgumentOutOfRangeException>(() => new Biser.Decoder(new Biser.Encoder().Add(ms).Encode()).JSGetDate());
    }

    private static void CheckNumeric(Style format)
    {
        var settings = new Biser.JsonSettings { DateFormat = format };
        string Wrap(string digits) => format == Style.Default ? "\"\\/Date(" + digits + ")\\/\"" : digits;
        DateTime Decode(string digits) => new Biser.JsonDecoder(Wrap(digits), settings).GetDateTime();

        foreach (var (value, digits, expected) in new[]
        {
            (Epoch.AddTicks(-10000), "18446744073709541616", Epoch.AddTicks(-10000)),
            (Epoch.AddTicks(-9999), "0", Epoch),
            (Epoch.AddTicks(19999), "10000", Epoch.AddTicks(10000)),
            (LastMillisecond, "2534023007999990000", LastMillisecond),
            (Last, "2534023007999990000", LastMillisecond)
        })
        {
            string json = new Biser.JsonEncoder(settings).Add("d", value).Add("n", (DateTime?)value).Add("i", 7).GetJSON();
            string token = Wrap(digits);
            Check(json == "{\"d\":" + token + ",\"n\":" + token + ",\"i\":7}", "Numeric wire format.");
            var reader = new Biser.JsonDecoder(json, settings);
            int count = 0;
            foreach (var key in reader.GetDictionary<string>())
            {
                if (key == "i")
                    Check(reader.GetInt() == 7, "Next field.");
                else
                {
                    var date = key == "d" ? reader.GetDateTime() : reader.GetDateTime_NULL().Value;
                    Check(date.Kind == DateTimeKind.Utc && date == expected, "Numeric date.");
                }
                count++;
            }
            Check(count == 3, "Missing date field.");
        }
        Check(new Biser.JsonEncoder(settings).Add("min", DateTime.MinValue).Add("none", (DateTime?)null).GetJSON() == "{}",
            "Omitted properties.");
        Check(new Biser.JsonDecoder("null", settings).GetDateTime_NULL() == null, "Nullable input.");
        Check(Decode("2534023008000000000") == LastMillisecond, "Legacy JSON maximum.");
        Check(Decode("17825388105709551616").Ticks == 0, "Legacy JSON minimum.");
        Check(Decode("9999") == Epoch, "Existing read precision.");
        foreach (string invalid in new[] { "2534023008000000001", "18446744073709551615", "17825388105709541616" })
            Throws<ArgumentOutOfRangeException>(() => Decode(invalid));
        Throws<OverflowException>(() => Decode("-1"));
        if (format == Style.Default)
        {
            foreach (string value in new[] { "abcdef2534023008000000000xy", "/Date(18446744073709541616xx" })
                Throws<ArgumentOutOfRangeException>(() =>
                    new Biser.JsonDecoder("\"" + value + "\"", settings).GetDateTime());
        }
    }

    private static void CheckText(Style format)
    {
        var settings = new Biser.JsonSettings { DateFormat = format };
        DateTime Read(string iso) => new Biser.JsonDecoder("\"" + iso + "\"", settings).GetDateTime();
        Check(Read("0001-01-01T00:00:00").Kind == DateTimeKind.Unspecified, "Missing zone.");
        Check(Read("9999-12-31T23:59:59.9999999Z").Kind == DateTimeKind.Utc, "UTC suffix.");
        foreach (var input in new[] { "0001-01-01T00:00:00+00:00", "0001-01-02T00:00:00+14:00",
            "9999-12-30T23:59:59-14:00", "9999-12-31T23:59:59.9999999+00:00" })
        {
            var absolute = DateTimeOffset.Parse(input, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
            var result = Read(input);
            Check(result.ToUniversalTime() == absolute, "Boundary wrapped or shifted.");
            long ticks = absolute.Ticks + TimeZoneInfo.Local.GetUtcOffset(absolute).Ticks;
            Check(result.Kind == (ticks < 0 || ticks > DateTime.MaxValue.Ticks ? DateTimeKind.Utc : DateTimeKind.Local),
                "Boundary kind.");
        }
        Throws<FormatException>(() => Read("9999-12-31T23:59:59+14:01"));
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}
