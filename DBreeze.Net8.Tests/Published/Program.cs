using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Utils;
using System.Runtime.CompilerServices;

// Run the published executable twice with the same private directory, once
// with each runtime. An existing database must be readable before new writes.
internal static class Program
{
    static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Supply an isolated test directory.");
        string folder = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(folder);
        Console.WriteLine($"Dynamic code: {RuntimeFeature.IsDynamicCodeSupported}");
        int failures = 0;
        void Run(string name, Action test)
        {
            try { test(); Console.WriteLine($"PASS {name}"); }
            catch (Exception e) { Console.Error.WriteLine($"FAIL {name} {e}"); failures++; }
        }
        Run("Collections", Collections);
        Run("Graph", DeepCopyGraphTests.Published);
        Run("XML members", () => DbXmlMemberTests.Published(folder));
        Run("XML interchange", () => Interchange(folder));
        return failures;
    }

    private sealed class Item { public int Value; }

    private static void Collections()
    {
        var item = new Item { Value = 42 };
        var first = item.DeepCopyByExpressionTree();
        var numeric = new Dictionary<int, Item> { [9] = item }.DeepCopyByExpressionTree();
        var named = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase) { ["Nine"] = item }.CloneByExpressionTree();
        var set = new HashSet<Item> { item }.DeepCopyByExpressionTree();
        var list = new List<Item> { item, item }.DeepCopyByExpressionTree();
        var matrix = new Item[,] { { item, item } }.CloneByExpressionTree();
        if (list[0] != list[1] || list[0] == item || matrix[0, 0] == item || matrix[0, 0] != matrix[0, 1])
            throw new Exception("Sequence copy lost an alias.");
        list.Clear();
        item.Value = -1;
        if (first.Value != 42 || numeric[9].Value != 42 || named["nine"].Value != 42 ||
            set.Single().Value != 42 || !set.Contains(set.Single()) || set.Contains(item))
            throw new Exception("Collection copy lost its value, identity or equality policy.");
    }

    static void Interchange(string folder)
    {
        var leap = new DateOnly(2024, 2, 29);
        if (new DbXML<DateOnly>(leap).Get != leap) throw new Exception("Scalar date.");
        var clock = new TimeOnly(1);
        var value = new XmlAppointment { Id = 42, Day = leap, Clock = clock, Days = [null, leap], Title = " \r & <" };
        var xml = new DbXML<XmlAppointment>(value);
        var slot = new XmlSlot { Clock = clock, Day = leap };
        var plan = new XmlPlan { Slot = slot, Children = [new XmlPlan { Slot = slot }], Times = [null, clock] };
        var plans = new DbXML<XmlPlan>(plan);
        string home = Path.Combine(folder, "exchange");
        bool existing = Directory.Exists(home);
        using (var engine = new DBreezeEngine(home))
        using (var tx = engine.GetTransaction())
        {
            void Read()
            {
                var old = tx.Select<int, DbXML<XmlAppointment>>("events", 1).Value;
                var loaded = old.Get;
                if (old.SerializedObject != xml.SerializedObject || loaded.Id != 42 || loaded.Day != leap ||
                    loaded.Clock != clock || loaded.Title != value.Title || !loaded.Days.SequenceEqual(value.Days))
                    throw new Exception("Incompatible event XML: " + old.SerializedObject + " vs " + xml.SerializedObject);
                var other = tx.Select<int, DbXML<XmlPlan>>("events", 2).Value;
                if (other.SerializedObject != plans.SerializedObject || other.Get.Children.Single().Slot.Clock != clock)
                    throw new Exception("Incompatible plan XML: " + other.SerializedObject + " vs " + plans.SerializedObject);
            }
            if (existing) Read();
            tx.Insert("events", 1, xml);
            tx.Insert("events", 2, plans);
            tx.Commit();
            Read();
        }
    }
}
