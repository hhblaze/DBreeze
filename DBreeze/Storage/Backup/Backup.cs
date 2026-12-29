/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.IO;

using DBreeze.Exceptions;
using DBreeze.Utils;

namespace DBreeze.Storage
{
    //For those who doesn't like system snapshot approach.    

    public partial class Backup:IDisposable
    {
        internal object lock_ibp_fs = new object();
        FileStream fs = null;
        //copy from configuration
        internal string DBreezeFolderName = String.Empty;       
       
        int _bufferSize = 8192;
        readonly byte[] _recordHeader = new byte[21];

        public Backup()
        {        
            
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="backupFolderName">Folder where will be restored incremental backup</param>
        public Backup(string backupFolderName)
        {
            this._backupFolderName = backupFolderName;
            this.InitBackupFolder();
        }

        public void Dispose()
        {
            lock (lock_ibp_fs)
            {
                if (fs != null)
                {
                    FileStream stream = fs;
                    fs = null;
                    wasWritten = false;
                    try
                    {
                        FSR.NET_Flush(stream);
                    }
                    finally
                    {
                        stream.Dispose();
                    }
                }
            }
        }

        //public enum eBackupType
        //{
        //    IncrementalBackup
        //}

        private uint _IncrementalBackupFileIntervalMin = 24 * 60;

        /// <summary>
        /// Identifies how often will be created new file for backup (Minimum 5 minutes).
        /// Default value is one day
        /// </summary>
        public uint IncrementalBackupFileIntervalMin 
        {
            get { return _IncrementalBackupFileIntervalMin; }
            set {
                if (value < 5)
                    _IncrementalBackupFileIntervalMin = 5;
                else
                    _IncrementalBackupFileIntervalMin = value;
            }
        }

        internal bool IsActive = false;
        private string _backupFolderName = String.Empty;

        /// <summary>
        /// Folder where backup files will be created
        /// </summary>
        public string BackupFolderName
        {   get {
                    return this._backupFolderName;
                }
            set {
                lock (lock_ibp_fs)
                {
                    if (fs != null)
                    {
                        FileStream stream = fs;
                        fs = null;
                        wasWritten = false;
                        try
                        {
                            FSR.NET_Flush(stream);
                        }
                        finally
                        {
                            stream.Dispose();
                        }
                    }

                    this._backupFolderName = value;
                    InitBackupFolder();
                }
            }
        }

#if DBREEZE_BOUND_CONFIGURATION
        // A relative name belongs to the directory selected by the last setter,
        // even when a new archive interval starts in a different working directory.
        private string _activeFolder;
#else
        private string _activeFolder { get { return _backupFolderName; } }
#endif

        private void InitBackupFolder()
        {
            try
            {
                DirectoryInfo di = new DirectoryInfo(this._backupFolderName);

                if (!di.Exists)
                    di.Create();
                                                
                
                //bmFs = new FileStream(Path.Combine(this._backupFolderName, "DBreezeBM.mg1"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _bufferSize);

#if DBREEZE_BOUND_CONFIGURATION
                _activeFolder = di.FullName;
#endif
                IsActive = true;
            }
            catch (Exception ex)
            {
#if DBREEZE_BOUND_CONFIGURATION
                _activeFolder = null;
#endif
                IsActive = false;                        
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.BACKUP_FOLDER_CREATE_FAILED, ex);
            }
        }

        internal BackupFileNamesParser BackupFNP = new BackupFileNamesParser();

        internal class BackupFileNamesParser
        {
            /// <summary>
            /// Helper for table file names transitions for backup
            /// </summary>
            /// <param name="fileName"></param>
            /// <returns></returns>
            internal ulong ParseFilename(string fileName)
            {
                switch (fileName)
                {
                    case "_DBreezeSchema":
                        return UInt64.MaxValue - 1;
                    case "_DBreezeTranJrnl":
                        return UInt64.MaxValue - 2;
                    case "_DBreezeTextIndexer":
                        return UInt64.MaxValue - 3;
                    case "_DBreezeResources":
                        return UInt64.MaxValue - 4;
#if DBREEZE_JOURNAL_STORAGE
                    case "_DBreezeBM25Indexer":
                        return UInt64.MaxValue - 5;
#endif
                    default:
                        return Convert.ToUInt64(fileName);
                }

            }

