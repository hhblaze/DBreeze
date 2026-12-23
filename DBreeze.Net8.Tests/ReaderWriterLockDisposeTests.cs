using System.Reflection;
using DBreeze.Utils;

internal static class ReaderWriterLockDisposeTests
{
    private enum Mode { Read, Write, Upgradeable }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly FieldInfo InnerLock = typeof(DbReaderWriterLock).GetField("rwls",
        BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("The wrapper's ReaderWriterLockSlim field could not be found.");

    internal static void Run()
    {
        foreach (var mode in Enum.GetValues<Mode>())
        {
            Own(mode, upgraded: false);
            Waiting(mode);
        }
        Own(Mode.Upgradeable, upgraded: true);
        ForeignOwnerWithoutWaiters();
        ConcurrentClose();
    }

    private static void Own(Mode mode, bool upgraded)
    {
        using var subject = new DbReaderWriterLock();
        string context = $"Caller owns {mode}{(upgraded ? " and write" : "")}";
        Enter(subject, mode);
        try
        {
            if (upgraded)
                subject.EnterWriteLock();
            try
            {
                RejectClose(subject, context);
                RejectClose(subject, context + ", retry");
            }
            finally
            {
                if (upgraded)
                    subject.ExitWriteLock();
            }
        }
        finally
        {
            Exit(subject, mode);
        }
        Usable(subject);
        CloseAndCheck(subject, context);
    }

    private static void Waiting(Mode mode)
    {
        using var subject = new DbReaderWriterLock();
        var inner = (ReaderWriterLockSlim)InnerLock.GetValue(subject);
        subject.EnterWriteLock();
        var waiter = Start(() =>
        {
            Enter(subject, mode);
            Exit(subject, mode);
        });
        try
        {
            Require(SpinWait.SpinUntil(() => Queued(inner, mode) == 1, Timeout),
                $"{mode}: waiter did not enter the expected queue.");
            var closer = Start(() =>
            {
                RejectClose(subject, $"Another thread awaits {mode}");
                RejectClose(subject, $"Another thread still awaits {mode}, retry");
            });
            Await(closer, $"{mode}: closing blocked behind the owner or the waiter.");
            Require(!waiter.IsCompleted && Queued(inner, mode) == 1,
                $"{mode}: unsuccessful disposal changed the waiting queue.");
        }
        finally
        {
            subject.ExitWriteLock();
            Await(waiter, $"{mode}: waiter did not complete after the writer left.");
        }
        Usable(subject);
        CloseAndCheck(subject, $"Queue drained for {mode}");
    }

    private static void ForeignOwnerWithoutWaiters()
    {
        using var subject = new DbReaderWriterLock();
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = Start(() =>
        {
            subject.EnterReadLock();
            try
            {
                acquired.Set();
                Require(release.Wait(Timeout), "Foreign owner did not receive the exit signal.");
            }
            finally
            {
                subject.ExitReadLock();
            }
        });
        try
        {
            Require(acquired.Wait(Timeout), "Foreign owner did not acquire the read lock.");
            CloseAndCheck(subject, "Foreign owner, no queued entries");
        }
        finally
        {
            release.Set();
            Await(owner, "Foreign owner could not exit after successful disposal.");
        }
    }

    private static void ConcurrentClose()
    {
        using var subject = new DbReaderWriterLock();
        using var ready = new CountdownEvent(4);
        using var start = new ManualResetEventSlim();
        Task[] closers = Enumerable.Range(0, 4).Select(_ => Start(() =>
        {
            ready.Signal();
            Require(start.Wait(Timeout), "Concurrent closer did not receive the start signal.");
            subject.Dispose();
            subject.Dispose();
        })).ToArray();
        try
        {
            Require(ready.Wait(Timeout), "Concurrent closers did not reach the start barrier.");
        }
        finally
        {
            start.Set();
            Await(Task.WhenAll(closers), "Concurrent closing did not complete.");
        }
        CloseAndCheck(subject, "Concurrent successful disposal");
    }

    private static Task Start(Action action) =>
        Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Await(Task task, string context)
    {
        try { task.WaitAsync(Timeout).GetAwaiter().GetResult(); }
        catch (TimeoutException ex) { throw new InvalidOperationException(context, ex); }
    }

    private static int Queued(ReaderWriterLockSlim rwls, Mode mode) => mode switch
    {
        Mode.Read => rwls.WaitingReadCount,
        Mode.Write => rwls.WaitingWriteCount,
        _ => rwls.WaitingUpgradeCount
    };

    private static void Usable(DbReaderWriterLock subject)
    {
        foreach (var mode in Enum.GetValues<Mode>())
        {
            Enter(subject, mode);
            Exit(subject, mode);
        }
    }

    private static void CloseAndCheck(DbReaderWriterLock subject, string context)
    {
        subject.Dispose();
        subject.Dispose();
        foreach (var mode in Enum.GetValues<Mode>())
        {
            Expect<ObjectDisposedException>(() =>
            {
                Enter(subject, mode);
                Exit(subject, mode);
            }, $"{context}: {mode} after closing");
        }
    }

    private static void RejectClose(DbReaderWriterLock subject, string context) =>
        Expect<SynchronizationLockException>(subject.Dispose, context);

    private static void Expect<T>(Action operation, string context) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"{context}: expected {typeof(T).Name}.");
    }

    private static void Enter(DbReaderWriterLock subject, Mode mode)
    {
        switch (mode)
        {
            case Mode.Read: subject.EnterReadLock(); break;
            case Mode.Write: subject.EnterWriteLock(); break;
            case Mode.Upgradeable: subject.EnterUpgradeableReadLock(); break;
        }
    }

    private static void Exit(DbReaderWriterLock subject, Mode mode)
    {
        switch (mode)
        {
            case Mode.Read: subject.ExitReadLock(); break;
            case Mode.Write: subject.ExitWriteLock(); break;
            case Mode.Upgradeable: subject.ExitUpgradeableReadLock(); break;
        }
    }

    private static void Require(bool expected, string message)
    {
        if (!expected)
            throw new InvalidOperationException(message);
    }
}
