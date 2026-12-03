using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DBreeze;
using DBreeze.Utils;

internal static class ResourceContracts
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static void RunAll(string root, Func<DBreezeConfiguration> createConfiguration)
    {
        Run("prefix-after-write", path => PrefixAfterWrite(path, createConfiguration));
        Run("throwing-remove-input", path => ThrowingRemoveInput(path, createConfiguration));
        Run("same-thread-dispose", path => DisposeWithPausedPrefix(path, createConfiguration, false));
        Run("cross-thread-dispose", path => DisposeWithPausedPrefix(path, createConfiguration, true));
        Run("byte-array-ownership", path => ByteArrayOwnership(path, createConfiguration));
        Run("serializer-buffer-ownership", path => SerializerBufferOwnership(path, createConfiguration));

        FieldInfo hook = typeof(DBreezeEngine).Assembly
            .GetType("DBreeze.Storage.DurabilityTestHooks", true)
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook == null)
        {
            Console.WriteLine("SKIP Resources fault and lock interleaving checks without DBreezeDurabilityTestHooks");
            return;
        }

        Run("prefix-update-cache-race", path => PrefixCacheAdmission(path, createConfiguration, hook, false));
        Run("prefix-delete-cache-race", path => PrefixCacheAdmission(path, createConfiguration, hook, true));
        Run("remove-write-rollback", path => RemoveWriteRollback(path, createConfiguration, hook));

        void Run(string name, Action<string> test)
        {
            test(Path.Combine(root, name));
            Console.WriteLine("PASS Resources " + name);
        }
    }

    private static DBreezeEngine Open(
        string path, Func<DBreezeConfiguration> createConfiguration, bool memory = false)
    {
        DBreezeConfiguration configuration = createConfiguration();
        configuration.DBreezeDataFolderName = path;
        configuration.Storage = memory ? DBreezeConfiguration.eStorage.MEMORY : DBreezeConfiguration.eStorage.DISK;
        return new DBreezeEngine(configuration);
    }

    private static DBreezeResources.Settings DiskOnly()
    {
        return new DBreezeResources.Settings { HoldInMemory = false };
    }

    private static void PrefixAfterWrite(string path, Func<DBreezeConfiguration> createConfiguration)
    {
        using (var engine = Open(path, createConfiguration))
        {
            var resources = engine.Resources;
            resources.Insert("prefix-a", "first", DiskOnly());
            resources.Insert("prefix-b", "before", DiskOnly());
            using (var rows = resources.SelectStartsWith<string>("prefix-").GetEnumerator())
            {
                Check(rows.MoveNext() && rows.Current.Key == "prefix-a", "Unexpected first prefix result.");
                resources.Remove("prefix-b");
                while (rows.MoveNext()) { }
                Check(resources.Select<string>("prefix-b") == null, "Old traversal recached a deleted key.");
            }
        }
        using (var engine = Open(path, createConfiguration))
            Check(engine.Resources.Select<string>("prefix-b") == null, "Deleted key reappeared on reopen.");
    }

    private static void PrefixCacheAdmission(
        string path, Func<DBreezeConfiguration> createConfiguration, FieldInfo hook, bool delete)
    {
        using (var engine = Open(path, createConfiguration))
        using (var reached = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var resources = engine.Resources;
            var diskOnly = DiskOnly();
            resources.Insert("race-key", "old", diskOnly);
            var storageLock = (ReaderWriterLockSlim)typeof(DBreezeResources)
                .GetField("_storageLock", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(resources);
            var previous = hook.GetValue(null);
            hook.SetValue(null, (Action<string>)(checkpoint =>
            {
                if (checkpoint == "resources.prefix.before-cache-add")
                {
                    reached.Set();
                    Check(release.Wait(Timeout), "Timed out waiting to resume prefix read.");
                }
            }));

            Task<KeyValuePair<string, string>> reader = Task.Run(() =>
                resources.SelectStartsWith<string>("race-", new DBreezeResources.Settings
                {
                    SortingAscending = !delete
                }).Single());
            Task writer = null;
            try
            {
                Check(reached.Wait(Timeout), "Prefix read did not reach cache admission.");
                writer = Task.Run(() =>
                {
                    if (delete)
                        resources.Remove("race-key");
                    else
                        resources.Insert("race-key", "new", diskOnly);
                });
                Check(SpinWait.SpinUntil(() => storageLock.WaitingWriteCount > 0 || writer.IsCompleted, Timeout),
                    "The resource writer did not reach the storage lock.");
                Check(!writer.IsCompleted, "Writer passed the prefix version check before cache admission.");
            }
            finally
            {
                release.Set();
                try
                {
                    Check(reader.Wait(Timeout), "Prefix reader did not complete.");
                    if (writer != null)
                        Check(writer.Wait(Timeout), "Resource writer did not complete.");
                }
                finally
                {
                    hook.SetValue(null, previous);
                }
            }

            Check(reader.Result.Value == "old", "Prefix read returned an unexpected value.");
            Check(resources.Select<string>("race-key") == (delete ? null : "new"),
                "Resource cache disagrees with the completed mutation.");
            if (!delete)
                resources.Insert("race-key", "old");
        }
        using (var engine = Open(path, createConfiguration))
            Check(engine.Resources.Select<string>("race-key") == (delete ? null : "old"),
                "Resource disk state disagrees with the final successful mutation.");
    }

    private static void ThrowingRemoveInput(string path, Func<DBreezeConfiguration> createConfiguration)
    {
        var injected = new InvalidOperationException("The caller's key iterator failed.");
        using (var engine = Open(path, createConfiguration))
        {
            engine.Resources.Insert("keep", "value");
            ExpectCause(injected, () => engine.Resources.Remove(new ThrowingNames(injected)));
            Check(engine.Resources.Select<string>("keep") == "value", "Failed enumeration changed cache contents.");
            engine.Resources.Insert("unrelated", "success");
        }
        using (var engine = Open(path, createConfiguration))
        {
            Check(engine.Resources.Select<string>("keep") == "value", "An unrelated commit persisted a failed removal.");
            Check(engine.Resources.Select<string>("unrelated") == "success", "Unrelated resource did not commit.");
            engine.Resources.Remove(new List<string> { null, "keep", "keep", String.Empty });
            Check(engine.Resources.Select<string>("keep") == null, "Successful batch failed to remove cached key.");
        }
        using (var engine = Open(path, createConfiguration))
            Check(engine.Resources.Select<string>("keep") == null, "Successful batch did not persist.");
    }

    private static void RemoveWriteRollback(
        string path, Func<DBreezeConfiguration> createConfiguration, FieldInfo hook)
    {
        var injected = new IOException("Injected resource delete write failure.");
        using (var engine = Open(path, createConfiguration))
        {
            engine.Resources.Insert("keep-a", "first");
            engine.Resources.Insert("keep-b", "second", DiskOnly());
            bool hit = false;
            var previous = hook.GetValue(null);
            hook.SetValue(null, (Action<string>)(checkpoint =>
            {
                if (!hit && checkpoint == "storage.data.written")
                {
                    hit = true;
                    throw injected;
                }
            }));
            try
            {
                ExpectCause(injected, () => engine.Resources.Remove(new List<string> { "keep-a", "keep-b" }));
                Check(hit, "Storage write checkpoint was not reached.");
            }
            finally
            {
                hook.SetValue(null, previous);
            }
            Check(engine.Resources.Select<string>("keep-a") == "first", "Failed removal changed the cached resource.");
            Check(engine.Resources.Select<string>("keep-b") == "second", "Failed removal changed the committed resource.");
            engine.Resources.Insert("unrelated", "success");
        }
        using (var engine = Open(path, createConfiguration))
        {
            Check(engine.Resources.Select<string>("keep-a") == "first", "Rollback lost the first resource.");
            Check(engine.Resources.Select<string>("keep-b") == "second", "Rollback lost the second resource.");
            Check(engine.Resources.Select<string>("unrelated") == "success", "Write after rollback did not commit.");
        }
    }

    private static void DisposeWithPausedPrefix(
        string path, Func<DBreezeConfiguration> createConfiguration, bool crossThread)
    {
        Task scenario = Task.Run(() =>
        {
            using (var engine = Open(path, createConfiguration))
            {
                var resources = engine.Resources;
                resources.Insert("prefix-a", new byte[] { 1 });
                resources.Insert("prefix-b", new byte[] { 2 });
                using (var rows = resources.SelectStartsWith<byte[]>("prefix-").GetEnumerator())
                {
                    Check(rows.MoveNext(), "Prefix enumeration did not start.");
                    byte[] first = rows.Current.Value;
                    if (crossThread)
                        Check(Task.Run(engine.Dispose).Wait(Timeout), "Dispose waited for a paused iterator.");
                    else
                        engine.Dispose();

                    try
                    {
                        rows.MoveNext();
                        throw new InvalidOperationException("The closed iterator accepted another read.");
                    }
                    catch (ObjectDisposedException) { }

                    Check(first[0] == 1, "Disposal changed the returned value.");
                    using (var reopened = Open(path, createConfiguration))
                        Check(reopened.Resources.Select<byte[]>("prefix-b")[0] == 2, "Engine storage did not close.");
                }
            }
        });
        Check(scenario.Wait(Timeout + Timeout), "Dispose did not return while the prefix iterator was paused.");
    }

    private static void ByteArrayOwnership(string path, Func<DBreezeConfiguration> createConfiguration)
    {
        using (var engine = Open(path, createConfiguration))
        {
            var resources = engine.Resources;
            var single = new byte[] { 1 };
            var genericBatch = new byte[] { 2 };
            var binaryBatch = new byte[] { 3 };
            resources.Insert("bytes-a", single);
            resources.Insert<byte[]>(new Dictionary<string, byte[]> { { "bytes-b", genericBatch } });
            resources.Insert(new Dictionary<string, byte[]> { { "bytes-c", binaryBatch } });
            single[0] = genericBatch[0] = binaryBatch[0] = 9;
            Check(resources.Select<byte[]>("bytes-a")[0] == 1, "Single insert borrowed its input.");
            Check(resources.Select<byte[]>("bytes-b")[0] == 2, "Generic batch borrowed its input.");
            Check(resources.Select<byte[]>("bytes-c")[0] == 3, "Byte batch borrowed its input.");

            resources.Select<byte[]>("bytes-a")[0] = 9;
            resources.Select<byte[]>(new List<string> { "bytes-b" })["bytes-b"][0] = 9;
            var descending = new DBreezeResources.Settings { SortingAscending = false };
            var all = resources.SelectStartsWith<byte[]>("bytes-", descending).ToArray();
            Check(all.Select(pair => pair.Key).SequenceEqual(new[] { "bytes-c", "bytes-b", "bytes-a" }),
                "Descending prefix order changed.");
            all[0].Value[0] = 9;
            Check(resources.Select<byte[]>("bytes-a")[0] == 1, "Point result aliases the cache.");
            Check(resources.Select<byte[]>("bytes-b")[0] == 2, "Batch result aliases the cache.");
            Check(resources.Select<byte[]>("bytes-c")[0] == 3, "Prefix result aliases the cache.");

            resources.Insert("bytes-a", new byte[] { 9 });
            resources.Insert<byte[]>("state-null", null);
            resources.Insert("state-empty", new byte[0]);
            Check(resources.Select<byte[]>("state-missing") == null, "Missing key did not yield null.");
            var states = resources.SelectStartsWith<byte[]>("state-").ToDictionary(pair => pair.Key, pair => pair.Value);
            Check(states.Count == 2 && states["state-null"] == null && states["state-empty"].Length == 0,
                "Null, empty, and missing resources lost their distinction.");
        }

        using (var engine = Open(path, createConfiguration))
        {
            Check(engine.Resources.Select<byte[]>("bytes-a")[0] == 9, "Verification skipped a real update.");
            Check(engine.Resources.Select<byte[]>("bytes-b")[0] == 2, "Batch changed on reopen.");
            Check(engine.Resources.Select<byte[]>("bytes-c")[0] == 3, "Prefix changed on reopen.");
            var states = engine.Resources.SelectStartsWith<byte[]>("state-").ToDictionary(pair => pair.Key, pair => pair.Value);
            Check(states.Count == 2 && states["state-null"] == null && states["state-empty"].Length == 0,
                "Persisted null and empty were not preserved.");
        }

        using (var engine = Open(path, createConfiguration, true))
        {
            var input = new byte[] { 4 };
            var settings = new DBreezeResources.Settings { HoldOnDisk = false };
            engine.Resources.Insert("memory", input, settings);
            input[0] = 5;
            engine.Resources.Select<byte[]>("memory")[0] = 6;
            Check(engine.Resources.Select<byte[]>("memory")[0] == 4, "Memory-only resource borrowed a caller buffer.");
        }
    }

    private static void SerializerBufferOwnership(string path, Func<DBreezeConfiguration> createConfiguration)
    {
        var write = CustomSerializator.ByteArraySerializator;
        var read = CustomSerializator.ByteArrayDeSerializator;
        try
        {
            CustomSerializator.ByteArraySerializator = value => ((ResourcePayload)value).Bytes;
            CustomSerializator.ByteArrayDeSerializator = (bytes, type) => new ResourcePayload(bytes);
            using (var engine = Open(path, createConfiguration))
            {
                var payload = new ResourcePayload(new byte[] { 7 });
                engine.Resources.Insert("serialized", payload);
                payload.Bytes[0] = 8;
                var loaded = engine.Resources.Select<ResourcePayload>("serialized");
                Check(loaded.Bytes[0] == 7, "Resources borrowed the serializer buffer.");
                loaded.Bytes[0] = 9;
                Check(engine.Resources.Select<ResourcePayload>("serialized").Bytes[0] == 7,
                    "The deserializer received the cached buffer.");
            }
        }
        finally
        {
            CustomSerializator.ByteArraySerializator = write;
            CustomSerializator.ByteArrayDeSerializator = read;
        }
    }

    private static void ExpectCause(Exception expected, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            for (Exception cause = error; cause != null; cause = cause.InnerException)
                if (ReferenceEquals(cause, expected))
                    return;
            throw;
        }
        throw new InvalidOperationException("Expected exception from resource removal.", expected);
    }

    private static void Check(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException(message);
    }

    private sealed class ThrowingNames : Collection<string>, IList<string>
    {
        private readonly Exception failure;

        internal ThrowingNames(Exception failure)
        {
            this.failure = failure;
            Add("keep");
        }

        IEnumerator<string> IEnumerable<string>.GetEnumerator()
        {
            yield return "keep";
            throw failure;
        }
    }

    private sealed class ResourcePayload
    {
        internal readonly byte[] Bytes;

        internal ResourcePayload(byte[] bytes)
        {
            Bytes = bytes;
        }
    }
}
