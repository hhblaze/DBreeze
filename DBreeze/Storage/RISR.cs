/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.IO;

using DBreeze.Utils;
using DBreeze.Exceptions;

namespace DBreeze.Storage
{
    /// <summary>
    /// DBreeze Remote Instance SR implementation
    /// Specially designed for DBreeze specific storage format.
    /// Not for common usage.
    /// </summary>
    internal class RISR : IStorage
    {
        //!!try catches can be taken away from reads and writes, when procs are fully balanced

        private const int RemoteIoChunkSize = 1024 * 1024;
        
        #region "Variables"

        /// <summary>
        /// Indicates subsystem vitality
        /// </summary>
        public bool IsOperable = true;
        /// <summary>
        /// Random buffer
        /// </summary>
        readonly BufferedWriteSet _randBuf = new BufferedWriteSet();

        /// <summary>
        /// Record in rollback is characterized with 
        /// </summary>
        class RollbackRecord
        {
            /// <summary>
            /// offset in rollback file
            /// </summary>
            public long o { get; set; }
            /// <summary>
            /// Length in rollback file
            /// </summary>
            public int l { get; set; }
        }

        /// <summary>
        /// Rollback cache
        /// Key is offset in data file, value is corresponding offset and length in rollback file
        /// </summary>
        Dictionary<long, RollbackRecord> _rollbackCache = new Dictionary<long, RollbackRecord>();

        /// <summary>
        /// Random buffer maximal size before flush
        /// </summary>
       int maxRandomBufferSize = 3000000; //Random buffer size before flush
       int maxRandomElementsCount = 500; //Random buffer maximal quantity of elements in buffer before flush

       int _seqBufCapacity = 1048576;
        MemoryStorage _seqBuf = new MemoryStorage(1024, 1024 * 100, MemoryStorage.eMemoryExpandStartegy.FIXED_LENGTH_INCREASE);     
       
        int usedBufferSize = 0; //Used buffer size before flush
        /// <summary>
        /// Rollback file re-creation after initialization
        /// </summary>
        public int MaxRollbackFileSize = 131072;

        string _fileName = String.Empty;
        ulong ulFileName = 0;   //ulong file name, for backup purposes
        object lock_fs = new object();
        // Used by modern record readers to keep a multi-request read within the
        // same committed view. The wire protocol and existing monitor are reused.
        internal object RecordReadGate { get { return lock_fs; } }
        internal long CommittedReadEpoch = 1;
        //int _fileStreamBufferSize = 8192;

        //FileStream _fsData = null;
        //FileStream _fsRollback = null;
        //FileStream _fsRollbackHelper = null;


        /// <summary>
        /// Pointer to the end of file, before current commit
        /// </summary>
        long eofData = 0;
        long eofRollback = 0;

        TrieSettings _trieSettings = null;
        ushort DefaultPointerLen = 0;
        DBreezeConfiguration _configuration = null;

        bool _backupIsActive = false;

        /// <summary>
        /// DateTime when file was initialized. Is remembered by LTrieRow, based on this file.
        /// If file is change after RestoreTableFromTheOtherTable or RecreateFiles,
        /// LTrieRow will have different version and will return exception.
        /// </summary>
        DateTime _storageFixTime = DateTime.UtcNow;

        DBreeze.Storage.RemoteInstance.RemoteInstanceCommander RIC = null;

        #endregion

        // Older targets construct this shared storage through the three-argument overload.
        private readonly bool _stopOnUnconfirmedCommit;

        public RISR(string fileName, TrieSettings trieSettings, DBreezeConfiguration configuration)
            : this(fileName, trieSettings, configuration, configuration.RICommunicator, false) { }

        internal RISR(string fileName, TrieSettings trieSettings, DBreezeConfiguration configuration,
            DBreeze.Storage.RemoteInstance.IRemoteInstanceCommunicator transport, bool stopOnUnconfirmedCommit)
        {
            _stopOnUnconfirmedCommit = stopOnUnconfirmedCommit;
            this._fileName = fileName;
            this._configuration = configuration;
            this._trieSettings = trieSettings;
            DefaultPointerLen = this._trieSettings.POINTER_LENGTH;
                        
            _backupIsActive = this._configuration.Backup.IsActive;

            // Only backup records identify a file by its numeric id.
#if DBREEZE_REMOTE_RECOVERY
            if (_backupIsActive)
#endif
                ulFileName = configuration.Backup.BackupFNP.ParseFilename(Path.GetFileNameWithoutExtension(fileName));

            //Setting up RemoteCommander
            RIC = new DBreeze.Storage.RemoteInstance.RemoteInstanceCommander(transport);

            InitFiles();
        }

        /// <summary>
        /// Physical length of the storage file
        /// </summary>
        public long Length
        {
            get { lock (lock_fs) { return this.eofData; } }
        }

        /// <summary>
        /// Returns time of file initiation, ead remarks on 
        /// </summary>
        public DateTime StorageFixTime
        {
            get { lock (lock_fs) { return _storageFixTime; } }
        }

        /// <summary>
        /// 
        /// </summary>
        public TrieSettings TrieSettings
        {
            get { return _trieSettings; }
        }

        /// <summary>
        /// 
        /// </summary>
        public DBreezeConfiguration DbreezeConfiguration
        {
            get { return this._configuration; }
        }

        /// <summary>
        /// 
        /// </summary>
        public string Table_FileName
        {
            get { return this._fileName; }
        }

        /// <summary>
        /// 
        /// </summary>
        public void Table_Dispose()
        {
            lock (lock_fs)
            {
                try
                {
                    RIC.CloseRemoteTable();
                }
                finally
                {
                    _randBuf.Clear();
                    _rollbackCache.Clear();
                    usedBufferSize = 0;
                    eofRollback = 0;
                    TransactionalCommitIsStarted = false;
                    _seqBuf.Dispose();
                    unchecked { CommittedReadEpoch++; }
                }
            }
                       
        }

        #region Initialization

