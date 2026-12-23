using S = DBreeze.Diagnostic.SpeedStatistic;

internal static class SpeedStatisticTests
{
    private sealed class ReentrantWriter : StringWriter
    {
        public override void WriteLine(string line)
        {
            S.StartCounter("during-output");
            base.WriteLine(line);
        }
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Counter invariant failed");
    }

    internal static void Run()
    {
        bool console = S.ToConsole;
        var writer = Console.Out;
        S.ClearAll();
        try
        {
            const int workers = 4;
            const int loops = 25000;
            var direct = new S.Counter("direct");
            S.StartCounter("named");
            var named = S.GetCounter("named");
            named.Clear();
            using var barrier = new Barrier(workers);
            var threads = Enumerable.Range(0, workers).Select(worker => new Thread(() =>
            {
                barrier.SignalAndWait();
                for (int i = 0; i < loops; i++)
                {
                    direct.Start();
                    if ((worker & 1) == 0) S.StartCounter("named");
                    else named.Start();
                    if ((i & 63) == 0) { direct.Stop(); named.Stop(); }
                }
            })).ToArray();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            S.StopCounter("named");
            direct.Stop();
            foreach (var c in new[] { direct, named })
            {
                long ticks = c.ElapsedTicks;
                c.Stop();
                Check(c.QuantityRuns == workers * loops && c.ElapsedTicks == ticks && ticks > 0);
                Check(c.ElapsedMs == System.Diagnostics.Stopwatch.GetElapsedTime(0, ticks).Ticks / TimeSpan.TicksPerMillisecond);
            }

            using var sink = new StringWriter();
            Console.SetOut(sink);
            S.ToConsole = false;
            direct.PrintOut();
            S.PrintOut("named");
            S.PrintOut();
            Check(sink.ToString() == "");
            S.ToConsole = true;
            direct.Clear();
            direct.PrintOut();
            S.PrintOut("named", true);
            Check(sink.ToString().StartsWith("direct: 0; Time: 0 ms; 0 ticks " + Environment.NewLine + "named: 100000; Time: "));
            Check(ReferenceEquals(named, S.GetCounter("named")) && named.QuantityRuns == 0 && named.ElapsedTicks == 0);

            using var nested = new ReentrantWriter();
            Console.SetOut(nested);
            named.Start();
            S.PrintOut(true);
            Check(nested.ToString().StartsWith("named: 1; Time: "));
            Check(S.GetCounter("named") == null && named.QuantityRuns == 1);
            Check(S.GetCounter("during-output").QuantityRuns == 1);
            S.PrintOut("during-output", true);
            Check(S.GetCounter("during-output").QuantityRuns == 1);
        }
        finally
        {
            Console.SetOut(writer);
            S.ToConsole = console;
            S.ClearAll();
        }
    }
}
