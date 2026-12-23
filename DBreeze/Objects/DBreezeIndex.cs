/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DBreeze.Utils;
using DBreeze.DataTypes;

namespace DBreeze.Objects
{   
    /// <summary>
    /// Concept of the objects storage (read docu from 20170321)
    /// </summary>
    public class DBreezeIndex
    {
        internal List<byte[]> bts = new List<byte[]>();
        /// <summary>
        /// Must be unique for every index, will be used for searches
        /// </summary>
        internal byte IndexNumber = 1;
        /// <summary>
        /// Only for not primary index
        /// </summary>
        public bool AddPrimaryToTheEnd { get; set; }
        /// <summary>
        /// Set a flag that this index is a primary key
        /// </summary>
        public bool PrimaryIndex { get; set; }

#if !DBREEZE_OBJECT_INDEX
        internal byte[] IndexFull = null;
        internal byte[] IndexNoPrefix = null;
#endif

        /// <summary>
        /// 
        /// </summary>
        /// <param name="indexNumber">Must be unique for every index, will be used for searches</param>
        /// <param name="props">chain of data types forming byte[] index. if null is supplied existing index entry will be removed</param>
        public DBreezeIndex(byte indexNumber, params object[] props)
        {  
            AddPrimaryToTheEnd = true;
            PrimaryIndex = false;
            
#if DBREEZE_OBJECT_INDEX
            if (indexNumber == 0)
#else
            if (IndexNumber == 0)
#endif
                throw new Exception("DBreezeIndex: zero as index number is not allowed!");

            //if(props.Count() == 0)
            //    throw new Exception($"DBreeze.Transaction.InsertObject: index { indexNumber } is incorrectly defined");

            IndexNumber = indexNumber;

            if (props != null)
            {
                foreach (var prop in props)
                {
                    if (prop == null)
                    {
                        AddPrimaryToTheEnd = false;
                        bts.Clear();
                        break;
                    }

                    //throw new Exception($"DBreeze.Transaction.InsertObject: index { indexNumber } is incorrectly defined");

                    bts.Add(DataTypesConvertor.ConvertValue(prop, prop.GetType()));
                }
            }
            else
            {
                AddPrimaryToTheEnd = false;
            }
        }

#if DBREEZE_OBJECT_INDEX
        // Construct a fresh key for this operation. Components can be shared by
        // repeated inserts and must never acquire a second primary suffix.
        internal byte[] FormIndex(byte[] primaryKey)
        {
            if (bts.Count == 0) return null;
            int suffix = primaryKey == null ? 0 : primaryKey.Length - 1;
            long length = 1L + suffix;
            foreach (var part in bts) length += part?.Length ?? 0;
            if (length > ushort.MaxValue)
                throw DBreeze.Exceptions.DBreezeException.Throw(DBreeze.Exceptions.DBreezeException.eDBreezeExceptions.KEY_IS_TOO_LONG);

            var key = GC.AllocateUninitializedArray<byte>((int)length);
            key[0] = IndexNumber;
            int offset = 1;
            foreach (var part in bts)
            {
                if (part == null) continue;
                part.CopyTo(key.AsSpan(offset));
                offset += part.Length;
            }
            if (suffix != 0) primaryKey.AsSpan(1).CopyTo(key.AsSpan(offset));
            return key;
        }
#else
        /// <summary>
        /// 
        /// </summary>
        /// <param name="primaryIdx"></param>
        /// <returns></returns>
        internal void FormIndex(byte[] primaryIdx)
        {
            if (bts.Count == 0) //Support of nullable index (must be removed if exists)
                return;
            
            if (!PrimaryIndex && AddPrimaryToTheEnd && primaryIdx != null)
                bts.Add(primaryIdx);

            IndexNoPrefix = bts.Concat();
            IndexFull = new byte[] { IndexNumber }.ConcatMany(bts);
            
        }
#endif
    }

}