        private void InitFiles()
        {
            //Creates filestreams and rollbacks, restores rollback to the initial file, if necessary
          
            try
            {
#if DBREEZE_REMOTE_RECOVERY
                if (_trieSettings is RemoteRecoverySettings recovery)
                {
                    RIC.OpenRemoteTableCore(_fileName, recovery.ExistingOnly ? RemoteRecoverySettings.OpenExisting : (byte)1);
                    recovery.ValidateLength(_fileName, RIC.DataFileLength);
                }
                else
#endif
                    RIC.OpenRemoteTable(this._fileName);

                //this._fsData = new FileStream(this._fileName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);
                //this._fsRollback = new FileStream(this._fileName + ".rol", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);
                //this._fsRollbackHelper = new FileStream(this._fileName + ".rhp", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);

                //!!!!We dont have this value in root yet, could have and economize tail of the file in case if rollback occured

                //if (this._fsData.Length == 0)
                if (RIC.DataFileLength == 0)
                {
                    //Writing initial root data

                    RIC.DataFilePosition = 0;
                    DataWriteExactly(new byte[this._trieSettings.ROOT_SIZE], 0, this._trieSettings.ROOT_SIZE, false);
                    //_fsData.Position = 0;
                    //_fsData.Write(new byte[this._trieSettings.ROOT_SIZE], 0, this._trieSettings.ROOT_SIZE);


                    if (_backupIsActive)
                    {
                        this._configuration.Backup.WriteBackupElement(ulFileName, 0, 0, new byte[this._trieSettings.ROOT_SIZE]);
                    }

                    //no flush here
                }

                eofData = RIC.DataFileLength;
                //eofData = this._fsData.Length;
                               
                //Check is .rhp is empty add 0 pointer
                //if (this._fsRollbackHelper.Length == 0)
                if (RIC.RollbackHelperFileLength == 0)
                {
                    //no sense to write here

                }
                else
                {
                    InitRollback();
                }


                _storageFixTime = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                IsOperable = false;
                try { RIC.CloseRemoteTable(); }
                catch { }
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.DB_IS_NOT_OPERABLE, "RISR INIT FAILED: " + this._fileName, ex);
            }

        }




        #endregion

        #region InitRollback

        private struct StartupRollbackRecord
        {
            public long DataOffset;
            public long RollbackOffset;
            public long Length;
        }

        private void InitRollback()
        {
            byte[] btWork = new byte[8];

            RIC.RollbackHelperFilePosition = 0;
            int markerLength = (int)Math.Min(RIC.RollbackHelperFileLength, btWork.Length);
            RollbackHelperReadExactly(btWork, 0, markerLength);
            //_fsRollbackHelper.Position = 0;
            //_fsRollbackHelper.Read(btWork, 0, 8);
            eofRollback = btWork.To_Int64_BigEndian();

            if (_trieSettings.RollbackRecovery == RollbackRecoveryIntent.FinalizeJournalCommitted)
            {
                FinalizeJournalCommittedRollback();
                return;
            }

            if (eofRollback == 0)
            {
                RecreateRollbackFileIfNeeded();
                return;
            }

            RestoreInitRollback();
            ClearRollbackMarker(false);
            RecreateRollbackFileIfNeeded();
        }

        private void FinalizeJournalCommittedRollback()
        {
            ClearRollbackMarker(true);
            RecreateRollbackFileIfNeeded();
        }

        private void ClearRollbackMarker(bool synchronizeBackup)
        {
            eofRollback = 0;
            byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
            RIC.RollbackHelperFilePosition = 0;
            RollbackHelperWriteExactly(marker, 0, marker.Length, true);
            DurabilityTestHooks.Hit("storage.zero-marker.flushed");
            DurabilityTestHooks.Hit("recovery.marker.flushed");

            if (synchronizeBackup && _backupIsActive)
            {
                _configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                _configuration.Backup.Flush();
            }
        }

        private void RecreateRollbackFileIfNeeded()
        {
            if (RIC.RollbackFileLength >= MaxRollbackFileSize)
            {
                RIC.RollbackFileRecreate();
                DurabilityTestHooks.Hit("recovery.rollback.recycled");
            }
        }

        void RestoreInitRollback()
        {
            List<StartupRollbackRecord> records;
            try
            {
                records = ReadStartupRollbackRecords();
            }
            catch (InvalidDataException)
            {
                RestoreInitRollbackLegacyCompatible();
                return;
            }
            catch (EndOfStreamException)
            {
                RestoreInitRollbackLegacyCompatible();
                return;
            }

            byte[] copyBuffer = new byte[64 * 1024];
            for (int i = records.Count - 1; i >= 0; i--)
            {
                StartupRollbackRecord record = records[i];
                RIC.RollbackFilePosition = record.RollbackOffset;
                RIC.DataFilePosition = record.DataOffset;
                long remaining = record.Length;
                while (remaining > 0)
                {
                    int chunk = remaining > copyBuffer.Length ? copyBuffer.Length : (int)remaining;
                    RollbackReadExactly(copyBuffer, 0, chunk);
                    DataWriteExactly(copyBuffer, 0, chunk, false);
                    remaining -= chunk;
                }
            }

            RIC.DataFileFlush();
            DurabilityTestHooks.Hit("recovery.data.flushed");
        }

        private List<StartupRollbackRecord> ReadStartupRollbackRecords()
        {
            int headerLength = 1 + DefaultPointerLen + 4;
            byte[] header = new byte[headerLength];
            List<StartupRollbackRecord> records = new List<StartupRollbackRecord>();
            long rollbackPosition = 0;

            while (rollbackPosition < eofRollback)
            {
                if (eofRollback - rollbackPosition < headerLength)
                    throw new InvalidDataException("Incomplete rollback record header.");

                RIC.RollbackFilePosition = rollbackPosition;
                RollbackReadExactly(header, 0, header.Length);

                if (header[0] != 1)
                    throw new InvalidDataException("Unknown rollback protocol.");

                ulong targetOffset = 0;
                for (int i = 0; i < DefaultPointerLen; i++)
                    targetOffset = (targetOffset << 8) | header[1 + i];

                uint dataLength = 0;
                int lengthOffset = 1 + DefaultPointerLen;
                for (int i = 0; i < 4; i++)
                    dataLength = (dataLength << 8) | header[lengthOffset + i];

                if (targetOffset > Int64.MaxValue)
                    throw new InvalidDataException("Rollback target offset is too large.");

                long recordEnd = rollbackPosition + headerLength + (long)dataLength;
                if (recordEnd < rollbackPosition || recordEnd > eofRollback)
                    throw new InvalidDataException("Incomplete rollback record payload.");
                if ((long)targetOffset > Int64.MaxValue - dataLength)
                    throw new InvalidDataException("Rollback target range is too large.");

                records.Add(new StartupRollbackRecord
                {
                    DataOffset = (long)targetOffset,
                    RollbackOffset = rollbackPosition + headerLength,
                    Length = dataLength
                });

                rollbackPosition = recordEnd;
            }

            return records;
        }

