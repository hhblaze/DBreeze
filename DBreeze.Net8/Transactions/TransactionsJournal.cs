/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using System.IO;

using DBreeze;
using DBreeze.Storage;
using DBreeze.LianaTrie;
using DBreeze.Utils;

using DBreeze.Exceptions;

namespace DBreeze.Transactions
{
    public class TransactionsJournal : IDisposable
    {
        internal DBreezeEngine Engine=null;
        internal const string JournalFileName = "_DBreezeTranJrnl";

        TrieSettings LTrieSettings = null;
        IStorage Storage = null;
        LTrie LTrie = null;

        ulong _transactionNumber = 0;

        // Once finishing starts the participant set is immutable. No lock is
        // held while user callbacks run, even for an unrelated transaction.
        private sealed class Group
        {
            internal readonly Dictionary<string, ITransactable> Tables = new(StringComparer.Ordinal);
            internal bool Finishing;
            internal byte[] MarkerKey;
            internal int Finalized;
        }

        private readonly Dictionary<ulong, Group> _transactionsTables = new();
        private readonly object _sync_journalIo = new();
        private readonly TransactionsJournal _sharedOwner;
        private readonly DBreeze.Storage.RemoteInstance.IRemoteInstanceCommunicator _transport;
        private bool _disposed;
        private const long MaxlengthOfTransactionFile = 1024 * 1024 * 10;

        public TransactionsJournal(DBreezeEngine DBreezeEngine)
            : this(DBreezeEngine, forEngine: false) { }

        internal TransactionsJournal(DBreezeEngine engine, bool forEngine,
            ReadOnlyMemory<byte> journalIds = default, string incompleteQueueMarker = null)
        {
            Engine = engine;
            // Storage is mutable. A memory or remote engine cannot supply the
            // schema for a disk journal found under its configured folder.
            if (!forEngine && engine.Configuration?.Storage == DBreezeConfiguration.eStorage.DISK)
            {
                if (engine.Disposed)
                    throw new ObjectDisposedException(nameof(DBreezeEngine));
                if (engine._transactionsJournal?.Storage is not StorageLayer { IsLocalDisk: true })
                    throw new InvalidOperationException("A disk journal requires a disk engine.");
            }
            if (engine.Configuration?.Storage == DBreezeConfiguration.eStorage.RemoteInstance)
            {
                _transport = forEngine ? engine.RemoteTransport : engine.Configuration.RICommunicator;
                if (!forEngine)
                {
                    // Only the engine bootstraps recovery. Opening a second
                    // remote trie would recreate the file behind its live ID.
                    if (engine.Disposed)
                        throw new ObjectDisposedException(nameof(DBreezeEngine));
                    var owner = engine._transactionsJournal;
                    if (owner == null || _transport == null || !ReferenceEquals(owner._transport, _transport))
                        throw new InvalidOperationException("A remote journal requires the engine's active transport.");
                    if (!engine.DBisOperable)
                        throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                            engine.DBisOperableReason, null);
                    _sharedOwner = owner;
                    return;
                }
            }

            Init(journalIds, incompleteQueueMarker);
        }

        private void Init(ReadOnlyMemory<byte> journalIds, string incompleteQueueMarker)
        {
            try
            {
                LTrieSettings = Engine.HasRegisteredPlacement
                    ? new FSR.RetainedSystemSettings { ExpectedIds = journalIds } : new TrieSettings();
                LTrieSettings.InternalTable = true;

                Storage = new StorageLayer(Path.Combine(Engine.MainFolder, JournalFileName), LTrieSettings, Engine, mode: Engine.ExistingTableMode);
                 //Storage = new TrieDiskStorage(Path.Combine(Engine.MainFolder, JournalFileName), LTrieSettings, Engine.Configuration);
                 LTrie = new LTrie(Storage);

                 LTrie.TableName = "DBreeze.TranJournal";

                 this.RestoreNotFinishedTransactions(incompleteQueueMarker);
            }
            catch (Exception)
            {
                DisposeStorageAfterFailedInitialization();
                throw;
            }
        }

