using DBreeze;
using DBreeze.DataTypes;
using System.Globalization;
using System.Text;
using System.Xml.Serialization;

internal static class DbXmlTests
{
    private static readonly DateOnly Leap = new(2020, 2, 29);

    internal static void Run(string testRoot)
    {
        using var configuration = new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY };
        using (var engine = new DBreezeEngine(configuration))
        {
            CheckText();
            CheckDates();
            CheckStore(engine, true);
            CheckStore(engine, false);
        }
        string path = Path.Combine(testRoot, "dbxml-" + Guid.NewGuid().ToString("N"));
        using (var engine = new DBreezeEngine(path))
            CheckStore(engine, true);
        using (var engine = new DBreezeEngine(path))
            CheckStore(engine, false);
    }

    private static void CheckText()
    {
        foreach (var (reference, expected) in new[] {
            (" ", " "), ("&#32;", " "), ("&#x20;", " "), ("&#9;", "\t"), ("&#x9;", "\t"),
            ("&#10;", "\n"), ("&#xA;", "\n"), ("&#13;", "\r"), ("&#xD;", "\r"),
            (" \t\r\n", " \t\n"), (" <![CDATA[ ]]>","  "), ("&amp;&lt;", "&<")
        })
            Equal(expected, Read<string>("<string>" + reference + "</string>"));
        Equal(" \t", Read<string>("<string xml:space=\"preserve\"> \t</string>"));
        Equal(null, Read<string>("<string xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\"/>"));
        Equal("", Read<string>("<string />"));
        Equal(null, new DbXML<string>().Get);
        string[] words = ["", " ", " \t\r\n", "\n", "\r", "\r\n", "a\rb\nc", "\u00A0", "<&>Ж🐝", null];
        foreach (var s in words)
            if (s != null) Equal(s, RoundTrip(s));
        Sequence(words, RoundTrip(words));
        Sequence(words, RoundTrip(words.ToList()));
        var dto = RoundTrip(new XmlTextSample { Name = "\t", Lines = words, Id = 42 });
        Equal("\t", dto.Name);
        Equal(42, dto.Id);
        var custom = RoundTrip(new XmlCalendarSample { Day = Leap, Time = TimeOnly.MaxValue });
        Equal(Leap, custom.Day);
        Equal(TimeOnly.MaxValue, custom.Time);
        var original = new XmlSerializer(typeof(string));
        foreach (var s in new[] { " ", "\t", " \t\r\n" })
            Equal(s, (string)original.Deserialize(new StringReader(new DbXML<string>(s).SerializedObject)));
        Sequence(words, dto.Lines);
        var formatted = Read<XmlTextSample>("<Sample id=\"3\">\n  <Name>  </Name>\n  <Lines>\n<string> </string>\n</Lines>\n</Sample>");
        Equal("  ", formatted.Name);
        Sequence(new[]{" "}, formatted.Lines);
    }

    private static void CheckDates()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            foreach (var date in new[] { DateOnly.MinValue, Leap, DateOnly.MaxValue })
            {
                Equal(date, RoundTrip(date));
                Equal<DateOnly?>(date, RoundTrip<DateOnly?>(date));
            }
            foreach (var time in new[] { TimeOnly.MinValue, new TimeOnly(1), TimeOnly.MaxValue })
            {
                Equal(time, RoundTrip(time));
                Equal<TimeOnly?>(time, RoundTrip<TimeOnly?>(time));
            }
            CheckCollection<DateOnly>([DateOnly.MinValue, Leap]);
            Equal<TimeOnly?>(null, Read<TimeOnly?>("<TimeOnly xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\"/>"));
            Equal(null, Read<DateOnly[]>("<ArrayOfDateOnly xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\"/>"));
            try
            {
                _ = new DbXML<DateOnly?>(null);
                throw new Exception("A null root must still fail.");
            }
            catch (ArgumentNullException) { }
            CheckCollection<TimeOnly>([TimeOnly.MinValue, TimeOnly.MaxValue]);
            CheckCollection<DateOnly?>([null, Leap, DateOnly.MinValue]);
            CheckCollection<TimeOnly?>([TimeOnly.MaxValue, null, TimeOnly.MinValue]);
            Equal(DateOnly.MinValue, Read<DateOnly>("<DateOnly />"));
            Equal<TimeOnly?>(TimeOnly.MinValue, Read<TimeOnly?>("<TimeOnly></TimeOnly>"));
            Sequence(new DateOnly?[] { DateOnly.MinValue, null }, Read<List<DateOnly?>>(
                "<ArrayOfDateOnly xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"> <DateOnly/> <DateOnly xsi:nil=\"true\"/> </ArrayOfDateOnly>"));
            CheckInvalid<DateOnly>("<DateOnly>2021-02-29</DateOnly>");
            CheckInvalid<TimeOnly>("<TimeOnly>24:11:12.1234567</TimeOnly>");
            CheckInvalid<TimeOnly[]>("<ArrayOfTimeOnly><DateOnly/></ArrayOfTimeOnly>");
            CheckInvalid<DateOnly>("<DateOnly/><DateOnly/>");
            Equal(Leap, Read<DateOnly>("<DateOnly>2020-02-29</DateOnly>"));
            Equal(TimeOnly.MaxValue, Read<TimeOnly>("<TimeOnly>23:59:59.9999999</TimeOnly>"));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    private static void CheckCollection<T>(T[] data)
    {
        Sequence(data, RoundTrip(data));
        Sequence(data, RoundTrip(data.ToList()));
        Sequence(Array.Empty<T>(), RoundTrip(Array.Empty<T>()));
        Sequence(Array.Empty<T>(), RoundTrip(new List<T>()));
    }

    private static void CheckStore(DBreezeEngine engine, bool write)
    {
        using var tx = engine.GetTransaction();
        if (write)
        {
            tx.Insert("xml", 1, new DbXML<string>(" \t\r\n"));
            tx.Insert("xml", 2, new DbXML<DateOnly>(Leap));
            tx.Insert("xml", 3, new DbXML<TimeOnly>(TimeOnly.MaxValue));
            tx.Insert("xml", 4, new DbXML<DateOnly?[]>([Leap, null]));
            tx.Commit();
        }
        Equal(" \t\r\n", tx.Select<int,DbXML<string>>("xml", 1).Value.Get);
        Equal(Leap, tx.Select<int,DbXML<DateOnly>>("xml", 2).Value.Get);
        Equal(TimeOnly.MaxValue, tx.Select<int,DbXML<TimeOnly>>("xml", 3).Value.Get);
        Sequence(new DateOnly?[] { Leap, null }, tx.Select<int,DbXML<DateOnly?[]>>("xml", 4).Value.Get);
    }

    private static T RoundTrip<T>(T value) => Read<T>(new DbXML<T>(value).SerializedObject);
    private static T Read<T>(string xml) =>
        DataTypesConvertor.ConvertBack<DbXML<T>>(Encoding.UTF8.GetBytes(xml)).Get;
    private static void CheckInvalid<T>(string xml)
    {
        try { Read<T>(xml); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid XML value accepted: " + xml);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected '{expected}', got '{actual}'.");
    }
    private static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual)) throw new Exception("DbXML collection changed.");
    }
}

[XmlRoot("calendar")]
public sealed class XmlCalendarSample
{
    [XmlIgnore] public DateOnly Day { get; set; }
    [XmlIgnore] public TimeOnly Time { get; set; }

    [XmlElement("day")]
    public string DayText
    {
        get => Day.ToString("O", CultureInfo.InvariantCulture);
        set => Day = DateOnly.ParseExact(value, "O", CultureInfo.InvariantCulture);
    }

    [XmlElement("time")]
    public string TimeText
    {
        get => Time.ToString("O", CultureInfo.InvariantCulture);
        set => Time = TimeOnly.ParseExact(value, "O", CultureInfo.InvariantCulture);
    }
}

[XmlRoot("Sample")]
public sealed class XmlTextSample
{
    [XmlAttribute("id")] public int Id { get; set; }
    public string Name { get; set; }
    public string[] Lines { get; set; }
}