        private void RestoreInitRollbackLegacyCompatible()
        {
            int headerLength = 1 + DefaultPointerLen + 4;
            byte[] header = new byte[headerLength];
            byte[] copyBuffer = new byte[64 * 1024];
            long rollbackPosition = 0;
            byte[] pendingBufferedWrite = null;
            long pendingBufferedWriteOffset = 0;
            if (eofRollback < 0)
            {
                if (RIC.RollbackFileLength == 0 && unchecked((int)eofRollback) == 0)
                {
                    RIC.DataFileFlush();
                    DurabilityTestHooks.Hit("recovery.data.flushed");
                    return;
                }
                throw new InvalidDataException("Negative rollback marker.");
            }
            long readableEnd = eofRollback < RIC.RollbackFileLength ? eofRollback : RIC.RollbackFileLength;

            while (rollbackPosition < readableEnd)
            {
                if (readableEnd - rollbackPosition < headerLength)
                {
                    RIC.RollbackFilePosition = rollbackPosition;
                    byte[] protocol = new byte[1];
                    RollbackReadExactly(protocol, 0, 1);
                    if (protocol[0] != 1)
                        throw new InvalidDataException("Unknown rollback protocol.");
                    break;
                }

                RIC.RollbackFilePosition = rollbackPosition;
                RollbackReadExactly(header, 0, header.Length);

                if (header[0] != 1)
                    throw new InvalidDataException("Unknown rollback protocol.");

                ulong targetOffset = 0;
                for (int i = 0; i < DefaultPointerLen; i++)
                    targetOffset = (targetOffset << 8) | header[1 + i];

                uint dataLength = 0;
                int lengthOffset = 1 + DefaultPointerLen;
                for (int i = 0; i < 4; i++)
                    dataLength = (dataLength << 8) | header[lengthOffset + i];

                long recordEnd = rollbackPosition + headerLength + (long)dataLength;
                if (recordEnd < rollbackPosition || recordEnd > readableEnd)
                    break;
                if (targetOffset > Int64.MaxValue || (long)targetOffset > Int64.MaxValue - dataLength)
                    throw new ArgumentOutOfRangeException("targetOffset");

                if (pendingBufferedWrite != null)
                {
                    RIC.DataFilePosition = pendingBufferedWriteOffset;
                    DataWriteExactly(pendingBufferedWrite, 0, pendingBufferedWrite.Length, false);
                    RIC.DataFileFlush();
                    pendingBufferedWrite = null;
                }

                if (dataLength < 8192)
                {
                    pendingBufferedWrite = new byte[(int)dataLength];
                    pendingBufferedWriteOffset = (long)targetOffset;
                    RollbackReadExactly(pendingBufferedWrite, 0, pendingBufferedWrite.Length);
                }
                else
                {
                    RIC.DataFilePosition = (long)targetOffset;
                    long remaining = dataLength;
                    while (remaining > 0)
                    {
                        int chunk = remaining > copyBuffer.Length ? copyBuffer.Length : (int)remaining;
                        RollbackReadExactly(copyBuffer, 0, chunk);
                        DataWriteExactly(copyBuffer, 0, chunk, false);
                        remaining -= chunk;
                    }
                    RIC.DataFileFlush();
                }

                rollbackPosition = recordEnd;
            }

            if (pendingBufferedWrite != null)
            {
                RIC.DataFilePosition = pendingBufferedWriteOffset;
                DataWriteExactly(pendingBufferedWrite, 0, pendingBufferedWrite.Length, false);
            }

            RIC.DataFileFlush();
            DurabilityTestHooks.Hit("recovery.data.flushed");
        }

        private void DataReadExactly(byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int chunk = count > RemoteIoChunkSize ? RemoteIoChunkSize : count;
                int read = RIC.DataFileRead(buffer, offset, chunk);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of remote data stream.");
                offset += read;
                count -= read;
            }
        }

        private void RollbackReadExactly(byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int chunk = count > RemoteIoChunkSize ? RemoteIoChunkSize : count;
                int read = RIC.RollbackFileRead(buffer, offset, chunk);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of remote rollback stream.");
                offset += read;
                count -= read;
            }
        }

        private void RollbackHelperReadExactly(byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int chunk = count > RemoteIoChunkSize ? RemoteIoChunkSize : count;
                int read = RIC.RollbackHelperFileRead(buffer, offset, chunk);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of remote rollback helper stream.");
                offset += read;
                count -= read;
            }
        }

        private void DataWriteExactly(byte[] buffer, int offset, int count, bool withFlush)
        {
            if (count == 0)
            {
                RIC.DataFileWrite(buffer, offset, 0, withFlush);
                return;
            }

            while (count > 0)
            {
                int chunk = count > RemoteIoChunkSize ? RemoteIoChunkSize : count;
                RIC.DataFileWrite(buffer, offset, chunk, withFlush && chunk == count);
                offset += chunk;
                count -= chunk;
            }
        }

        private void RollbackWriteExactly(byte[] buffer, int offset, int count, bool withFlush)
        {
            if (count == 0)
            {
                RIC.RollbackFileWrite(buffer, offset, 0, withFlush);
                return;
            }

            while (count > 0)
            {
                int chunk = count > RemoteIoChunkSize ? RemoteIoChunkSize : count;
                RIC.RollbackFileWrite(buffer, offset, chunk, withFlush && chunk == count);
                offset += chunk;
                count -= chunk;
            }
        }

        private void RollbackHelperWriteExactly(byte[] buffer, int offset, int count, bool withFlush)
        {
            if (count == 0)
            {
                RIC.RollbackHelperFileWrite(buffer, offset, 0, withFlush);
                return;
            }

            while (count > 0)
            {
                int chunk = count > RemoteIoChunkSize ? RemoteIoChunkSize : count;
                RIC.RollbackHelperFileWrite(buffer, offset, chunk, withFlush && chunk == count);
                offset += chunk;
                count -= chunk;
            }
        }
        #endregion

//        #region "NET FLUSH"
//#if NET40
//        public static void NET_Flush(FileStream mfs)
//        {
//            mfs.Flush(true);
//        }
//#else

//        [System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
//        private static extern bool FlushFileBuffers(IntPtr hFile);

