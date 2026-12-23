using System.Globalization;
using System.Text;
using System.Xml.Linq;
using System.Xml.Serialization;
using DBreeze;
using DBreeze.DataTypes;

internal static class DbXmlMemberTests
{
    private static readonly DateOnly Leap = new(2020, 2, 29);

    internal static void Run(string testRoot)
    {
        Parallel.For(0, 64, i =>
        {
            var day = Leap.AddDays(i);
            var entry = new XmlAppointment { Day = day, Clock = TimeOnly.MaxValue, Days = [day, null] };
            var result = RoundTrip(entry);
            Require(result.Day == day && result.Clock == TimeOnly.MaxValue, "Concurrent date or time.");
            Require(result.Days.SequenceEqual(entry.Days), "Concurrent collection.");
        });
        Published(testRoot);
        CheckPolymorphicAndLegacy();
    }

    internal static void Published(string testRoot)
    {
        CheckConditions();
        CheckLegacy();
        CheckNested();
        CheckOtherShapes();
        CheckStorage(testRoot);
    }

    private static void CheckConditions()
    {
        var entry = new XmlAppointment
        {
            Id = 71, Day = Leap, Clock = new TimeOnly(1), Title = " \t", Other = 42, Skip = Leap,
            Days = [Leap, null, DateOnly.MaxValue], Hidden = TimeOnly.MaxValue
        };
        string xml = new DbXML<XmlAppointment>(entry).SerializedObject;
        var root = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        Require(root.Name == "appointment" && (int)root.Attribute("id") == 71, "Root or attribute.");
        Require(root.Elements().Select(e => e.Name.LocalName).SequenceEqual(
            new[] { "day", "Clock", "Title", "dates" }), "Unwanted member or order change.");
        Require((string)root.Element("day") == "2020-02-29" &&
            (string)root.Element("Clock") == "00:00:00.0000001", "Unexpected ISO text.");
        Require(root.Element("dates").Elements("d").Count() == 3, "Item names.");
        var loaded = Read<XmlAppointment>(xml);
        Require(loaded.Skip == XmlAppointment.Initial && !loaded.SkipSpecified, "Missing element overwrote initializer.");
        Require(loaded.Other == 41 && loaded.Title == entry.Title && loaded.Hidden == default, "Ignored member.");
        Require(loaded.Days.SequenceEqual(entry.Days) && loaded.Clock == entry.Clock, "Nullable item.");
        entry.SkipSpecified = true;
        entry.ShowOther = true;
        entry.Clock = null;
        loaded = RoundTrip(entry);
        Require(loaded.Skip == Leap && loaded.SkipSpecified && loaded.Other == 42 && loaded.Clock == null,
            "Specified, ShouldSerialize or nil.");
        var one = new XmlSingleRead();
        var copy = RoundTrip(one);
        Require(one.Reads == 1 && one.Decisions == 1 && copy.Day == Leap, "Getter or condition was repeated.");
        var source = new XmlOnePass { Days = new XmlDaySequence { Leap, DateOnly.MinValue } };
        var replay = RoundTrip(source);
        Require(source.Days.Passes == 1 && replay.Days.SequenceEqual(new[] { Leap, DateOnly.MinValue }), "Double enumeration.");
    }

