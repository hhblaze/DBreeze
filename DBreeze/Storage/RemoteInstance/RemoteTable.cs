/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.IO;


namespace DBreeze.Storage.RemoteInstance
{
    /// <summary>
    /// Represents one table, is managed by RemoteTablesHandler, server data, rollback and rollback helper files.
    /// </summary>
    internal class RemoteTable:IDisposable
    {
        ulong tableId = 0;
        readonly object lock_fs = new object();

        FileStream _fsData = null;
#if DBREEZE_REMOTE_RECOVERY
        // All clients share this exclusive file under lock_fs. A failed write
        // or a new handle forces the next read to obtain the length again.
        long _dataReadLength = -1;
#endif
        FileStream _fsRollback = null;
        FileStream _fsRollbackHelper = null;

        int _fileStreamBufferSize = 8192;
        public string _fileName = String.Empty;
        byte ProtocolVersion = 1;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="_fileName"></param>
        /// <param name="tableId"></param>
        public RemoteTable(string _fileName, ulong tableId)
            : this(_fileName, tableId, true) { }

        internal RemoteTable(string _fileName, ulong tableId, bool createDirectory)
        {
            this._fileName = _fileName;
            this.tableId = tableId;

            string directory = Path.GetDirectoryName(_fileName);
            if (createDirectory && !String.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
        }

        /// <summary>
        /// OpenRemoteTable
        /// </summary>
        /// <returns></returns>
        public byte[] OpenRemoteTable()
        {
            return OpenRemoteTableCore(0);
        }

        internal long OpenedDataLength()
        {
            lock (lock_fs)
                return _fsData.Length;
        }

        internal byte[] OpenRemoteTableCore(int requiredRootSize)
        {
            lock (lock_fs)
            {
                if (_fsData == null)
                    _fsData = new FileStream(_fileName, requiredRootSize == 0 ? FileMode.OpenOrCreate : FileMode.Open,
                        FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);
                if (requiredRootSize > 0 && _fsData.Length < requiredRootSize)
                    throw new InvalidDataException("Remote journal participant has an incomplete root.");
                if (_fsRollback == null)
                    this._fsRollback = new FileStream(this._fileName + ".rol", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);
                if (_fsRollbackHelper == null)
                    this._fsRollbackHelper = new FileStream(this._fileName + ".rhp", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);

                byte[] protocol = new byte[33];
                protocol[0] = ProtocolVersion;
                Buffer.BlockCopy(BitConverter.GetBytes(tableId), 0, protocol, 1, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(_fsData.Length), 0, protocol, 9, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(_fsRollback.Length), 0, protocol, 17, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(_fsRollbackHelper.Length), 0, protocol, 25, 8);
                return protocol;
            }
        }

        /// <summary>
        /// Dispose
        /// </summary>
        public void Dispose()
        {
            lock (lock_fs)
            {
                CloseFiles();
            }
        }

        /// <summary>
        /// CloseRemoteTable
        /// </summary>
        public byte[] CloseRemoteTable()
        {
            lock (lock_fs)
            {
                CloseFiles();
            }

            return new byte[] { ProtocolVersion };
        }

        /// <summary>
        /// DeleteRemoteTable
        /// </summary>
        /// <returns></returns>
        public byte[] DeleteRemoteTable()
        {
            lock (lock_fs)
            {
                CloseFiles();

                File.Delete(this._fileName);
                File.Delete(this._fileName + ".rol");
                File.Delete(this._fileName + ".rhp");
            }

            return new byte[] { ProtocolVersion };
        }

        /// <summary>
        /// DataFileWrite
        /// </summary>
        /// <param name="position"></param>
        /// <param name="withFlush"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        public byte[] DataFileWrite(long position, bool withFlush, byte[] data, int offset, int count)
        {
            lock (lock_fs)
            {
#if DBREEZE_REMOTE_RECOVERY
                _dataReadLength = -1;
#endif
                _fsData.Position = position;
                _fsData.Write(data, offset, count);
                DurabilityTestHooks.Hit("remote.data.written");

                if (withFlush)
                {
                    FSR.NET_Flush(_fsData);
                    DurabilityTestHooks.Hit("remote.data.flushed");
                }

                return CreateLengthResponse(_fsData.Length);
            }            
        }

        /// <summary>
        /// RollbackFileWrite
        /// </summary>
        /// <param name="position"></param>
        /// <param name="withFlush"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        public byte[] RollbackFileWrite(long position, bool withFlush, byte[] data, int offset, int count)
        {
            lock (lock_fs)
            {
                _fsRollback.Position = position;
                _fsRollback.Write(data, offset, count);
                DurabilityTestHooks.Hit("remote.rollback.written");

                if (withFlush)
                {
                    FSR.NET_Flush(_fsRollback);
                    DurabilityTestHooks.Hit("remote.rollback.flushed");
                }

                return CreateLengthResponse(_fsRollback.Length);
            }
        }


        /// <summary>
        /// RollbackFileWrite
        /// </summary>
        /// <param name="position"></param>
        /// <param name="withFlush"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        public byte[] RollbackHelperFileWrite(long position, bool withFlush, byte[] data, int offset, int count)
        {
            lock (lock_fs)
            {
                _fsRollbackHelper.Position = position;
                _fsRollbackHelper.Write(data, offset, count);
                DurabilityTestHooks.Hit("remote.rollback-helper.written");

                if (withFlush)
                {
                    FSR.NET_Flush(_fsRollbackHelper);
                    DurabilityTestHooks.Hit("remote.rollback-helper.flushed");
                }

                return CreateLengthResponse(_fsRollbackHelper.Length);
            }
        }

        /// <summary>
        /// DataFileRead
        /// </summary>
        /// <param name="position"></param>
        /// <returns></returns>
        public byte[] DataFileRead(long position, int count)
        {
            lock (lock_fs)
            {
#if DBREEZE_REMOTE_RECOVERY
                if (_dataReadLength < 0)
                    _dataReadLength = _fsData.Length;
                return Read(_fsData, _dataReadLength, position, count);
#else
                return Read(_fsData, _fsData.Length, position, count);
#endif
            }
        }

        /// <summary>
        /// RollbackFileRead
        /// </summary>
        /// <param name="position"></param>
        /// <returns></returns>
        public byte[] RollbackFileRead(long position, int count)
        {
            lock (lock_fs)
            {
                return Read(_fsRollback, _fsRollback.Length, position, count);
            }
        }

        /// <summary>
        /// RollbackHelperFileRead
        /// </summary>
        /// <param name="position"></param>
        /// <returns></returns>
        public byte[] RollbackHelperFileRead(long position, int count)
        {
            lock (lock_fs)
            {
                return Read(_fsRollbackHelper, _fsRollbackHelper.Length, position, count);
            }
        }

        /// <summary>
        /// DataFileFlush
        /// </summary>
        /// <returns></returns>
        public byte[] DataFileFlush()
        {
            lock (lock_fs)
            {
                FSR.NET_Flush(_fsData);                
            }

            return new byte[] { ProtocolVersion };
        }

        /// <summary>
        /// RollbackFileFlush
        /// </summary>
        /// <returns></returns>
        public byte[] RollbackFileFlush()
        {
            lock (lock_fs)
            {
                FSR.NET_Flush(_fsRollback);                
            }

            return new byte[] { ProtocolVersion };
        }

        /// <summary>
        /// RollbackFileRecreate
        /// </summary>
        /// <returns></returns>
        public byte[] RollbackFileRecreate()
        {
            lock (lock_fs)
            {
                this._fsRollback.Dispose();
                File.Delete(this._fileName + ".rol");
                this._fsRollback = new FileStream(this._fileName + ".rol", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, _fileStreamBufferSize, FileOptions.WriteThrough);
            }
            return new byte[] { ProtocolVersion };
        }

        private void CloseFiles()
        {
            if (_fsData != null)
            {
#if DBREEZE_REMOTE_RECOVERY
                _dataReadLength = -1;
#endif
                _fsData.Dispose();
                _fsData = null;
            }
            if (_fsRollback != null)
            {
                _fsRollback.Dispose();
                _fsRollback = null;
            }
            if (_fsRollbackHelper != null)
            {
                _fsRollbackHelper.Dispose();
                _fsRollbackHelper = null;
            }
        }

        private byte[] CreateLengthResponse(long length)
        {
            byte[] response = new byte[9];
            response[0] = ProtocolVersion;
            Buffer.BlockCopy(BitConverter.GetBytes(length), 0, response, 1, 8);
            return response;
        }

        private byte[] Read(FileStream stream, long length, long position, int count)
        {
            long available = position < length ? length - position : 0;
            int payloadLength = available < count ? (int)available : count;
            byte[] response = new byte[payloadLength + 1];
            response[0] = ProtocolVersion;
            if (payloadLength == 0)
                return response;

            stream.Position = position;
            int offset = 1;
            int remaining = payloadLength;
            while (remaining > 0)
            {
                int read = stream.Read(response, offset, remaining);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of remote table file.");
                offset += read;
                remaining -= read;
            }
            return response;
        }


       
    }//eoc
}