//        public static void NET_Flush(FileStream mfs)
//        {
//            mfs.Flush();
//            IntPtr handle = mfs.SafeFileHandle.DangerousGetHandle();

//            if (!FlushFileBuffers(handle))
//                throw new System.ComponentModel.Win32Exception();
//        }
//#endif
//        #endregion



        #region "RestoreTableFromTheOtherTable"

        /// <summary>
        /// 
        /// </summary>
        /// <param name="newTableFullPath"></param>
        public void RestoreTableFromTheOtherTable(string newTableFullPath)
        {
            throw new Exception("RestoreTableFromTheOtherTable currently not available in RISR mode");

            //lock (lock_fs)
            //{
            //    if (_fsData != null)
            //    {
            //        _fsData.Close();
            //        _fsData.Dispose();
            //        _fsData = null;
            //    }

            //    if (_fsRollback != null)
            //    {
            //        _fsRollback.Close();
            //        _fsRollback.Dispose();
            //        _fsRollback = null;
            //    }

            //    if (_fsRollbackHelper != null)
            //    {
            //        _fsRollbackHelper.Close();
            //        _fsRollbackHelper.Dispose();
            //        _fsRollbackHelper = null;
            //    }

            //    _randBuf.Clear();
            //    _rollbackCache.Clear();
            //    usedBufferSize = 0;
            //    eofRollback = 0;
            //    eofData = 0;
            //    _seqBuf.Clear(true);
                

            //    File.Delete(this._fileName);
            //    File.Delete(this._fileName + ".rol");
            //    File.Delete(this._fileName + ".rhp");

            //    if (File.Exists(newTableFullPath))
            //        File.Move(newTableFullPath, this._fileName);

            //    if(File.Exists(newTableFullPath + ".rol"))
            //        File.Move(newTableFullPath + ".rol", this._fileName + ".rol");

            //    if (File.Exists(newTableFullPath + ".rhp"))
            //        File.Move(newTableFullPath + ".rhp", this._fileName + ".rhp");

            //    InitFiles();

            //}
        }
        #endregion

        #region "Recreate Files"

        /// <summary>
        /// 
        /// </summary>
        public void RecreateFiles()
        {
            lock (lock_fs)
            {
                EnsureCommitResolved();
                RIC.DeleteRemoteTable();
                //if (_fsData != null)
                //{
                //    _fsData.Close();
                //    _fsData.Dispose();
                //    _fsData = null;
                //}

                //if (_fsRollback != null)
                //{
                //    _fsRollback.Close();
                //    _fsRollback.Dispose();
                //    _fsRollback = null;
                //}

                //if (_fsRollbackHelper != null)
                //{
                //    _fsRollbackHelper.Close();
                //    _fsRollbackHelper.Dispose();
                //    _fsRollbackHelper = null;
                //}

                _randBuf.Clear();
                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();
                usedBufferSize = 0;
                eofRollback = 0;
                eofData = 0;
                _seqBuf.Clear(true);

                //File.Delete(this._fileName);
                //File.Delete(this._fileName + ".rol");
                //File.Delete(this._fileName + ".rhp");
                
                InitFiles();
#if DBREEZE_REMOTE_RECOVERY
                TransactionalCommitIsStarted = false;
#endif

            }
        }
        #endregion



        /// <summary>
        /// Must be called from lock_fs
        /// </summary>
        void FlushSequentialBuffer()
        {

            if (_seqBuf.EOF == 0)
                return;

            long pos = RIC.DataFileLength;
            RIC.DataFilePosition = pos;
            DataWriteExactly(_seqBuf.RawBuffer, 0, _seqBuf.EOF, false);

            //long pos = _fsData.Length;
            //_fsData.Position = pos;
            //_fsData.Write(_seqBuf.RawBuffer, 0, _seqBuf.EOF);
            
            if (_backupIsActive)
            {
                this._configuration.Backup.WriteBackupElement(ulFileName, 0, pos, _seqBuf.RawBuffer, 0, _seqBuf.EOF);
            }

            _seqBuf.Clear(false);
        }

        
        /// <summary>
        /// 
        /// </summary>
        /// <param name="data"></param>
        /// <returns></returns>
        public byte[] Table_WriteToTheEnd(byte[] data)
        {
            if (data == null)
                throw new ArgumentNullException("data");

            long position = 0;
            byte[] encodedPosition = null;

            /* Emulation of the direct write to the disk without sequential cache */

            //_fsData.Position = position = _fsData.Length;
            //_fsData.Write(data, 0, data.Length);

            //return ((ulong)position).To_8_bytes_array_BigEndian().Substring(8 - DefaultPointerLen, DefaultPointerLen);

            /**************************************************************/

           

            lock (lock_fs)
            {
                EnsureCommitResolved();
                //case when incoming data bigger then buffer, we clean buffer and write data directly to the disk

                if (data.Length > _seqBufCapacity)
                {
                    FlushSequentialBuffer();

                    RIC.DataFilePosition = position = RIC.DataFileLength;
                    if (position > Int64.MaxValue - data.Length)
                        throw new InvalidOperationException("Storage length overflow.");
                    encodedPosition = EncodePointer(position);
                    DataWriteExactly(data, 0, data.Length, false);

                    if (_backupIsActive)
                    {
                        this._configuration.Backup.WriteBackupElement(ulFileName, 0, position, data);
                    }

                    //_fsData.Position = position = _fsData.Length;
                    //_fsData.Write(data, 0, data.Length);

                    return encodedPosition;
                }
                
                //Time to clean buffer
                if (data.Length > _seqBufCapacity - _seqBuf.EOF)
                {
                    FlushSequentialBuffer();
                }

                //Writing into buffer

                position = checked(RIC.DataFileLength + _seqBuf.EOF);
                encodedPosition = EncodePointer(position);
                //position = _fsData.Length + _seqBuf.EOF;

                _seqBuf.Write_ToTheEnd(data);
                
                //eofData (ptr to the end of file before current commit) will be increased only after flush

            }
                        
            return encodedPosition;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="offset"></param>
        /// <param name="data"></param>
        public void Table_WriteByOffset(byte[] offset, byte[] data)
        {
            Table_WriteByOffset((long)offset.DynamicLength_To_UInt64_BigEndian(), data);
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="offset"></param>
        /// <param name="data"></param>
#if DBREEZE_REMOTE_RECOVERY
        public void Table_WriteByOffset(long offset, byte[] data) =>
            WriteByOffset(offset, data, copyInput: false);

        internal void WriteByOffset(long offset, byte[] data, bool copyInput)
#else
        public void Table_WriteByOffset(long offset, byte[] data)
#endif
        {

            /* Emulation of the direct save without random cache */
            //lock (lock_fs)
            //{
            //    FlushSequentialBuffer();
            //    _fsData.Position = offset;
            //    _fsData.Write(data, 0, data.Length);
            //}

            //Console.WriteLine("yeah");
            //return;
            /******************************************************/


            //DB RULE1. We cant update and go out of the end of file
            //!! ALL throw new Exception must be taken away after testS
            //!! This is a cutted implementation for DBreeze we dont take care buffer elements overlapping (start+len U some elements -> should be not possible)
            //overwriting partly file and partly sequential buffer is not allowed

            if (data == null || data.Length == 0)
            {
                throw new Exception("RISR.WriteByOffset: data == null || data.Length == 0");
            }

            lock (lock_fs)
            {
                EnsureCommitResolved();
                if (offset < 0 || offset > Int64.MaxValue - data.Length)
                    throw new ArgumentOutOfRangeException("offset");
                long writeEnd = offset + data.Length;

                //if (offset >= _fsData.Length)
                if (offset >= RIC.DataFileLength)
                {
                    if (writeEnd > checked(RIC.DataFileLength + _seqBuf.EOF))
                        throw new ArgumentOutOfRangeException("offset");
                    //Overwriting sequential buffer
                    //_seqBuf.Write_ByOffset(Convert.ToInt32(offset - _fsData.Length), data);                    
                    _seqBuf.Write_ByOffset(Convert.ToInt32(offset - RIC.DataFileLength), data);                    
                    return;
                }

                //if (offset < _fsData.Length && offset + data.Length > _fsData.Length)
                if (offset < RIC.DataFileLength && writeEnd > RIC.DataFileLength)
                {
                    throw new Exception("RISR.WriteByOffset: offset < _fsData.Length && offset + data.Length > _fsData.Length");
                }

                //if (offset + data.Length > (_fsData.Length + _seqBuf.EOF))
                if (writeEnd > checked(RIC.DataFileLength + _seqBuf.EOF))
                {
                    //DB RULE1. We cant update and go out of the end of file. Only if we write into empty file root in the beginning
                    throw new Exception("RISR.WriteByOffset: offset + data.Length > (_fsData.Length + seqEOF)");
                }

#if DBREEZE_REMOTE_RECOVERY
                if (copyInput)
                    _randBuf.AddSnapshot(offset, data);
                else
                    _randBuf.Add(offset, data);
#else
                _randBuf.Add(offset, data);
#endif
                usedBufferSize = checked(usedBufferSize + data.Length);

                //if we are able to store data into buffer lets do it                
                if (usedBufferSize >= maxRandomBufferSize || _randBuf.WriteOperations > maxRandomElementsCount)
                    FlushRandomBuffer();
            }
        }

        private byte[] EncodePointer(long position)
        {
            if (position < 0)
                throw new ArgumentOutOfRangeException("position");

            byte[] pointer = new byte[DefaultPointerLen];
            ulong value = (ulong)position;
            for (int i = pointer.Length - 1; i >= 0; i--)
            {
                pointer[i] = (byte)value;
                value >>= 8;
            }
            if (value != 0)
                throw new InvalidOperationException("Storage position does not fit configured pointer length.");
            return pointer;
        }
        
        /// <summary>
        /// Is called only from lock_fs and must be finished by calling NET_Flush
        /// </summary>     
        void FlushRandomBuffer()
        {
            if (_randBuf.Count == 0)
            {
                return;
            }

            //First we write all data into rollback file and helper, calling flush on rollback
            //then updating data of data file but dont call update
            //clearing random buffer

            bool flushRollback = false;

            //first loop for saving rollback data
            for (int i = 0; i < _randBuf.Count; i++)
            {
                BufferedWriteSet.Segment segment = _randBuf[i];
                if (PreserveRollbackRange(segment.Offset, segment.Length))
                    flushRollback = true;
            }

            if (flushRollback)
            {
                DurabilityTestHooks.Hit("storage.rollback.written");

                //Flushing rollback
                RIC.RollbackFileFlush();
                DurabilityTestHooks.Hit("storage.rollback.flushed");
                //NET_Flush(_fsRollback);

                //Writing into helper
                byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
                RIC.RollbackHelperFilePosition = 0;
                RollbackHelperWriteExactly(marker, 0, marker.Length, true);
                DurabilityTestHooks.Hit("storage.active-marker.flushed");
                //_fsRollbackHelper.Position = 0;
                //_fsRollbackHelper.Write(eofRollback.To_8_bytes_array_BigEndian(), 0, 8);
                ////Flushing rollback helper
                //NET_Flush(_fsRollbackHelper);


                if (_backupIsActive)
                {
                    this._configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                    this._configuration.Backup.Flush();
                }
            }

            //second loop for saving data
            for (int i = 0; i < _randBuf.Count; i++)
            {
                BufferedWriteSet.Segment segment = _randBuf[i];
                RIC.DataFilePosition = segment.Offset;
                DataWriteExactly(segment.Buffer, segment.BufferOffset, segment.Length, false);

                if (_backupIsActive)
                {
                    _configuration.Backup.WriteBackupElement(ulFileName, 0, segment.Offset,
                        segment.Buffer, segment.BufferOffset, segment.Length);
                }
            }
            DurabilityTestHooks.Hit("storage.data.written");

            //No flush of data file, it will be done on Flush()                        

            _randBuf.Clear();
            usedBufferSize = 0;
        }

        private bool PreserveRollbackRange(long dataOffset, int length)
        {
            long end = checked(dataOffset + length);
            long cursor = dataOffset;
            bool appended = false;

            while (cursor < end)
            {
                long coveredEnd = cursor;
                long nextCoveredStart = end;
                foreach (KeyValuePair<long, RollbackRecord> rollback in _rollbackCache)
                {
                    long rollbackEnd = rollback.Key + rollback.Value.l;
                    if (rollback.Key <= cursor && rollbackEnd > coveredEnd)
                        coveredEnd = rollbackEnd;
                    else if (rollback.Key > cursor && rollback.Key < nextCoveredStart)
                        nextCoveredStart = rollback.Key;
                }

                if (coveredEnd > cursor)
                {
                    cursor = coveredEnd < end ? coveredEnd : end;
                    continue;
                }

                int uncoveredLength = checked((int)(nextCoveredStart - cursor));
                AppendRollbackRecord(cursor, uncoveredLength);
                appended = true;
                cursor = nextCoveredStart;
            }

            return appended;
        }

        private void AppendRollbackRecord(long dataOffset, int length)
        {
            int headerLength = 1 + DefaultPointerLen + 4;
            byte[] record = new byte[checked(headerLength + length)];
            record[0] = 1;

            ulong encodedOffset = (ulong)dataOffset;
            for (int i = DefaultPointerLen; i > 0; i--)
            {
                record[i] = (byte)encodedOffset;
                encodedOffset >>= 8;
            }
            if (encodedOffset != 0)
                throw new InvalidOperationException("Storage offset does not fit configured pointer length.");

            uint encodedLength = (uint)length;
            int lengthOffset = 1 + DefaultPointerLen;
            record[lengthOffset] = (byte)(encodedLength >> 24);
            record[lengthOffset + 1] = (byte)(encodedLength >> 16);
            record[lengthOffset + 2] = (byte)(encodedLength >> 8);
            record[lengthOffset + 3] = (byte)encodedLength;

            RIC.DataFilePosition = dataOffset;
            DataReadExactly(record, headerLength, length);

            long recordOffset = eofRollback;
            RIC.RollbackFilePosition = recordOffset;
            RollbackWriteExactly(record, 0, record.Length, false);
            if (_backupIsActive)
                _configuration.Backup.WriteBackupElement(ulFileName, 1, recordOffset, record);

            _rollbackCache.Add(dataOffset, new RollbackRecord { o = recordOffset + headerLength, l = length });
            eofRollback = checked(recordOffset + record.Length);
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="useCache"></param>
        /// <param name="offset"></param>
        /// <param name="count"></param>
        /// <returns></returns>
        public byte[] Table_Read(bool useCache, byte[] offset, int count)
        {
            return Table_Read(useCache, (long)offset.DynamicLength_To_UInt64_BigEndian(), count);
        }



        /// <summary>
        /// 
        /// </summary>
        /// <param name="useCache"></param>
        /// <param name="offset"></param>
        /// <param name="count"></param>
        /// <returns></returns>
        public byte[] Table_Read(bool useCache, long offset, int count)
        {
            lock (lock_fs)
            {
                EnsureCommitResolved();
                if (offset < 0)
                    throw new ArgumentOutOfRangeException("offset");
                if (count < 0)
                    throw new ArgumentOutOfRangeException("count");

                long dataLength = RIC.DataFileLength;
                if (!useCache)
                {
                    int resultLength = GetReadLength(offset, count, checked(dataLength + _seqBuf.EOF));
                    if (resultLength == 0)
                        return new byte[0];

                    byte[] result = new byte[resultLength];
                    if (offset < dataLength)
                    {
                        int diskPart = (int)Math.Min((long)resultLength, dataLength - offset);
                        RIC.DataFilePosition = offset;
                        DataReadExactly(result, 0, diskPart);
                        if (diskPart < resultLength)
                            Buffer.BlockCopy(_seqBuf.RawBuffer, 0, result, diskPart, resultLength - diskPart);
                    }
                    else
                    {
                        Buffer.BlockCopy(_seqBuf.RawBuffer, checked((int)(offset - dataLength)), result, 0, result.Length);
                    }

                    if (_randBuf.Count != 0)
                        _randBuf.Overlay(offset, result);
                    return result;
                }

                long visibleLength = offset > eofData && TransactionalCommitIsStarted ? dataLength : eofData;
                int committedLength = GetReadLength(offset, count, visibleLength);
                if (committedLength == 0)
                    return new byte[0];

                byte[] committed = new byte[committedLength];
                RIC.DataFilePosition = offset;
                DataReadExactly(committed, 0, committed.Length);

                foreach (KeyValuePair<long, RollbackRecord> rollback in _rollbackCache)
                {
                    long rollbackEnd = rollback.Key + rollback.Value.l;
                    long resultEnd = offset + committed.Length;
                    if (rollback.Key >= resultEnd || rollbackEnd <= offset)
                        continue;

                    byte[] rollbackData = new byte[rollback.Value.l];
                    RIC.RollbackFilePosition = rollback.Value.o;
                    RollbackReadExactly(rollbackData, 0, rollbackData.Length);
                    CopyIntersection(rollback.Key, rollbackData, offset, committed);
                }

                return committed;
            }
        }

        private static int GetReadLength(long offset, int count, long length)
        {
            if (count == 0 || offset >= length)
                return 0;
            long available = length - offset;
            return available < count ? (int)available : count;
        }

        private static void CopyIntersection(long sourceOffset, byte[] source, long destinationOffset, byte[] destination)
        {
            long sourceEnd = sourceOffset + source.Length;
            long destinationEnd = destinationOffset + destination.Length;
            long copyStart = sourceOffset > destinationOffset ? sourceOffset : destinationOffset;
            long copyEnd = sourceEnd < destinationEnd ? sourceEnd : destinationEnd;
            if (copyStart >= copyEnd)
                return;

            Buffer.BlockCopy(source, (int)(copyStart - sourceOffset), destination,
                (int)(copyStart - destinationOffset), (int)(copyEnd - copyStart));
        }

        #if false
        private byte[] Table_ReadLegacy(bool useCache, long offset, int count)
        {
            byte[] res = null;

            lock (lock_fs)
            {
                if (!useCache)
                {
                    //WRITER

                    //We read exactly what is already saved, without rollback.
                    //all data must be either in file or in buffer
                    //we must form resulting byte[] 

                    //Buffer
                    //Finding first element which is smaller or equal then offset
                    List<long> bufKeys = new List<long>();

                    if (_randBuf.Count() > 0)
                    {
                        var qkvp = _randBuf.OrderByDescending(r => r.Key).Where(r => r.Key < offset).Take(1).Where(r => (r.Key + r.Value.Length - 1) >= offset);


                        if (qkvp.Count() > 0)
                        {
                            bufKeys.Add(qkvp.FirstOrDefault().Key);
                        }

                        foreach (var kvp in _randBuf.OrderBy(r => r.Key).Where(r => r.Key >= offset && r.Key < (offset + count)))
                        {
                            bufKeys.Add(kvp.Key);
                        }
                    }

                    //reading full byte[] from original file and putting on top keys
                    //We use full length of the file
                    if (offset + count > RIC.DataFileLength + _seqBuf.EOF)
                        res = new byte[RIC.DataFileLength + _seqBuf.EOF - offset];
                    else
                        res = new byte[count];
                    //if (offset + count > _fsData.Length + _seqBuf.EOF)
                    //    res = new byte[_fsData.Length + _seqBuf.EOF - offset];
                    //else
                    //    res = new byte[count];

                    byte[] btWork = null;

                    //if (offset < _fsData.Length)
                    if (offset < RIC.DataFileLength)
                    {
                        //Starting reading from file
                        //_fsData.Position = offset;
                        RIC.DataFilePosition = offset;

                        //if (offset + res.Length <= _fsData.Length)
                        if (offset + res.Length <= RIC.DataFileLength)
                        {
                            //must be taken completely from file
                            //_fsData.Read(res, 0, res.Length);
                            DataReadExactly(res, 0, res.Length);
                            //Console.WriteLine("3;{0};{1}", offset, ((res == null) ? -1 : res.Length));
                        }
                        else
                        {
                            //partly from file, partly from sequential cache
                            //int v1 = Convert.ToInt32(_fsData.Length - offset);
                            //_fsData.Read(res, 0, v1);
                            int v1 = Convert.ToInt32(RIC.DataFileLength - offset);
                            DataReadExactly(res, 0, v1);
                            //Console.WriteLine("4;{0};{1}", offset, ((res == null) ? -1 : res.Length));
                            Buffer.BlockCopy(_seqBuf.RawBuffer, 0, res, v1, res.Length - v1);
                            
                        }
                    }
                    else
                    {
                        //!!! threat if seqBuf is empty, should not happen thou

                        //completely taken from seqbuf
                        //Buffer.BlockCopy(_seqBuf.RawBuffer, Convert.ToInt32(offset - _fsData.Length), res, 0, res.Length);
                        Buffer.BlockCopy(_seqBuf.RawBuffer, Convert.ToInt32(offset - RIC.DataFileLength), res, 0, res.Length);
                    }


                    //putting on top
                    foreach (var bk in bufKeys)
                    {
                        if (offset + res.Length <= bk)
                            continue;

                        btWork = _randBuf[bk];

                        bool cut = false;
                        int start = 0;
                        int stop = btWork.Length;

                        if (bk < offset)
                        {
                            cut = true;
                            start = Convert.ToInt32(offset - bk);
                        }

                        if ((offset + count) < (bk + btWork.Length))
                        {
                            cut = true;
                            stop = Convert.ToInt32(offset + count - bk);
                        }

                        if (cut)
                        {
                            byte[] tmp = new byte[stop - start];
                            Buffer.BlockCopy(btWork, start, tmp, 0, tmp.Length);
                            btWork = tmp;
                        }

                        Buffer.BlockCopy(btWork, 0, res, (start > 0) ? 0 : Convert.ToInt32(bk - offset), btWork.Length);
                    }


                }
                else
                {
                    //READER

                    //we must use rollback file.
                    //We can read only up to commited file lengh eofData

                    List<long> bufKeys = new List<long>();
                                        
                    if (_rollbackCache.Count() > 0)
                    {
                        var qkvp = _rollbackCache.OrderByDescending(r => r.Key).Where(r => r.Key < offset).Take(1).Where(r => (r.Key + r.Value.l - 1) >= offset);


                        if (qkvp.Count() > 0)
                        {
                            bufKeys.Add(qkvp.FirstOrDefault().Key);
                        }

                        foreach (var kvp in _rollbackCache.OrderBy(r => r.Key).Where(r => r.Key >= offset && r.Key < (offset + count)))
                        {
                            bufKeys.Add(kvp.Key);
                        }
                    }

                    //reading full byte[] from original file and putting on top keys

                    /*
                         * Transaction with minimum 2 tables. T2 is inserted, reference to T2 KVP is taken, then this reference is saved into T1.
                         * Commit().
                         * Commit calls TransactionalCommit for every table sequentially. First it meets table T1, then T2.
                         * In both tables TransactionalCommit procedures are successfull.
                         * then Commit procedure for each table calls TransactionalCommitIsFinished (this proc will clear rollback refs and moves eofData for every table).
                         * First encounters T1 and only then T2. 
                         * ....Somewhere here (between calling T1 and T2 TransactionalCommitIsFinished) starts a parallel thread. 
                         * After T1 TransactionalCommitIsFinished our parallel thread P1 reads data from T1, 
                         * and gets SelectDirect reference to T2 KVP. Then tries to read from not yet TransactionalCommitIsFinished T2.
                         * and for T2 happens: eofData < offset
                         * 
                         * To avoid such specific case we use for calculation this._fsData.Length instead of eofData in case if (eofData < offset && TransactionalCommitIsStarted)            
                         * 19.07.2013 10:25
                        */

                    //WAS
                    //if (offset + count > eofData)
                    //    res = new byte[eofData - offset];
                    //else
                    //    res = new byte[count];
                    ///////

                    //NOW
                    if (offset + count > eofData)
                    {
                        if (eofData < offset && TransactionalCommitIsStarted)   //NOT FINISHED multi-table COMMIT. SelectDirect case
                        {
                            //Probably not finished transaction and SelectDirect case. We return value,
                            //because at this momont all transaction table have successfully gone through TransactionalCommit() procedure.

                            //if (offset + count > this._fsData.Length)
                            if (offset + count > RIC.DataFileLength)
                            {
                                //res = new byte[this._fsData.Length - offset];
                                res = new byte[RIC.DataFileLength - offset];
                            }
                            else
                            {
                                res = new byte[count];
                            }
                        }
                        else
                        {
                            res = new byte[eofData - offset];
                        }
                    }
                    else
                        res = new byte[count];
                    ///////

                    RIC.DataFilePosition = offset;
                    DataReadExactly(res, 0, res.Length);
                    //Console.WriteLine("1;{0};{1}", offset, ((res == null) ? -1 : res.Length));
                    //_fsData.Position = offset;
                    //_fsData.Read(res, 0, res.Length);

                    byte[] btWork = null;
                    RollbackRecord rb = null;
                    //putting on top
                    foreach (var bk in bufKeys)
                    {
                        if (offset + res.Length <= bk)
                            continue;

                        rb = _rollbackCache[bk];
                        //reading from rollback
                        btWork = new byte[rb.l];

                        RIC.RollbackFilePosition = rb.o;
                        RollbackReadExactly(btWork, 0, btWork.Length);
                        //_fsRollback.Position = rb.o;
                        //_fsRollback.Read(btWork, 0, btWork.Length);

                        bool cut = false;
                        int start = 0;
                        int stop = btWork.Length;

                        if (bk < offset)
                        {
                            cut = true;
                            start = Convert.ToInt32(offset - bk);
                        }

                        if ((offset + count) < (bk + btWork.Length))
                        {
                            cut = true;
                            stop = Convert.ToInt32(offset + count - bk);
                        }

                        if (cut)
                        {
                            byte[] tmp = new byte[stop - start];
                            Buffer.BlockCopy(btWork, start, tmp, 0, tmp.Length);
                            btWork = tmp;
                        }

                        Buffer.BlockCopy(btWork, 0, res, (start > 0) ? 0 : Convert.ToInt32(bk - offset), btWork.Length);
                    }

                }
            }

            return res;
        }
        #endif


        internal bool CommitOutcomeUnknown { get; private set; }

        private void EnsureCommitResolved()
        {
            if (CommitOutcomeUnknown)
                throw new InvalidOperationException("Remote commit outcome unknown. Reopen the database before continuing.");
        }

        // All callers hold lock_fs. Once the server may have cleared the
        // marker, replaying even part of the undo log can break a committed row.
        private void FinalizeCommitMarker()
        {
            if (eofRollback == 0)
                return;

            eofRollback = 0;
            byte[] marker = eofRollback.To_8_bytes_array_BigEndian();
            RIC.RollbackHelperFilePosition = 0;
            // Clear this flag only after all required acknowledgements.
            CommitOutcomeUnknown = _stopOnUnconfirmedCommit;
            RollbackHelperWriteExactly(marker, 0, marker.Length, true);
            DurabilityTestHooks.Hit("storage.zero-marker.flushed");
            if (_backupIsActive)
            {
                _configuration.Backup.WriteBackupElement(ulFileName, 2, 0, marker);
                _configuration.Backup.Flush();
            }
            CommitOutcomeUnknown = false;
        }

        /// <summary>
        /// Cleans all buffers and flushes data to the disk
        /// </summary>
        public void Commit()
        {
            lock (lock_fs)
            {
                EnsureCommitResolved();
                FlushSequentialBuffer();
                FlushRandomBuffer();

                RIC.DataFileFlush();
                DurabilityTestHooks.Hit("storage.data.flushed");
                //NET_Flush(_fsData);

                if (_backupIsActive)
                {
                    this._configuration.Backup.Flush();
                }

                FinalizeCommitMarker();
                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();

                //eofData = this._fsData.Length;
                eofData = RIC.DataFileLength;
#if DBREEZE_REMOTE_RECOVERY
                TransactionalCommitIsStarted = false;
#endif
                               
            }
        }

        /// <summary>
        /// Transactional Commit is started
        /// </summary>
        bool TransactionalCommitIsStarted = false;

        /// <summary>
        /// 
        /// </summary>
        public void TransactionalCommit()
        {
            lock (lock_fs)
            {
                EnsureCommitResolved();
                FlushSequentialBuffer();
                FlushRandomBuffer();

                //NET_Flush(_fsData);
                RIC.DataFileFlush();
                DurabilityTestHooks.Hit("storage.data.flushed");

                TransactionalCommitIsStarted = true;
            }

            if (_backupIsActive)
            {
                this._configuration.Backup.Flush();
            }
            DurabilityTestHooks.Hit("transaction.participant-prepared");
        }

        /// <summary>
        /// 
        /// </summary>
        public void TransactionalCommitIsFinished()
        {
            lock (lock_fs)
            {
                EnsureCommitResolved();
                FinalizeCommitMarker();
                unchecked { CommittedReadEpoch++; }
                _rollbackCache.Clear();

                //eofData = this._fsData.Length;
                eofData = RIC.DataFileLength;

                TransactionalCommitIsStarted = false;
            }
        }

        /// <summary>
        /// 
        /// </summary>
        public void TransactionalRollback()
        {
            try
            {
                lock (lock_fs)
                {
                    RollbackCore();
                    TransactionalCommitIsStarted = false;
                }
            }
            catch (Exception ex)
            {
                IsOperable = false;
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.RESTORE_ROLLBACK_DATA_FAILED, this._fileName, ex);
            }
        }

        /// <summary>
        /// Standard and transactional rollback
        /// </summary>
        public void Rollback()
        {
            try
            {
                lock (lock_fs)
                {
                    RollbackCore();
#if DBREEZE_REMOTE_RECOVERY
                    TransactionalCommitIsStarted = false;
#endif
                }
            }
            catch (Exception ex)
            {
                IsOperable = false;
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.RESTORE_ROLLBACK_DATA_FAILED, this._fileName, ex);
            }


        }

        private void RollbackCore()
        {
            EnsureCommitResolved();
            if (_randBuf.Count != 0)
            {
                usedBufferSize = 0;
                _randBuf.Clear();
            }

            if (_rollbackCache.Count == 0)
                return;

            foreach (KeyValuePair<long, RollbackRecord> rollback in _rollbackCache)
            {
                byte[] rollbackData = new byte[rollback.Value.l];
                RIC.RollbackFilePosition = rollback.Value.o;
                RollbackReadExactly(rollbackData, 0, rollbackData.Length);

                RIC.DataFilePosition = rollback.Key;
                DataWriteExactly(rollbackData, 0, rollbackData.Length, false);

                if (_backupIsActive)
                    _configuration.Backup.WriteBackupElement(ulFileName, 0, rollback.Key, rollbackData);
            }

            RIC.DataFileFlush();
            if (_backupIsActive)
                _configuration.Backup.Flush();

            eofRollback = 0;
            RIC.RollbackHelperFilePosition = 0;
            RollbackHelperWriteExactly(eofRollback.To_8_bytes_array_BigEndian(), 0, 8, true);

            if (_backupIsActive)
            {
                _configuration.Backup.WriteBackupElement(ulFileName, 2, 0, eofRollback.To_8_bytes_array_BigEndian());
                _configuration.Backup.Flush();
            }

            unchecked { CommittedReadEpoch++; }
            _rollbackCache.Clear();
        }











        
    }
}