    private static void CheckLegacy()
    {
        var legacy = Read<XmlAppointment>(
            "<appointment id=\"7\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<day /><Clock /><dates><d/><d xsi:nil=\"true\"/></dates></appointment>");
        Require(legacy.Id == 7 && legacy.Day == DateOnly.MinValue && legacy.Clock == TimeOnly.MinValue &&
            legacy.Days.Count == 2 && legacy.Days[0] == DateOnly.MinValue && !legacy.Days[1].HasValue, "Legacy empty tags.");
        Require(Read<XmlAppointment>("<appointment/>").Day == XmlAppointment.Initial, "Missing date became an empty date.");
        try { Read<XmlAppointment>("<appointment><day>2021-02-29</day></appointment>"); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid date accepted.");
    }

    private static void CheckNested()
    {
        var leaf = new XmlSlot { Clock = TimeOnly.MaxValue, Day = Leap };
        var root = new XmlPlan { Slot = leaf, Children = [new XmlPlan { Slot = leaf }], Times = [null, new TimeOnly(1)] };
        var xml = new DbXML<XmlPlan>(root).SerializedObject;
        var result = Read<XmlPlan>(xml);
        Require(result.Slot.Day == Leap && result.Children.Single().Slot.Clock == TimeOnly.MaxValue &&
            result.Times.SequenceEqual(root.Times), "Nested slot.");
        Require(XElement.Parse(xml).Name == XName.Get("plan", "urn:dbreeze:calendar"), "Root namespace.");
        Require(RoundTrip(new List<XmlSlot> { leaf }).Single().Day == Leap, "Root list.");
        Require(RoundTrip(new[] { leaf }).Single().Clock == TimeOnly.MaxValue, "Root array.");
        Require(RoundTrip(new XmlValueSlot { Value = new XmlPeriod { Start = Leap } }).Value.Value.Start == Leap,
            "Nullable structure.");
        root.Children.Add(root);
        try { _ = new DbXML<XmlPlan>(root); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Recursive object was accepted.");
    }

    private static void CheckOtherShapes()
    {
        var sample = RoundTrip(new XmlOrdered { Label = "abc", Day = Leap });
        Require(sample.Label == "abc" && sample.Day == Leap, "Explicit order.");
        var prefilled = new XmlFilled { Day = Leap };
        prefilled.Days.Add(DateOnly.MaxValue);
        Require(RoundTrip(prefilled).Days.SequenceEqual(prefilled.Days), "Read-only list.");
        var fill = RoundTrip(new XmlDefaults { Days = [Leap], Code = 75, CodeSpecified = true });
        Require(fill.Days.SequenceEqual(new[] { DateOnly.MaxValue, Leap }) &&
            fill.CodeSpecified && fill.Code == 75, "Constructor default, explicit item type or Specified field.");
    }

    private static void CheckPolymorphicAndLegacy()
    {
        var derived = RoundTrip(new XmlOwner { Item = new XmlSpecial { Count = 5, Title = "ABC" } });
        Require(derived.Item is XmlSpecial { Count: 5, Title: "ABC" }, "Included subclass lost its fields.");
        var legacy = new XmlCalendarSample { Day = Leap, Time = TimeOnly.MaxValue };
        Require(RoundTrip(legacy).Time == legacy.Time, "Explicit string schema.");
    }

    private static void CheckStorage(string root)
    {
        string path = Path.Combine(root, "dto-" + Guid.NewGuid().ToString("N"));
        using (var engine = new DBreezeEngine(path))
        using (var tx = engine.GetTransaction())
        {
            tx.Insert("events", 1, new DbXML<XmlAppointment>(new XmlAppointment { Day = Leap, Clock = TimeOnly.MaxValue }));
            tx.Commit();
        }
        using (var engine = new DBreezeEngine(path))
        using (var tx = engine.GetTransaction())
        {
            var item = tx.Select<int,DbXML<XmlAppointment>>("events", 1).Value.Get;
            Require(item.Day == Leap && item.Clock == TimeOnly.MaxValue, "Reopen.");
        }
    }

    private static T RoundTrip<T>(T value) => Read<T>(new DbXML<T>(value).SerializedObject);
    private static T Read<T>(string xml) =>
        DataTypesConvertor.ConvertBack<DbXML<T>>(Encoding.UTF8.GetBytes(xml)).Get;
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

[XmlRoot("appointment")]
public sealed class XmlAppointment
{
    public static DateOnly Initial => new(1981, 3, 5);
    [XmlAttribute("id")] public int Id;
    [XmlElement("day")] public DateOnly Day = Initial;
    public int Other = 41;
    public bool ShouldSerializeOther() => ShowOther;
    [XmlIgnore] public bool ShowOther;
    [XmlIgnore] public TimeOnly Hidden;
    public TimeOnly? Clock { get; set; }
    public string Title { get; set; }
    [XmlArray("dates"), XmlArrayItem("d")] public List<DateOnly?> Days { get; set; }
    public DateOnly Skip { get; set; } = Initial;
    [XmlIgnore] public bool SkipSpecified { get; set; }
}

public sealed class XmlSingleRead
{
    private DateOnly day = new(2020, 2, 29);
    [XmlIgnore] public int Reads;
    [XmlIgnore] public int Decisions;
    public DateOnly Day
    {
        get => ++Reads == 1 ? day : throw new Exception("Read twice.");
        set => day = value;
    }
    public bool ShouldSerializeDay() => ++Decisions == 1;
    public int Absent { get => throw new Exception("Should be omitted."); set { } }
    public bool ShouldSerializeAbsent() => false;
}

public sealed class XmlDaySequence : IEnumerable<DateOnly>
{
    private readonly List<DateOnly> values = new();
    public void Add(DateOnly item) => values.Add(item);
    [XmlIgnore] public int Passes;
    public IEnumerator<DateOnly> GetEnumerator() =>
        ++Passes == 1 ? values.GetEnumerator() : throw new Exception("Enumerated twice.");
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
public sealed class XmlOnePass { public XmlDaySequence Days { get; set; } }
public sealed class XmlSlot { public DateOnly Day; public TimeOnly Clock; }
public struct XmlPeriod { public DateOnly Start; }
public sealed class XmlValueSlot { public XmlPeriod? Value; }
[XmlRoot("plan", Namespace = "urn:dbreeze:calendar")]
public sealed class XmlPlan
{
    public XmlSlot Slot { get; set; }
    public List<XmlPlan> Children { get; set; }
    public TimeOnly?[] Times { get; set; }
}

public sealed class XmlOrdered
{
    [XmlElement("date", Order = 1)] public DateOnly Day;
    [XmlElement("label", Order = 0)] public string Label;
}

public sealed class XmlFilled
{
    public DateOnly Day;
    public List<DateOnly> Days { get; } = new();
}

public sealed class XmlDefaults
{
    [XmlArrayItem("date", typeof(DateOnly))] public List<DateOnly> Days { get; set; } = [DateOnly.MaxValue];
    public int Code;
    [XmlIgnore] public bool CodeSpecified;
}

[XmlInclude(typeof(XmlSpecial))]
public class XmlBase { public DateOnly Day; public string Title; }
public sealed class XmlSpecial : XmlBase { public int Count; }
public sealed class XmlOwner { public XmlBase Item; }
