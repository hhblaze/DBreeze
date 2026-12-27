using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace DBreeze.Storage
{
    internal static class CommittedReadDiagnostics
    {
        private const int Stripes = 64;
        private const int Width = 16;
        private static readonly long[] Counters = new long[Stripes * Width];
        private static long _mappedVirtualBytes;
        private static int _enabled;

        private static int Offset(int counter) =>
            (Environment.CurrentManagedThreadId & (Stripes - 1)) * Width + counter;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsEnabled() => Volatile.Read(ref _enabled) != 0;

        internal static void SetEnabled(bool enabled) =>
            Volatile.Write(ref _enabled, enabled ? 1 : 0);

        internal static void TransactionFastHit() { if (IsEnabled()) Counters[Offset(0)]++; }
        internal static void TransactionFastMiss() { if (IsEnabled()) Counters[Offset(1)]++; }
        internal static void ReservationBypass() { if (IsEnabled()) Counters[Offset(2)]++; }
        internal static void SharedRead() { if (IsEnabled()) Counters[Offset(3)]++; }
        internal static void ContendedRead() { if (IsEnabled()) Counters[Offset(4)]++; }
        internal static void WindowHit() { if (IsEnabled()) Counters[Offset(5)]++; }

        internal static void RandomAccessRead(int bytes)
        {
            if (!IsEnabled()) return;
            int offset = Offset(6);
            Counters[offset]++;
            Counters[offset + 1] += bytes;
        }

        internal static void MappedRead(int bytes)
        {
            if (!IsEnabled()) return;
            int offset = Offset(8);
            Counters[offset]++;
            Counters[offset + 1] += bytes;
        }

        internal static void MappedFallback() { if (IsEnabled()) Counters[Offset(10)]++; }
        internal static void MappedCreateFailure() { if (IsEnabled()) Counters[Offset(11)]++; }
        internal static void ChangeMappedVirtualBytes(long bytes) =>
            Interlocked.Add(ref _mappedVirtualBytes, bytes);

        internal static long[] GetDiagnostics()
        {
            var result = new long[13];
            for (int stripe = 0; stripe < Stripes; stripe++)
            {
                int offset = stripe * Width;
                for (int counter = 0; counter < 12; counter++)
                    result[counter] += Volatile.Read(ref Counters[offset + counter]);
            }
            result[12] = Interlocked.Read(ref _mappedVirtualBytes);
            return result;
        }
    }

    internal static class CommittedMappedReadBudgetRegistry
    {
        internal const long ConfigurationLimitBytes = 256L * 1024 * 1024 * 1024;

        private static readonly ConditionalWeakTable<DBreezeConfiguration, Budget> Budgets =
            new ConditionalWeakTable<DBreezeConfiguration, Budget>();

        internal static Budget Get(DBreezeConfiguration configuration) =>
            Budgets.GetValue(configuration, static _ => new Budget());

        // A shared cap across configurations is opt-in. Absent or invalid
        // settings leave only the independent per-configuration budget.
        private static readonly ViewBudget Shared = ConfiguredBudget();

        private static ViewBudget ConfiguredBudget()
        {
            object setting = AppContext.GetData("DBreeze.MappedReadBudgetBytes");
            if (setting is long number && number >= 0)
                return new ViewBudget(number);
            if (setting is int small && small >= 0)
                return new ViewBudget(small);
            if (setting is string text && long.TryParse(text,
                System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                out long bytes) && bytes >= 0)
                return new ViewBudget(bytes);
            return null;
        }

        // Charge whole pages at view creation. Clamp before rounding.
        internal sealed class ViewBudget
        {
            private readonly long _limit;
            private long _used;
            private static readonly int PageSize = Environment.SystemPageSize;

            internal ViewBudget(long bytes)
            {
                _limit = bytes - bytes % PageSize;
            }

            private static long Rounded(long size) => ((size + PageSize - 1) / PageSize) * PageSize;

            internal bool HasSpace => Volatile.Read(ref _used) < _limit;

            internal long Reserve(long length)
            {
                if (length <= 0)
                    return 0;

                long used = Volatile.Read(ref _used);
                while (used < _limit)
                {
                    long grant = Math.Min(length, _limit - used);
                    long observed = Interlocked.CompareExchange(ref _used, used + Rounded(grant), used);
                    if (observed == used)
                        return grant;
                    used = observed;
                }
                return 0;
            }

            internal void Release(long length) => Interlocked.Add(ref _used, -Rounded(length));
        }

        internal sealed class Budget
        {
            private readonly object _sync = new object();
            private long _reservedBytes;

            internal bool HasSpace => Volatile.Read(ref _reservedBytes) < ConfigurationLimitBytes &&
                (Shared == null || Shared.HasSpace);

            // Reserve the largest prefix that fits both limits. The shared
            // counter is charged only for bytes the configuration can accept.
            internal long Reserve(long length)
            {
                if (length <= 0) return 0;
                lock (_sync)
                {
                    long grant = Math.Min(length, ConfigurationLimitBytes - _reservedBytes);
                    if (Shared != null) grant = Shared.Reserve(grant);
                    if (grant == 0) return 0;
                    _reservedBytes += grant;
                    return grant;
                }
            }

            internal void Release(long bytes)
            {
                if (bytes == 0)
                    return;
                lock (_sync)
                {
                    _reservedBytes -= bytes;
                    Shared?.Release(bytes);
                }
            }
        }
    }
}