        private void DisposeStorageAfterFailedInitialization()
        {
            try
            {
                if (LTrie != null)
                    LTrie.Dispose();
                else if (Storage != null)
                    Storage.Table_Dispose();
            }
            catch
            {
                // Preserve the startup/recovery exception.
            }

            LTrie = null;
            Storage = null;
        }



        private void RecreateJournalStorage()
        {
            LTrie.RemoveAll(true);
        }

        public void Dispose()
        {
            lock (_transactionsTables)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _transactionsTables.Clear();
            }

            if (_sharedOwner != null)
                return;

            lock (_sync_journalIo)
            {
                var journal = LTrie;
                LTrie = null;
                journal?.Dispose();
            }
        }

        private void RestoreNotFinishedTransactions(string incompleteQueueMarker)
        {
            try
            {
                // A committed queue discards its rollback marker. Otherwise a
                // torn marker must stop recovery before any decision is consumed.
                void RequireCompleteQueueMarker()
                {
                    if (incompleteQueueMarker != null)
                        throw new InvalidDataException($"Incomplete DBreeze rollback marker: '{incompleteQueueMarker}'.");
                }

                var decisionCount = LTrie.Count(false);
                if (decisionCount == 0)
                {
                    RequireCompleteQueueMarker();
                    // A registered open requires all three files. An empty journal
                    // below the usual recycling threshold can be reused exactly
                    // as it is between commits in a single engine session.
                    if (!Engine.HasRegisteredPlacement || Storage.Length > MaxlengthOfTransactionFile)
                        RecreateJournalStorage();
                    return;
                }

                // Recreating this journal removes all its decisions. Decode and
                // resolve all of them before finalizing even the first participant.
                var schema = Engine.DBreezeSchema;
                var participants = new List<Scheme.CommittedRecoveryTable>();
                bool hasTextQueue = false;
                // The rollback marker is per table. When several decisions share
                // a name, preserve first occurrence order and finalize it once.
                var seen = decisionCount > 1 ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
                foreach (var row in LTrie.IterateForward(true, false))
                {
                    var names = TransactionJournalPayloadCodec.DeserializeDecision(
                        Encoding.UTF8.GetString(row.GetFullValue(true)), out string stores, out bool textQueue, out string[] files);
                    hasTextQueue |= textQueue;
                    for (int i = 0; i < names.Count; i++)
                    {
                        string name = names[i];
                        if (seen != null && seen.TryGetValue(name, out int index))
                        {
                            // A legacy occurrence cannot weaken a later requirement.
                            if (stores != null || files != null)
                                participants[index] = new Scheme.CommittedRecoveryTable(schema, name, stores?[i], files?[i]);
                            continue;
                        }
                        seen?.Add(name, participants.Count);
                        participants.Add(new Scheme.CommittedRecoveryTable(schema, name, stores?[i], files?[i]));
                    }
                }

                // Check local roots across all decisions before clearing any marker.
                // Older Restore calls could also journal an already transferred donor.
                if (hasTextQueue)
                    participants.Add(new Scheme.CommittedRecoveryTable(schema));
                else
                    RequireCompleteQueueMarker();
                participants.RemoveAll(static table => table.HasNoDiskFiles());
                bool? supportsRemoteCheck = null;
                foreach (var participant in participants)
                    participant.CheckRemoteFile(schema, ref supportsRemoteCheck);

                foreach (var participant in participants)
                {
                    participant.FinalizeCommit(schema);
                    DurabilityTestHooks.Hit("journal.recovery-participant-finalized");
                }

                RecreateJournalStorage();
                DurabilityTestHooks.Hit("journal.removed");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            //catch (System.Threading.ThreadAbortException ex)
            //{
            //    //We don'T make DBisOperable = false;                         
            //    throw ex;
            //}
            catch (Exception ex)
            {
                //BRINGS TO DB NOT OPERATABLE
                this.Engine.DBisOperable = false;
                this.Engine.DBisOperableReason = "TransactionsCoordinator.RestoreNotFinishedTransaction";
                //NOT CASCADE ADD EXCEPTION
                throw DBreezeException.Throw(
                    DBreezeException.eDBreezeExceptions.CLEAN_ROLLBACK_FILES_FOR_FINISHED_TRANSACTIONS_FAILED, ex);
            }
            
        }


        /// <summary>
        /// Register a participant before the group starts finalizing.
        /// </summary>
        public void AddTableForTransaction(ulong tranNumber, ITransactable table)
        {
            string name = table.TableName;
            ArgumentNullException.ThrowIfNull(name, "key");
            lock (_transactionsTables)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_transactionsTables.TryGetValue(tranNumber, out var group))
                {
                    group = new Group();
                    _transactionsTables.Add(tranNumber, group);
                }
                else if (group.Finishing || group.MarkerKey != null)
                    throw new InvalidOperationException("Cannot add a participant after finalization has started.");

                group.Tables.TryAdd(name, table);
            }
        }

        /// <summary>
        /// Persist the decision and finalize participants in registration order.
        /// A retry resumes at the first participant that did not return successfully.
        /// In an additional remote journal only registered table names are recoverable.
        /// Other callbacks participate in this instance only and are not replayed on startup.
        /// </summary>
        public void FinishTransaction(ulong tranNumber) => FinishGroup(tranNumber, null);

        internal void FinishGroup(ulong tranNumber, LTrie textQueue)
        {
            Group group;
            lock (_transactionsTables)
            {
                if (!_transactionsTables.TryGetValue(tranNumber, out group))
                    return;
                if (group.Finishing)
                    throw new InvalidOperationException("This transaction is already being finalized.");
                group.Finishing = true;
            }

            bool finished = false;
            try
            {
                textQueue?.ValidateCommitFinish();
                group.MarkerKey ??= PersistDecision(tranNumber, group, textQueue != null);

                int index = 0;
                foreach (var table in group.Tables.Values)
                {
                    if (index++ < group.Finalized)
                        continue;
                    table.ITRCommitFinished();
                    group.Finalized++;
                    DurabilityTestHooks.Hit("journal.participant-finalized");
                }

                // An older engine can replay a visible task but cannot finish a
                // prepared queue. Never publish the task ahead of its document.
                if (textQueue != null)
                {
                    textQueue.ITRCommitFinished();
                    DurabilityTestHooks.Hit("journal.text-queue-finalized");
                }

                if (group.MarkerKey.Length != 0)
                    WriteDecision(group.MarkerKey, null, remove: true);
                finished = true;
            }
            finally
            {
                lock (_transactionsTables)
                {
                    if (finished)
                        _transactionsTables.Remove(tranNumber);
                    else
                        group.Finishing = false;
                }
            }
        }

        private byte[] PersistDecision(ulong tranNumber, Group group, bool textQueue)
        {
            var names = new List<string>(group.Tables.Count);
            // Only the engine knows the physical stores of its participants.
            // Keep standalone journals and application callbacks in their historical format.
            bool owned = ReferenceEquals(this, Engine._transactionsJournal);
            bool local = owned && Storage is StorageLayer { IsLocalDisk: true };
            bool client = owned && _transport != null;
            Span<char> stores = !local ? default :
                group.Tables.Count <= 128 ? stackalloc char[group.Tables.Count] : new char[group.Tables.Count];
            string[] files = local || client ? new string[group.Tables.Count] : null;
            foreach (var participant in group.Tables)
            {
                if (participant.Value is LTrie tree && tree.GetType() == typeof(LTrie))
                {
                    tree.ValidateCommitFinish();
                    if (local)
                    {
                        // Use the open file. Rules can change after the table was bound.
                        if (tree.Storage is StorageLayer { StorageForSerializedWrites: FSR disk })
                        {
                            stores[names.Count] = 'D';
                            files[names.Count] = disk.JournalFile(Engine.MainFolder);
                        }
                        else if (tree.Storage is StorageLayer { IsMemory: true })
                        {
                            stores[names.Count] = 'M';
                            files[names.Count] = "-";
                        }
                        else local = false;
                    }
                    else if (client)
                    {
                        // Record the actual participant, never a new lookup of a mutable rule.
                        files[names.Count] = (tree.Storage as StorageLayer)?.StorageForSerializedWrites switch
                        {
                            FSR disk => disk.ClientJournalFile(),
                            RISR remote => Path.GetFileName(remote.Table_FileName),
                            MSR => "-",
                            _ => throw new InvalidOperationException("Unknown remote journal participant.")
                        };
                    }
                }
                else local = client = false;
                names.Add(participant.Key);
            }
            string payload = TransactionJournalPayloadCodec.SerializeDecision(names, local ? stores : default, textQueue, local || client ? files : null);
            if (_sharedOwner != null)
            {
                if (Engine.Disposed)
                    throw new ObjectDisposedException(nameof(DBreezeEngine));
                if (!Engine.DBisOperable)
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                        Engine.DBisOperableReason, null);

                // A public remote journal may also contain application callbacks.
                // Keep those in the retry list, but never invent recovery targets.
                if (names.RemoveAll(name => !Engine.DBreezeSchema.IfUserTableExists(name)) != 0)
                {
                    if (names.Count == 0)
                        return Array.Empty<byte>(); // finalization started, no disk marker
                    payload = TransactionJournalPayloadCodec.Serialize(names);
                }
            }

            // Only the engine assigns keys in the shared durable namespace.
            ulong id = _sharedOwner == null ? tranNumber : _sharedOwner.GetTransactionNumber();
            byte[] key = id.To_8_bytes_array_BigEndian();
            WriteDecision(key, Encoding.UTF8.GetBytes(payload), remove: false);
            return key;
        }

        private void WriteDecision(byte[] key, byte[] payload, bool remove)
        {
            var owner = _sharedOwner ?? this;
            lock (owner._sync_journalIo)
            {
                var journal = owner.LTrie ?? throw new ObjectDisposedException(nameof(TransactionsJournal));
                if (_sharedOwner != null && !Engine.DBisOperable)
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE,
                        Engine.DBisOperableReason, null);
                try
                {
                    if (!remove)
                    {
                        journal.Add(ref key, ref payload);
                        DurabilityTestHooks.Hit("journal.before-commit-marker");
                        journal.Commit();
                        DurabilityTestHooks.Hit("journal.committed");
                        return;
                    }

                    journal.Remove(ref key);
                    journal.Commit();
                    DurabilityTestHooks.Hit("journal.removed");

                    // Other journal instances have independent registrations.
                    // Check the physical marker count under the same IO lock.
                    if (journal.Storage.Length > MaxlengthOfTransactionFile && journal.Count(false) == 0)
                        owner.RecreateJournalStorage();
                }
                catch
                {
                    // Normal engine commits report IO failures via the coordinator.
                    // A standalone remote participant uses this same physical journal.
                    if (_sharedOwner != null)
                    {
                        Engine.DBisOperableReason = "TransactionsJournal.WriteDecision";
                        Engine.DBisOperable = false;
                    }
                    throw;
                }
            }
        }

        /// <summary>
        /// Cancel a registration before a durable decision has been made.
        /// </summary>
        public void RemoveTransactionFromDictionary(ulong tranNumber)
        {
            lock (_transactionsTables)
            {
                if (_transactionsTables.TryGetValue(tranNumber, out var group) &&
                    (group.Finishing || group.MarkerKey != null))
                    throw new InvalidOperationException("Cannot discard a transaction during finalization.");
                _transactionsTables.Remove(tranNumber);
            }
        }

        /// <summary>
        /// Returns new transaction number
        /// </summary>
        /// <returns></returns>
        public ulong GetTransactionNumber()
        {
            return System.Threading.Interlocked.Increment(ref _transactionNumber);
        }
    }
}