            /// <summary>
            /// 
            /// </summary>
            /// <param name="filenumber"></param>
            /// <returns></returns>
            internal string ParseFilenameBack(ulong filenumber)
            {
                switch (filenumber)
                {
                    case (UInt64.MaxValue - 1):
                        return "_DBreezeSchema";
                    case (UInt64.MaxValue - 2):
                        return "_DBreezeTranJrnl";
                    case (UInt64.MaxValue - 3):
                        return "_DBreezeTextIndexer";
                    case (UInt64.MaxValue - 4):
                        return "_DBreezeResources";
#if DBREEZE_JOURNAL_STORAGE
                    case (UInt64.MaxValue - 5):
                        return "_DBreezeBM25Indexer";
#endif
                    default:
                        return filenumber.ToString();
                }

            }
        }


        bool wasWritten = false;

        /// <summary>
        /// Represents incremental backup of protocol 1
        /// </summary>
        /// <param name="fileNumber"></param>
        /// <param name="type">0 - table file, 1 - rollback file, 2 - rollbackhelper, 3 - recreate table file, 5 - removing complete table </param>
        /// <param name="pos"></param>
        /// <param name="data"></param>
        internal void WriteBackupElement(ulong fileNumber, byte type, long pos, byte[] data)
        {
            WriteBackupElement(fileNumber, type, pos, data, 0, data == null ? 0 : data.Length);
        }

        internal void WriteBackupElement(ulong fileNumber, byte type, long pos, byte[] data, int dataOffset, int dataCount)
        {
            if (dataOffset < 0 || dataCount < 0 || data == null && dataCount != 0 || data != null && dataOffset > data.Length - dataCount)
                throw new ArgumentOutOfRangeException("dataOffset/dataCount");

            lock (lock_ibp_fs)
            {
                this.GetFileStream();

                WriteRecord(fileNumber, type, pos, data, dataOffset, dataCount);
            }
        }

        // The caller holds lock_ibp_fs and has selected the archive interval.
        private void WriteRecord(ulong fileNumber, byte type, long pos, byte[] data, int dataOffset, int dataCount)
        {
            uint size;
            int headerLength;
            switch (type)
            {
                case 0:
                case 1:
                case 2:
                    size = checked((uint)(17 + dataCount));
                    headerLength = 21;
                    WriteUInt32BigEndian(_recordHeader, 0, size);
                    WriteUInt64BigEndian(_recordHeader, 4, fileNumber);
                    _recordHeader[12] = type;
                    WriteUInt64BigEndian(_recordHeader, 13, EncodeInt64BigEndian(type == 2 ? 0L : pos));
                    break;
                case 3: //recreate table file
                case 4: //recreate rollback file
                case 5: //removing complete table
                    size = 9;
                    headerLength = 13;
                    WriteUInt32BigEndian(_recordHeader, 0, size);
                    WriteUInt64BigEndian(_recordHeader, 4, fileNumber);
                    _recordHeader[12] = type;
                    break;
                default:
                    throw new InvalidDataException("Unknown incremental backup record type.");
            }

            wasWritten = true;
            fs.Write(_recordHeader, 0, headerLength);
            if (dataCount != 0)
                fs.Write(data, dataOffset, dataCount);
            DurabilityTestHooks.Hit("backup.record.written");
        }

        private static void WriteUInt32BigEndian(byte[] destination, int offset, uint value)
        {
            destination[offset] = (byte)(value >> 24);
            destination[offset + 1] = (byte)(value >> 16);
            destination[offset + 2] = (byte)(value >> 8);
            destination[offset + 3] = (byte)value;
        }

