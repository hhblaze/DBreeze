/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Utils;
using DBreeze.Storage;
using DBreeze.Exceptions;

namespace DBreeze.LianaTrie
{   
    public class LTrieRow
    {
         LTrieRootNode _root = null;

        public LTrieRootNode Root
        {
            get
            {
                //Checking if current instance of an object still represents the same table, cause table could be changed after table.RestoreFile or Table.Recreation    
                //Master, Nested tables are covered, DataBlocks are not covered. To get DataBlock is enough only pointer. But may be there is not so much sense
                //to operate with pure pointers, if table can be compacted or recreated, at least at some places.
                if (TableFixTime != _root.Tree.Storage.StorageFixTime)
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TABLE_WAS_CHANGED_LINKS_ARE_NOT_ACTUAL, new Exception());

                return _root;
            }
        }

        /// <summary>
        /// Represents pointer to the value in physical file, remember for READ must come via sync-cache
        /// -1 if not defined
        /// </summary>
        public long ValueStartPointer = -1;
        /// <summary>
        /// If ValueStartPointer == -1, has no meaning
        /// </summary>
        public uint ValueFullLength = 0;
        internal bool ValueIsNull;
        internal long CommittedValueEpoch;
        // A point lookup knows its key. A direct link also needs an exact payload
        // length check. Iterators keep the default directional read-ahead path.
        internal enum ValueReadKind : byte { Default, CommittedPoint, Direct, BorrowedTerminal, ShortIterator }
        internal ValueReadKind ReadKind;
        internal bool PreferCommittedPointRead => ReadKind == ValueReadKind.CommittedPoint;

        DateTime TableFixTime => _root.StorageIncarnation;

