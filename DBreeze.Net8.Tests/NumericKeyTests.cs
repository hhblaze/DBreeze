using DBreeze;
using DBreeze.Utils;

internal static class NumericKeyTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Numeric key assertion failed at line {line}");
    }

    private static void Boundary(double limit, string hex)
    {
        var encoded = Convert.FromHexString(hex);
        double value = limit;
        for (int i = 0; i != 4; ++i)
        {
            // Four inputs round to the same 15 significant digits in existing files.
            Check(encoded.AsSpan().SequenceEqual(value.To_9_bytes_array_BigEndian()));
            Check(encoded.To_Double_BigEndian() == limit);
            Check(((double?)value).To_10_bytes_array_BigEndian().To_Double_BigEndian_NULL() == limit);
            value = value < 0 ? Math.BitIncrement(value) : Math.BitDecrement(value);
        }

        byte[] next = value.To_9_bytes_array_BigEndian();
        Check(!encoded.AsSpan().SequenceEqual(next));
        Check(next.To_Double_BigEndian().To_9_bytes_array_BigEndian().AsSpan().SequenceEqual(next));
        // A noncanonical payload that used to overflow must not become a valid key.
        encoded[8] ^= 1;
        Check(double.IsInfinity(encoded.To_Double_BigEndian()));
    }

    private static void DecimalBytes(decimal value, string hex)
    {
        byte[] expected = Convert.FromHexString(hex);
        Check(expected.AsSpan().SequenceEqual(value.To_15_bytes_array_BigEndian()));
        Check(decimal.GetBits(expected.To_Decimal_BigEndian()).SequenceEqual(decimal.GetBits(value)));
        byte[] nullable = ((decimal?)value).To_16_bytes_array_BigEndian();
        Check(nullable[0] == 1 && nullable.AsSpan(1).SequenceEqual(expected));
        Check(decimal.GetBits(nullable.To_Decimal_BigEndian_NULL().Value).SequenceEqual(decimal.GetBits(value)));
    }

    internal static void Run(string root)
    {
        DecimalScaleBytes();
        DecimalDigitBoundaries();
        // Preserve the local runtime's old keys on .NET 8-10. On .NET 11
        // use the .NET 8 x64 reference. Log10 itself can still vary by OS.
        decimal boundary = 9999999999999960065m;
        double original = Environment.Version.Major < 11
            ? decimal.ToDouble(boundary) : BitConverter.Int64BitsToDouble(0x43E158E460913CEC);
        DecimalBytes(boundary, Math.Log10(original) < 19
            ? "F0204FCE5E3E24DE0EF882CA000013" : "F1033B2E3C9FD07C9B18D9E1000014");
        ExactNumericTests.Run(root);
        NumericRangeTests.Run(root);
        LegacyNumericInsertTests.Run(root);
        Boundary(double.MaxValue, "82780662FE0CB7F7F0");
        Boundary(double.MinValue, "0000F99D01F348080F");
        Check(((double?)null).To_10_bytes_array_BigEndian().To_Double_BigEndian_NULL() == null);
        DecimalBytes(0m, "9D0000000000000000000000000000");
        DecimalBytes(new decimal(0, 0, 0, true, 17), "73FFFFFFFFFFFFFFFFFFFFFFFFFA20");
        DecimalBytes(-1.23m, "21FC06915E6463624471FFFFFFF843");
        DecimalBytes(decimal.MaxValue, "FA199999999999999999999999281D");
        DecimalBytes(999999999999993.9m, "ED033B2E3C9FD07AB0A3AAB8000031");
        DecimalBytes(1e-28m, "82033B2E3C9FD0803CE80000000381");
        Check(((decimal?)null).To_16_bytes_array_BigEndian().SequenceEqual(new byte[16]));
        Check(new byte[16].To_Decimal_BigEndian_NULL() == null);
        Check(new byte[15].To_Decimal_BigEndian_NULL() == null);

        string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
        using (var db = new DBreezeEngine(home))
        using (var tx = db.GetTransaction())
        {
            tx.Insert("limits", double.MinValue, double.MaxValue);
            tx.Insert("limits", double.MaxValue, double.MinValue);
            tx.Commit();
        }
        using (var db = new DBreezeEngine(home))
        using (var tx = db.GetTransaction())
        {
            var keys = tx.SelectForward<double, double>("limits").Select(r => r.Key).ToArray();
            Check(keys.SequenceEqual(new[] { double.MinValue, double.MaxValue }));
            foreach (double key in keys)
            {
                var row = tx.Select<double, double>("limits", key);
                Check(row.Exists && row.Value == -key);
                tx.Insert("limits", key, key);
            }
            tx.Commit();
        }
        using (var db = new DBreezeEngine(home))
        using (var tx = db.GetTransaction())
        {
            Check(tx.Count("limits") == 2);
            foreach (var row in tx.SelectBackward<double, double>("limits"))
                Check(row.Value == row.Key && double.IsFinite(row.Key));
        }
    }

    private static void DecimalDigitBoundaries()
    {
        // Check the coefficient independently of the sign and scale. Exercise
        // both sides of each bit-width and digit-width transition, including
        // the first coefficient that needs the second 32-bit word.
        void Around(ulong boundary)
        {
            for (ulong n = boundary - 1; n <= boundary + 1; n++)
            {
                int expected = n == 0 ? 0 : (int)(Math.Log10((double)(decimal)n) + 1);
                foreach (byte scale in new byte[] { 0, 2, 28 })
                foreach (bool negative in new[] { false, true })
                {
                    decimal value = new decimal((int)n, (int)(n >> 32), 0, negative, scale);
                    byte[] raw = value.To_15_bytes_array_BigEndian();
                    Check((raw[14] & 31) == expected);
                    Check(decimal.GetBits(raw.To_Decimal_BigEndian()).SequenceEqual(decimal.GetBits(value)));
                    Check(((decimal?)value).To_16_bytes_array_BigEndian().AsSpan(1).SequenceEqual(raw));
                }
            }
        }
        for (int bit = 0; bit <= 32; bit++) Around(1UL << bit);
        for (ulong power = 10; power <= uint.MaxValue; power *= 10) Around(power);
        Around(999999999999998UL); // The historical digit count changes before 10^15.
    }

    private static void DecimalScaleBytes()
    {
        // Every representation of one has a normalized coefficient of 10^27.
        // Zero uses a different exponent and must retain its sign and scale.
        decimal power = 1m;
        Span<int> parts = stackalloc int[4];
        for (byte scale = 0; scale <= 28; scale++)
        {
            decimal.GetBits(power, parts);
            foreach (bool zero in new[] { false, true })
            foreach (bool negative in new[] { false, true })
            {
                decimal value = zero ? new decimal(0, 0, 0, negative, scale)
                    : new decimal(parts[0], parts[1], parts[2], negative, scale);
                var expected = new byte[15];
                expected[0] = zero ? (byte)(157 - scale) : (byte)222;
                if (!zero)
                    Convert.FromHexString("033B2E3C9FD0803CE8000000").CopyTo(expected, 1);
                if (negative)
                    for (int i = 0; i <= 12; i++) expected[i] ^= 255;
                expected[13] = (byte)((negative ? 248 : 0) | (scale >> 3));
                expected[14] = (byte)(((scale & 7) << 5) | (zero ? 0 : scale + 1));
                DecimalBytes(value, Convert.ToHexString(expected));
            }
            if (scale < 28) power *= 10m;
        }
    }
}
