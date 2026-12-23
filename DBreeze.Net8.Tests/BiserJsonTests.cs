using DBreeze.Utils;
using System.Text.Json;
using Decoder = DBreeze.Utils.Biser.JsonDecoder;
using Encoder = DBreeze.Utils.Biser.JsonEncoder;
using Style = DBreeze.Utils.Biser.JsonSettings.JsonStringStyle;

internal static class BiserJsonTests
{
    internal static void Run()
    {
        foreach (bool checkNull in new[] { false, true })
        {
            foreach (string gap in new[] { "", " \r\n\t" })
            {
                var decoder = new Decoder("[" + gap + "],{" + gap + "},42");
                Check(!decoder.GetList(checkNull).Any());
                Check(!decoder.GetDictionary<string>(checkNull).Any());
                Check(decoder.GetInt() == 42);
            }
            var nested = new Decoder("{\"a\":[],\"b\":{},\"c\":[[],{},7],\"d\":42}");
            int n = 0;
            foreach (string key in nested.GetDictionary<string>(checkNull))
            {
                switch (key)
                {
                    case "a": Check(!nested.GetList(checkNull).Any()); break;
                    case "b": Check(!nested.GetDictionary<string>(checkNull).Any()); break;
                    case "c":
                        int item = 0;
                        foreach (int signal in nested.GetList(checkNull))
                        {
                            Check(signal == 1);
                            if (item++ < 2) nested.SkipValue();
                            else Check(nested.GetInt() == 7);
                        }
                        Check(item == 3);
                        break;
                    case "d": Check(nested.GetInt() == 42); break;
                    default: throw new Exception(key);
                }
                n++;
            }
            Check(n == 4);
        }

        for (int count = 0; count <= 12; count++)
        {
            string slashes = new string('\\', count);
            string key = "a " + slashes;
            string value = "a b [ ] } , \" " + slashes;
            var encoder = new Encoder().Add(key, value).Add("after", 42);
            foreach (Style style in Enum.GetValues<Style>())
            {
                var json = encoder.GetJSON(style);
                using var doc = JsonDocument.Parse(json);
                Check(doc.RootElement.GetProperty(key).GetString() == value);
                var dec = new Decoder(json);
                var keys = new List<string>();
                foreach (string name in dec.GetDictionary<string>())
                {
                    keys.Add(name);
                    if (name == key) Check(dec.GetString() == value);
                    else Check(dec.GetInt() == 42);
                }
                Check(keys.SequenceEqual(new[] { key, "after" }));
            }
            foreach (var sample in new[] { "[\"x]y\",7]", "{\"k}\":\"{a\"}", "[{\"k\":[\"\\\"]}\"]}]", encoder.GetJSON(), "null", "-2", "true", "\"a\\\"b\"" })
            {
                var d = new Decoder("[" + sample + "," + sample + ",42]");
                int i = 0;
                foreach (int _ in d.GetList())
                {
                    if (i++ < 2) d.SkipValue();
                    else Check(d.GetInt() == 42);
                }
                Check(i == 3);
            }
        }

        AppContext.TryGetSwitch("DBreeze.Biser.Json.EscapeControlCharacters", out bool escape);
        for (int i = 0; i < 32; i++)
        {
            string k = "a" + (char)i + "b";
            string v = "x" + (char)i + "\\n\\u000a\"";
            string json = new Encoder().Add(k, v).GetJSON();
            if (escape)
            {
                using var doc = JsonDocument.Parse(json);
                Check(doc.RootElement.GetProperty(k).GetString() == v);
            }
            else Check(json == "{\"" + k + "\":\"x" + (char)i + "\\\\n\\\\u000a\\\"\"}");
            var pair = new Decoder(json);
            foreach (var name in pair.GetDictionary<string>())
                Check(name == k && pair.GetString() == v);
            Check(new Decoder("\"a\\u" + i.ToString("X4") + "b\"").GetString() == k);
            Check(new Decoder("\"" + k + "\"").GetString() == k);
        }
        Check(new Decoder("\"\\b\\f\\n\\r\\t\\/\\uD83D\\uDE00\"").GetString() == "\b\f\n\r\t/😀");
        var guid = Guid.Parse("00000001-4455-6677-8899-aabbccddeeff");
        foreach (string format in new[] { "D", "N", "X", "B", "P" })
            Check(new Decoder("\"" + guid.ToString(format) + "\"").GetGuid() == guid);
        Check(new Decoder("null").GetGuid_NULL() == null);

        var config = new Biser.JsonSettings();
        var e = new Encoder(config);
        e.Add("a", 1);
        string first = e.GetJSON();
        string pretty = e.GetJSON(Style.Prettify);
        Check(ReferenceEquals(first, e.GetJSON()) && ReferenceEquals(pretty, e.GetJSON(Style.Prettify)));
        Check(config.JsonStringFormat == Style.Default && new Encoder(config).Add("b", 2).GetJSON() == "{\"b\":2}");

        int opened = 0, closed = 0;
        IEnumerable<int> Once()
        {
            Check(++opened == 1);
            try { yield return 7; yield return 8; }
            finally { closed++; }
        }
        e.Add("ids", Once(), n => e.Add(n)).Add("empty", Array.Empty<int>(), n => e.Add(n))
            .Add("absent", (IEnumerable<int>)null, n => e.Add(n)).Add("b", 2);
        Check(opened == 1 && closed == 1 && first == "{\"a\":1}");
        Check(e.GetJSON() == "{\"a\":1,\"ids\":[7,8],\"empty\":[],\"b\":2}");
        using var rendered = JsonDocument.Parse(e.GetJSON(Style.Prettify));
        Check(rendered.RootElement.GetProperty("ids")[1].GetInt32() == 8);
        var nestedArray = new Encoder();
        nestedArray.Add("m", new[] { 1, 2 }, k => nestedArray.Add(new[] { k, k }, x => nestedArray.Add(x)));
        Check(nestedArray.GetJSON() == "{\"m\":[[1,1],[2,2]]}");

        IEnumerable<int> Fails()
        {
            yield return 3;
            throw new FormatException();
        }
        foreach (bool iterator in new[] { false, true })
        {
            var encoder = new Encoder().Add("before", 7);
            try
            {
                encoder.Add("ids", iterator ? Fails() : new[] { 3, 5 }, n =>
                {
                    encoder.Add(n);
                    if (n == 5) throw new FormatException();
                });
                throw new Exception("Expected sequence failure");
            }
            catch (FormatException) { }
            Check(encoder.Add("after", 8).GetJSON() == "{\"before\":7,\"after\":8}");
        }
    }

    private static void Check(bool success, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!success) throw new Exception("Biser JSON check failed at line " + line);
    }
}
