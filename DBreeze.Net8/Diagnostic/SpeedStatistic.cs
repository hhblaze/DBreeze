/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DBreeze.Diagnostic
{
    public static class SpeedStatistic
    {
        public class Counter
        {
            private ulong count;
            private readonly Stopwatch timer = new Stopwatch();
            private readonly string name;

            public Counter(string counterName)
            {
                name = counterName;
            }

            public void Start()
            {
                lock (timer)
                {
                    count++;
                    timer.Start();
                }
            }

            public void Stop()
            {
                lock (timer) timer.Stop();
            }

            public long ElapsedMs
            {
                get { lock (timer) return timer.ElapsedMilliseconds; }
            }

            public long ElapsedTicks
            {
                get { lock (timer) return timer.ElapsedTicks; }
            }

            public ulong QuantityRuns
            {
                get { lock (timer) return count; }
            }

            public void Clear()
            {
                lock (timer)
                {
                    timer.Reset();
                    count = 0;
                }
            }

            internal (string Name, ulong Count, long Ticks) Snapshot(bool clear, bool stop)
            {
                lock (timer)
                {
                    if (stop) timer.Stop();
                    var sample = (name, count, timer.ElapsedTicks);
                    if (clear)
                    {
                        timer.Reset();
                        count = 0;
                    }
                    return sample;
                }
            }

            public void PrintOut()
            {
                Write(Snapshot(false, false), ToConsole);
            }
        }

        // Always acquire the registry before a timer. Output can call user code
        // through a redirected Console.Out, so never hold either lock while writing.
        private static readonly Dictionary<string, Counter> Counters = new Dictionary<string, Counter>();

        /// <summary>
        /// Default is Debug.WriteLine, can be changed to Console.WriteLine.
        /// </summary>
        public static bool ToConsole = false;

        /// <summary>Counts every start. Overlapping starts share one running interval.</summary>
        public static void StartCounter(string counterName)
        {
            lock (Counters)
            {
                if (!Counters.TryGetValue(counterName, out var counter))
                {
                    counter = new Counter(counterName);
                    Counters.Add(counterName, counter);
                }
                counter.Start();
            }
        }

        /// <summary>Stops a registered counter.</summary>
        public static void StopCounter(string counterName)
        {
            lock (Counters)
            {
                if (Counters.TryGetValue(counterName, out var counter))
                    counter.Stop();
            }
        }

        /// <summary>Returns the registered counter or null.</summary>
        public static Counter GetCounter(string counterName)
        {
            lock (Counters)
                return Counters.GetValueOrDefault(counterName);
        }

        /// <summary>Stops and removes the registered counters. Existing references keep their totals.</summary>
        public static void ClearAll()
        {
            lock (Counters)
            {
                foreach (var counter in Counters.Values) counter.Stop();
                Counters.Clear();
            }
        }

        /// <summary>Prints all counters without resetting them.</summary>
        public static void PrintOut() => PrintOut(false);

        /// <summary>Prints the named counter without resetting it.</summary>
        public static void PrintOut(string counterName) => PrintOut(counterName, false);

        /// <summary>Optionally resets the named counter in place when taking the sample.</summary>
        public static void PrintOut(string counterName, bool withClearingCounter)
        {
            (string, ulong, long) sample;
            lock (Counters)
            {
                if (!Counters.TryGetValue(counterName, out var counter)) return;
                sample = counter.Snapshot(withClearingCounter, false);
            }
            Write(sample, ToConsole);
        }

        /// <summary>Optionally stops and unregisters all sampled counters before output.</summary>
        public static void PrintOut(bool withResetingStatistic)
        {
            bool console = ToConsole;
            (string, ulong, long)[] samples;
            lock (Counters)
            {
                samples = new (string, ulong, long)[Counters.Count];
                int index = 0;
                foreach (var counter in Counters.Values)
                    samples[index++] = counter.Snapshot(false, withResetingStatistic);
                if (withResetingStatistic) Counters.Clear();
            }
            foreach (var sample in samples) Write(sample, console);
        }

        private static void Write((string Name, ulong Count, long Ticks) sample, bool console)
        {
#if !DEBUG
            if (!console) return;
#endif
            long ms = Stopwatch.GetElapsedTime(0, sample.Ticks).Ticks / TimeSpan.TicksPerMillisecond;
            string output = string.Format("{0}: {1}; Time: {2} ms; {3} ticks ", sample.Name, sample.Count, ms, sample.Ticks);
            if (console) Console.WriteLine(output);
            else Debug.WriteLine(output);
        }
    }
}