        private static void WriteUInt64BigEndian(byte[] destination, int offset, ulong value)
        {
            for (int i = 7; i >= 0; i--)
            {
                destination[offset + i] = (byte)value;
                value >>= 8;
            }
        }

        private static ulong EncodeInt64BigEndian(long value)
        {
            // DBreeze's legacy signed-integer format offsets Int64 by Int64.MinValue.
            return unchecked((ulong)value) ^ 0x8000000000000000UL;
        }
        public void Flush()
        {
            lock (lock_ibp_fs)
            {
                if (!wasWritten || fs == null)
                    return;

                FSR.NET_Flush(fs);
                DurabilityTestHooks.Hit("backup.flushed");
                wasWritten = false;
            }
        }
        

        ulong currentBackup = 0;

        private void GetFileStream()
        {
            DateTime dtBase = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            TimeSpan ts = DateTime.UtcNow.Subtract(dtBase);
            uint jj = (uint)(ts.TotalMinutes / (double)_IncrementalBackupFileIntervalMin);
            DateTime backupTime = dtBase.AddMinutes(jj * _IncrementalBackupFileIntervalMin);
            ulong bupTime = (ulong)backupTime.Year * 10000000000UL
                + (ulong)backupTime.Month * 100000000UL
                + (ulong)backupTime.Day * 1000000UL
                + (ulong)backupTime.Hour * 10000UL
                + (ulong)backupTime.Minute * 100UL
                + (ulong)backupTime.Second;

            if (fs == null)
            {

                currentBackup = bupTime;
                string bupFileName = String.Format("dbreeze_ibp_{0}.ibp", bupTime);
                string fullBackupFileName = Path.Combine(_activeFolder, bupFileName);

                //fs = new FileStream(fullBackupFileName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,_bufferSize,FileOptions.WriteThrough);
                fs = new FileStream(fullBackupFileName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _bufferSize,FileOptions.WriteThrough);
                fs.Position = fs.Length;
            }
            else
            {
                //we got open file stream, checking if it is of correct time, otherwise creating new file

                if (currentBackup != bupTime)
                {
                    
                    FSR.NET_Flush(fs);

                    fs.Dispose();
                    currentBackup = bupTime;
                    string bupFileName = String.Format("dbreeze_ibp_{0}.ibp", bupTime);
                    string fullBackupFileName = Path.Combine(_activeFolder, bupFileName);
                    //fs = new FileStream(fullBackupFileName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _bufferSize, FileOptions.WriteThrough);
                    fs = new FileStream(fullBackupFileName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _bufferSize, FileOptions.WriteThrough);
                    fs.Position = fs.Length;
                }
            }

            //return fs;
        }

        //private void DateTimeFileNameTests()
        //{
        //    int _IncrementalBackupFileIntervalMin = 30;

        //    DateTime dtBase = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);
           
        //    DateTime now = DateTime.UtcNow;

        //    //WinterTime
        //    // now = new DateTime(2012, 10, 27, 22, 0, 0, DateTimeKind.Utc);
        //    //SummerTime
        //    now = new DateTime(2012, 3, 24, 22, 0, 0, DateTimeKind.Utc);

        //    DateTime xnow = new DateTime();
        //    //test
        //    for (int i = 0; i < 20; i++)
        //    {
        //        xnow = now.AddHours(i).AddMinutes(15);
                
        //        TimeSpan ts = xnow.Subtract(dtBase);

        //        uint jj = (uint)(ts.TotalMinutes / (double)_IncrementalBackupFileIntervalMin);

        //        DateTime ndt = dtBase.AddMinutes(jj * _IncrementalBackupFileIntervalMin);

        //        Console.WriteLine("h: {0}; xnow: {1}; xnowloc: {2}; ndt: {3}", i, xnow.ToString("dd.MM.yyyy HH:mm:ss"),
        //            xnow.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"),
        //            ndt.ToString("dd.MM.yyyy HH:mm:ss")
        //            );
        //    }


        //    return;
        //}


       

    }
}