        internal byte[] RecordPointer => _linkToValue is ExposedLink link ? link.Bytes : (byte[])_linkToValue;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal void EnsureStorageIncarnation(DateTime current)
        {
            if (TableFixTime != current)
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TABLE_WAS_CHANGED_LINKS_ARE_NOT_ACTUAL, new Exception());
        }

        public LTrieRow(LTrieRootNode root)
        {
            _root = root;

            this._linkToValue = root.EmptyPointer;

        }
        /// <summary>
        /// Default is null
        /// </summary>
        //public byte[] Key { get; set; }
        public byte[] Key = null;

        public bool ValueIsReadOut = false;
        public byte[] Value = null;

        ///// <summary>
        ///// Default is null
        ///// </summary>
        //public byte[] Value { get; set; }

        // Ordinary lookups keep only the byte array. Once it is shared with the
        // caller, retain its numeric address to detect later in-place edits.
        private object _linkToValue;

        private sealed class ExposedLink
        {
            internal byte[] Bytes;
            internal ulong Address;
        }

        // Lookups and iterators may already have populated the value or its header.
        internal void InitializeLink(byte[] pointer)
        {
            _linkToValue = pointer;
            _exists = pointer.AsSpan().ContainsAnyExcept((byte)0);
        }

        // A lazy writer follows the live node until the first read of its link
        // or value. A branch switch can leave it on the previous node instead.
        internal void InitializeTerminalLink(byte[] pointer, bool lazyWriter)
        {
            InitializeLink(lazyWriter ? pointer : (byte[])pointer.Clone());
            if (lazyWriter)
                ReadKind = ValueReadKind.BorrowedTerminal;
        }

        internal static ulong DecodeAddress(byte[] pointer)
        {
            ReadOnlySpan<byte> address = pointer.AsSpan().TrimStart((byte)0);
            if (address.IsEmpty || address.Length > sizeof(long) ||
                (address.Length == sizeof(long) && address[0] >= 0x80))
                return 0;
            return CommittedReadNode.ReadPointer(pointer, pointer.Length - address.Length, address.Length);
        }

        private void ResetValue(ulong address)
        {
            _exists = address != 0;
            Value = null;
            ValueIsReadOut = false;
            ValueStartPointer = -1;
            ValueFullLength = 0;
            ValueIsNull = false;
            CommittedValueEpoch = 0;
            if (ReadKind != ValueReadKind.Direct)
                ReadKind = ValueReadKind.Default;
        }

        private void RefreshLink(bool captureTerminal = true)
        {
            if (ReadKind == ValueReadKind.BorrowedTerminal)
            {
                var pointer = (byte[])_linkToValue;
                if (captureTerminal)
                {
                    pointer = (byte[])pointer.Clone();
                    _linkToValue = pointer;
                    ReadKind = ValueReadKind.Default;
                }
                _exists = pointer.AsSpan().ContainsAnyExcept((byte)0);
            }
            else if (_linkToValue is ExposedLink link)
            {
                ulong current = DecodeAddress(link.Bytes);
                if (link.Address != current)
                {
                    link.Address = current;
                    ResetValue(current);
                }
            }
        }

        internal bool HasLoadedValue
        {
            get
            {
                if (ValueIsReadOut)
                    RefreshLink();
                return ValueIsReadOut;
            }
        }

        // Internal readers need the same lifetime and mutation checks as the
        // public getter, but do not expose an array to the caller.
        internal byte[] CheckedRecordPointer
        {
            get
            {
                EnsureStorageIncarnation(_root.Tree.Storage.StorageFixTime);
                RefreshLink();
                return RecordPointer;
            }
        }

        internal byte[] GetTypedLink()
        {
            byte[] pointer = CheckedRecordPointer;
            // A short pointer is copied by enlargement, so the caller cannot edit it.
            return pointer != null && pointer.Length >= 8 ? ExposeLink(pointer) : pointer.EnlargeByteArray_BigEndian(8);
        }

        private byte[] ExposeLink(byte[] pointer)
        {
            if (_linkToValue is ExposedLink)
                return pointer;
            if (ReferenceEquals(pointer, _root.EmptyPointer))
                pointer = new byte[pointer.Length];
            _linkToValue = new ExposedLink { Bytes = pointer, Address = DecodeAddress(pointer) };
            return pointer;
        }

        /// <summary>
        /// Physical value link. Assignment clears the cached value and its location,
        /// leaving Key unchanged. Null, zero and offsets outside positive Int64
        /// indicate a missing row. A nonzero address alone cannot prove record identity.
        /// The returned array is mutable. In-place changes are observed at the next
        /// link, existence or value read.
        /// </summary>
        public byte[] LinkToValue
        {
            get => ExposeLink(CheckedRecordPointer);
            set
            {
                ulong address = DecodeAddress(value);
                var link = _linkToValue as ExposedLink ?? new ExposedLink();
                link.Bytes = value;
                link.Address = address;
                _linkToValue = link;
                ResetValue(address);
            }
        }

        private bool _exists = false;
        /// <summary>
        /// Default is false
        /// </summary>
        public bool Exists
        {
            get
            {
                //Checking if table which we read now is the same which has generated this LTrieRow.
                //If not then in-between table recreate was executed or restore from other tables
                if (TableFixTime != _root.Tree.Storage.StorageFixTime)
                    throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.TABLE_WAS_CHANGED_LINKS_ARE_NOT_ACTUAL, new Exception());

                // Constructing a typed row reads Exists before the value is requested.
                RefreshLink(captureTerminal: false);
                return this._exists;
            }

        }

        /// <summary>
        /// Returns either value partially or null
        /// </summary>
        /// <param name="startIndex"></param>
        /// <param name="length"></param>
        /// <param name="useCache">if true, then only committed data will be shown</param>
        /// <returns></returns>
        public byte[] GetPartialValue(uint startIndex, uint length, bool useCache)
        {
            RefreshLink();
            if (ValueIsReadOut)
            {
                if (this.Value == null)
                    return null;

                if (this.Value.Length == 0 || length == 0)
                    return Array.Empty<byte>();

                if (startIndex > (uint)this.Value.Length)
                    return null;

                uint availableLength = (uint)this.Value.Length - startIndex;
                if (length > availableLength)
                    length = availableLength;

                if (length == 0)
                    return Array.Empty<byte>();

                byte[] result = GC.AllocateUninitializedArray<byte>((int)length);
                Buffer.BlockCopy(this.Value, (int)startIndex, result, 0, (int)length);
                return result;
            }

            if (useCache && _exists)
                return _root.Tree.Cache.ReadCommittedValue(this, startIndex, length);
            if (Exists)
            {
                if (ValueStartPointer >= 0 && ValueFullLength <= Int32.MaxValue)
                {
                    if (ValueIsNull)
                        return null;
                    if (ValueFullLength == 0 || length == 0)
                        return Array.Empty<byte>();
                    if (startIndex > ValueFullLength)
                        return null;

                    uint availableLength = ValueFullLength - startIndex;
                    if (length > availableLength)
                        length = availableLength;
                    if (length == 0)
                        return Array.Empty<byte>();

                    long valueOffset = checked(ValueStartPointer + startIndex);
                    return _root.Tree.Storage.Table_ReadRecordContinuation(useCache,
                        checked((long)RecordPointer.DynamicLength_To_UInt64_BigEndian()),
                        valueOffset, (int)length);
                }

                return this._root.Tree.Cache.ReadValuePartially(RecordPointer, startIndex, length, useCache, out ValueStartPointer, out ValueFullLength);
            }

            return null;
        }


        internal void EnsureCompleteValue(byte[] value)
        {
            if ((value?.Length ?? 0) != ValueFullLength)
                throw new InvalidOperationException("Truncated direct record value.");
        }

        private byte[] ReadDirectValue(bool useCache)
        {
            var storage = _root.DirectStorage;
            byte[] value;
            if (useCache)
                value = storage.ReadCommittedValue(this, point: true, full: true, 0, 0);
            else
            {
                EnsureStorageIncarnation(storage.StorageFixTime);
                using var reader = storage.BeginRecordRead(false);
                CommittedValueRead.Refresh(this, reader);
                value = ValueIsNull ? null : ValueFullLength == 0 ? Array.Empty<byte>() :
                    reader.Read(ValueStartPointer, (int)ValueFullLength);
            }
            EnsureCompleteValue(value);
            return value;
        }

        /// <summary>
        /// Returns either value as byte array or null if value doesn't exist
        /// </summary>
        /// <param name="useCache">if true, then only committed data will be shown</param>
        /// <returns></returns>
        public byte[] GetFullValue(bool useCache)
        {
            RefreshLink();
            if (ValueIsReadOut)
            {
                return this.Value;
            }

            if (ReadKind == ValueReadKind.Direct && _exists)
                return ReadDirectValue(useCache);
            if (useCache && _exists)
                return _root.Tree.Cache.ReadCommittedFullValue(this);
            if (Exists)
            {
                if (ValueStartPointer >= 0 && ValueFullLength <= Int32.MaxValue)
                {
                    if (ValueIsNull)
                        return null;
                    if (ValueFullLength == 0)
                        return Array.Empty<byte>();

                    // A clean writer may use the mapped file, but must keep the original
                    // offset and length. A later draft must still overlay the file.
                    if (PreferCommittedPointRead && !_root.Tree.TableIsModified &&
                        _root.Tree.Storage is StorageLayer { IsLocalDisk: true } disk)
                        return disk.ReadCommittedPointProbe(ValueStartPointer, (int)ValueFullLength, out _);
                    return _root.Tree.Storage.Table_ReadRecordContinuation(useCache,
                        checked((long)RecordPointer.DynamicLength_To_UInt64_BigEndian()),
                        ValueStartPointer, checked((int)ValueFullLength));
                }

                return this._root.Tree.Cache.ReadValueCore(RecordPointer, useCache, ReadKind == ValueReadKind.ShortIterator,
                    out ValueStartPointer, out ValueFullLength);
            }
            
            return null;
        }

        ///// <summary>
        ///// For internal usage. insert using the same root.
        ///// Returns link to the full-value (incl key+prot)
        ///// </summary>
        ///// <param name="key"></param>
        ///// <param name="value"></param>
        ///// <param name="startIndex"></param>
        ///// <returns></returns>
        //internal byte[] InsertPart(byte[] key, byte[] value, uint startIndex)
        //{
        //    return this._root.AddKeyPartially(ref key, ref value, startIndex);
        //}
    }
}
