using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;


namespace DBreeze.Utils
{
    public static partial class Biser
    {
        /// <summary>
        /// Biser.Decoder
        /// </summary>
        public class Decoder
        {
#if DBREEZE_BISER_CURSOR
            private BiserBinaryCursor cursor;

            /// <summary>Reads Biser fields from the supplied byte array.</summary>
            public Decoder(byte[] encoded)
            {
                cursor = new BiserBinaryCursor(encoded);
            }

            private bool GetDigit(out ulong value) => cursor.TryReadDigit(out value);

            // The common dense adjacency list has no per-element callback.
            // Read the same bounded collection and signed values as GetCollection.
            internal List<int> GetIntList()
            {
                if (CheckNull()) return null;
                if (!cursor.TryOpenCollection(true, out var resume)) return new List<int>();
                try
                {
                    var items = new List<int>(Math.Min(32, cursor.Remaining));
                    while (cursor.Remaining != 0) items.Add(GetInt());
                    return items;
                }
                finally { cursor = resume; }
            }

            private bool MissingOrNull()
            {
                if (!GetDigit(out ulong marker) || marker == 1) return true;
                if (marker != 0 || cursor.Remaining == 0)
                    throw new FormatException("Invalid or incomplete nullable Biser field.");
                return false;
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            private void CheckProgress(int before)
            {
                if (cursor.Remaining >= before)
                    throw new InvalidOperationException("The Biser collection reader must consume an element.");
            }

#else
            internal byte[] encoded = null;

            /// <summary>
            /// Quantity of bytes needed to form latest varint
            /// </summary>
            internal byte qb = 0;

            //MemoryStream ms = null;
            internal int encPos = -1;

            /// <summary>
            /// 
            /// </summary>
            /// <param name="encoded"></param>
            public Decoder(byte[] encoded)
            {

                this.encoded = encoded;
                if (encoded == null || encoded.Length == 0)
                    return;

            }


            //ulong GetDigit() //Gets next digit from the byte[] stream, this function works only from root decoder
            //{
            //    int shift = 0;
            //    ulong result = 0;
            //    ulong byteValue = 0;
            //    qb = 0;

            //    while (true)
            //    {

            //        if (coldeepcnt > 0 && !coldeep[coldeepcnt-1].collectionIsFinished && coldeep[coldeepcnt-1].collectionShiftToPass < coldeep[coldeepcnt-1].collectionShift)
            //        {                  
            //            byteValue = coldeep[coldeepcnt-1].collectionBuffer[coldeep[coldeepcnt-1].collectionShiftToPass++];
            //        }
            //        else
            //        {
            //            encPos++;
            //            byteValue = (ulong)encoded[encPos]; //Automatically will throw exception in case if index is out of range   
            //        }

            //        result |= (byteValue & 0x7f) << shift;
            //        qb++;
            //        if ((byteValue & 0x80) != 0x80)
            //            return result;

            //        shift += 7;
            //    }
            //}

            bool GetDigit(out ulong result) //Gets next digit from the byte[] stream, this function works only from root decoder
            {
                int shift = 0;
                //ulong result = 0;
                result = 0;
                ulong byteValue = 0;
                qb = 0;

                while (true)
                {

                    if (coldeepcnt > 0 && !coldeep[coldeepcnt - 1].collectionIsFinished && coldeep[coldeepcnt - 1].collectionShiftToPass < coldeep[coldeepcnt - 1].collectionShift)
                    {
                        byteValue = coldeep[coldeepcnt - 1].collectionBuffer[coldeep[coldeepcnt - 1].collectionShiftToPass++];
                    }
                    else
                    {
                        encPos++;

                        if (encPos >= encoded.Length) //enhancing property
                            return false;

                        byteValue = (ulong)encoded[encPos]; //Automatically will throw exception in case if index is out of range   
                    }

                    result |= (byteValue & 0x7f) << shift;
                    qb++;
                    if ((byteValue & 0x80) != 0x80)
                    {
                        return true;
                        //return result;
                    }

                    shift += 7;
                }
            }



            byte[] Read(int length)
            {
                this.encPos++;

                if (encPos >= this.encoded.Length)
                    return null;

                byte[] bt = new byte[length];
                Buffer.BlockCopy(this.encoded, this.encPos, bt, 0, length);
                this.encPos += length - 1;
                return bt;
            }

#endif
            /// <summary>
            /// Is used for checking next collection on null, before getting one of the itterators.
            /// </summary>
            /// <returns>true if null</returns>
            public bool CheckNull()
            {
                if (!this.GetDigit(out var dig))
                    return true;
                return !(dig == 0);
                //return !(this.GetDigit() == 0);
            }

            /// <summary>
            /// Universal, but a bit slower (because of the yield returns) than those ones with IDictionary or IList
            /// </summary>
            /// <param name="isNullChecked"></param>
            /// <returns></returns>
            public IEnumerable<Decoder> GetCollection(bool isNullChecked = false)
            {
#if DBREEZE_BISER_CURSOR
                if (!cursor.TryOpenCollection(isNullChecked, out var resume)) yield break;
                try
                {
                    while (cursor.Remaining != 0)
                    {
                        int before = cursor.Remaining;
                        yield return this;
                        CheckProgress(before);
                    }
                }
                finally
                {
                    cursor = resume;
                }
#else

                ulong prot = 0;
                if (!isNullChecked)
                {
                    if (!this.GetDigit(out prot))
                        prot = 1;

                    //prot = this.GetDigit();
                }

                if (prot == 0)
                {
                    if (this.GetDigit(out prot))
                    {
                        int collectionLength = (int)prot;
                        //int collectionLength = (int)this.GetDigit();

                        if (collectionLength > 0) //JS not noted change
                        {
                            coldeepcnt++;

                            int cp = this.encPos;

                            ch cdi = null;
                            if (coldeep.Count < coldeepcnt)
                            {
                                cdi = new ch();
                                coldeep.Add(cdi);
                            }
                            else
                                cdi = coldeep[coldeepcnt - 1];

                            if (this.qb > 1)
                            {
                                cdi.collectionShiftToPass = 0;
                                cdi.collectionShift = this.qb - 1;
                                this.encPos = cp + collectionLength - cdi.collectionShift; //JS not noted change
                                cdi.collectionBuffer = Read(cdi.collectionShift);
                                this.encPos = cp;
                            }
                            else
                            {
                                cdi.collectionShift = 0;
                                cdi.collectionShiftToPass = 0;
                            }


                            cdi.collectionIsFinished = false;

                            while (!cdi.collectionIsFinished)
                            {

                                yield return this;

                                if ((this.encPos - (cp - cdi.collectionShift)) == collectionLength)
                                {
                                    cdi.collectionIsFinished = true;
                                    if (cdi.collectionShift > 0)
                                        this.encPos += cdi.collectionShift;

                                    coldeepcnt--;
                                    break;
                                }
                            }
                        }
                    }

                }


#endif
            } //eof

            /// <summary>
            /// 
            /// </summary>
            /// <typeparam name="K"></typeparam>
            /// <param name="fk"></param>
            /// <param name="lst"></param>
            /// <param name="isNullChecked"></param>
            public void GetCollection<K>(Func<K> fk, IList<K> lst, bool isNullChecked = false)
            {
                GetCollection(fk, fk, null, lst, null, isNullChecked);
            }

            public void GetCollection<K>(Func<K> fk, ISet<K> set, bool isNullChecked = false)
            {
                GetCollection(fk, fk, null, null, set, isNullChecked);
            }

#if NET35
            public interface ISet<T> : IEnumerable<T>
            {               
                bool Add(T item);
            }
#endif

            /// <summary>
            /// 
            /// </summary>
            /// <typeparam name="K"></typeparam>
            /// <typeparam name="V"></typeparam>
            /// <param name="fk"></param>
            /// <param name="fv"></param>
            /// <param name="dict"></param>
            /// <param name="isNullChecked"></param>
            public void GetCollection<K, V>(Func<K> fk, Func<V> fv, IDictionary<K, V> dict, bool isNullChecked = false)
            {
                GetCollection(fk, fv, dict, null, null, isNullChecked);
            }

#if !DBREEZE_BISER_CURSOR
            List<ch> coldeep = new List<ch>();
            int coldeepcnt = 0;

            class ch
            {
                public int collectionShift = 0;
                public int collectionShiftToPass = 0;
                public byte[] collectionBuffer = new byte[3];
                public bool collectionIsFinished = true;
            }

#endif
            void GetCollection<K, V>(Func<K> fk, Func<V> fv, IDictionary<K, V> dict, IList<K> lst, ISet<K> set, bool isNullChecked = false)
            {
#if DBREEZE_BISER_CURSOR
                if (!cursor.TryOpenCollection(isNullChecked, out var resume)) return;
                try
                {
                    while (cursor.Remaining != 0)
                    {
                        int before = cursor.Remaining;
                        K key = fk();
                        V value = dict == null ? default : fv();
                        CheckProgress(before);
                        if (dict != null) dict.Add(key, value);
                        else if (lst != null) lst.Add(key);
                        else set.Add(key);
                    }
                }
                finally
                {
                    cursor = resume;
                }
#else

                ulong prot = 0;
                if (!isNullChecked)
                {
                    if (!this.GetDigit(out prot))
                        prot = 1;

                    //prot = this.GetDigit();
                }

                if (prot == 0)
                {

                    if (this.GetDigit(out prot))
                    {
                        int collectionLength = (int)prot;
                        //int collectionLength = (int)this.GetDigit();

                        if (collectionLength == 0) //JS not noted change
                        {
                            return;
                        }

                        coldeepcnt++;

                        int cp = this.encPos;

                        ch cdi = null;
                        if (coldeep.Count < coldeepcnt)
                        {
                            cdi = new ch();
                            coldeep.Add(cdi);
                        }
                        else
                            cdi = coldeep[coldeepcnt - 1];

                        if (this.qb > 1)
                        {
                            cdi.collectionShiftToPass = 0;
                            cdi.collectionShift = this.qb - 1;
                            this.encPos = cp + collectionLength - cdi.collectionShift; //JS not noted change
                            cdi.collectionBuffer = Read(cdi.collectionShift);
                            this.encPos = cp;
                            //collectionPos += collectionShift;
                        }
                        else
                        {
                            cdi.collectionShift = 0;
                            cdi.collectionShiftToPass = 0;
                        }


                        cdi.collectionIsFinished = false;

                        while (true)
                        {
                            if (dict == null)
                            {
                                if (lst == null)
                                    set.Add(fk());
                                else
                                    lst.Add(fk());
                            }
                            else
                                dict.Add(fk(), fv());


                            if ((this.encPos - (cp - cdi.collectionShift)) == collectionLength)
                            {
                                cdi.collectionIsFinished = true;
                                if (cdi.collectionShift > 0)
                                    this.encPos += cdi.collectionShift;

                                coldeepcnt--;

                                break;
                            }
                        }
                    }


                }


#endif
            } //eof


            public DateTime GetDateTime()
            {
                if (!this.GetDigit(out var dgt))
                    return default(DateTime);

                return new DateTime(Biser.DecodeZigZag(dgt));
            }

            public DateTime? GetDateTime_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetDateTime();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetDateTime();
#endif
            }


            public long GetLong()
            {
                if (!this.GetDigit(out var dgt))
                    return default(long);

                return Biser.DecodeZigZag(dgt);
            }

            public long? GetLong_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetLong();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetLong();

#endif
            }

            public ulong GetULong()
            {
                if (!this.GetDigit(out var dgt))
                    return default(ulong);

                return dgt;
            }

            public ulong? GetULong_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetULong();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetULong();
#endif
            }

            public int GetInt()
            {
                if (!this.GetDigit(out var dgt))
                    return default(int);

                return (int)Biser.DecodeZigZag(dgt);
            }

            public int? GetInt_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetInt();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetInt();
#endif
            }

            public uint GetUInt()
            {
                if (!this.GetDigit(out var dgt))
                    return default(uint);

                return (uint)dgt;
            }

            public uint? GetUInt_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetUInt();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetUInt();
#endif
            }

            public short GetShort()
            {
                if (!this.GetDigit(out var dgt))
                    return default(short);

                return (short)Biser.DecodeZigZag(dgt);
            }

            public short? GetShort_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetShort();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetShort();
#endif
            }

            public ushort GetUShort()
            {
#if DBREEZE_BISER_CURSOR
                int before = cursor.Remaining;
                if (!GetDigit(out ulong value)) return 0;
                if (value > ushort.MaxValue || before - cursor.Remaining > 3)
                    throw new FormatException("Biser varint exceeds UInt16.");
                return (ushort)value;
#elif DBREEZE_BISER_UNSIGNED
                if (!GetDigit(out var value))
                {
                    if (qb == 0) return default;
                    throw new FormatException("Incomplete Biser UInt16.");
                }
                // Encoder.Add(ushort) writes an unsigned varint. ZigZag is only for short.
                if (value > ushort.MaxValue || qb > 3)
                    throw new FormatException("Biser varint exceeds UInt16.");
                return (ushort)value;
#else
                if (!this.GetDigit(out var dgt))
                    return default(ushort);

                return (ushort)Biser.DecodeZigZag(dgt);
#endif
            }

            public ushort? GetUShort_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetUShort();
#elif DBREEZE_BISER_UNSIGNED
                if (!GetDigit(out var marker))
                {
                    if (qb == 0) return null;
                    throw new FormatException("Incomplete Biser UInt16 marker.");
                }
                if (marker == 1) return null;
                if (marker != 0)
                    throw new FormatException("Invalid Biser UInt16 marker.");
                ushort value = GetUShort();
                if (qb == 0) throw new FormatException("Missing Biser UInt16 value.");
                return value;
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetUShort();
#endif
            }

            public bool GetBool()
            {
#if DBREEZE_BISER_CURSOR
                return cursor.TryRead(out byte value) && value == 1;
#else
                var bt = Read(1);
                if (bt == null)
                    return default(bool);
                return bt[0] == 1;
                //return Read(1)[0] == 1;
#endif
            }

            public bool? GetBool_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetBool();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;

                return GetBool();
#endif
            }

            public sbyte GetSByte()
            {
#if DBREEZE_BISER_CURSOR
                return cursor.TryRead(out byte value) ? (sbyte)value : (sbyte)0;
#else
                var bt = Read(1);
                if (bt == null)
                    return default(sbyte);
                return (sbyte)bt[0];

                //return (sbyte)Read(1)[0];
#endif
            }

            public sbyte? GetSByte_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetSByte();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetSByte();
#endif
            }

            public byte GetByte()
            {
#if DBREEZE_BISER_CURSOR
                return cursor.TryRead(out byte value) ? value : (byte)0;
#else
                var bt = Read(1);
                if (bt == null)
                    return default(byte);
                return bt[0];

                //return Read(1)[0];
#endif
            }

            public byte? GetByte_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetByte();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetByte();
#endif
            }

            public float GetFloat()
            {
                if (!this.GetDigit(out var dgt))
                    return default(float);

                var subRet = dgt;
                var ret = BitConverter.ToSingle(BitConverter.GetBytes(subRet), 0);
                return ret;
            }

            public float? GetFloat_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetFloat();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetFloat();
#endif
            }

            public double GetDouble()
            {
                if (!this.GetDigit(out var dgt))
                    return default(double);

                var subRet = dgt;
                var ret = BitConverter.ToDouble(BitConverter.GetBytes(subRet), 0);
                return ret;
            }

            public double? GetDouble_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetDouble();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetDouble();

#endif
            }

            public decimal GetDecimal()
            {
#if DBREEZE_BISER_CURSOR
                if (!GetDigit(out ulong word)) return default;
                Span<int> bits = stackalloc int[4];
                bits[0] = (int)Biser.DecodeZigZag(word);
                for (int i = 1; i < bits.Length; i++)
                {
                    if (!GetDigit(out word)) throw new FormatException("Incomplete Biser decimal.");
                    bits[i] = (int)Biser.DecodeZigZag(word);
                }
                return new decimal(bits);
#else
                if (!this.GetDigit(out var dgt))
                    return default(decimal);

                int[] bits = new int[4];
                bits[0] = (int)Biser.DecodeZigZag(dgt);
                this.GetDigit(out dgt);
                bits[1] = (int)Biser.DecodeZigZag(dgt);
                this.GetDigit(out dgt);
                bits[2] = (int)Biser.DecodeZigZag(dgt);
                this.GetDigit(out dgt);
                bits[3] = (int)Biser.DecodeZigZag(dgt);
                return new decimal(bits);
#endif
            }

            public decimal? GetDecimal_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetDecimal();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetDecimal();
#endif
            }

            public char GetChar()
            {
                return GetString().ToCharArray()[0];
            }

            public char? GetChar_NULL()
            {
#if DBREEZE_BISER_CURSOR
                return MissingOrNull() ? null : GetChar();
#else
                if (!this.GetDigit(out var dgt))
                    return null;

                if (dgt == 1)
                    return null;
                return GetChar();

#endif
            }

            public string GetString()
            {
                var bt = GetByteArray();
                if (bt == null)
                    return null;
                if (bt.Length == 0)
                    return "";
                return bt.UTF8_GetString();
            }

            #region "Javascript Biser decoder"
            /// <summary>
            ///  Javascript Biser decoder
            /// </summary>
            /// <returns></returns>
            public long JSGetLong()
            {
                if (!this.GetDigit(out var dgt))
                    return default(long);

                return Biser.DecodeZigZag(dgt);
            }

            /// <summary>
            /// Javascript Biser decoder
            /// </summary>
            /// <returns></returns>
            public string JSGetString()
            {
                List<long> lst = this.CheckNull() ? null : new List<long>();
                if (lst != null)
                {
                    this.GetCollection(() => { return this.JSGetLong(); }, lst, true);
                    if (lst.Count == 0)
                        return string.Empty;

                    StringBuilder sb = new StringBuilder();

                    foreach (var item in lst)
                        sb.Append((char)item);

                    return sb.ToString();
                }

                return null;
            }

            /// <summary>
            ///  Javascript Biser decoder
            /// </summary>
            /// <returns></returns>
            public double JSGetDouble()
            {
#if DBREEZE_BISER_CURSOR
                if (cursor.AtRootEnd) return default;
                var bt = cursor.Read(9);
#else
                var bt = this.Read(9);
#endif
                if (bt == null)
                    return default(double);
                if (BitConverter.IsLittleEndian ^ (bt[0] == 0))
                    Array.Reverse(bt, 1, 8);

                return BitConverter.ToDouble(bt, 1);
            }

            public DateTime JSGetDate()
            {
#if DBREEZE_BISER_DATES
                return Dates.ReadJs(JSGetLong());
#else
                return (new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).AddMilliseconds(this.JSGetLong());
#endif
            }

            public bool JSGetBool()
            {
#if DBREEZE_BISER_CURSOR
                return !cursor.TryRead(out byte value) || value == 1;
#else
                var bt = Read(1);
                if (bt == null)
                    return true;
                return bt[0] == 1;
#endif
            }

            public byte[] JSGetByteArray()
            {
#if DBREEZE_BISER_CURSOR
                long length = JSGetLong();
                if (length < 0 || length > int.MaxValue) throw new FormatException("Invalid Biser JS array length.");
                return length == 0 ? null : cursor.Read((int)length);
#else
                byte[] ret = null;

                var prot = this.JSGetLong();
                if (prot > 0)
                    ret = Read((int)prot);

                return ret;
#endif
            }

            #endregion


            public byte[] GetByteArray()
            {
#if DBREEZE_BISER_CURSOR
                if (!GetDigit(out ulong marker) || marker == 1) return null;
                if (marker == 2) return Array.Empty<byte>();
                if (marker != 0 || !GetDigit(out ulong length) || length > int.MaxValue)
                    throw new FormatException("Invalid Biser array length.");
                return cursor.Read((int)length);
#else
                //0 - with length, 1 - null, 2 - zero length
                byte[] ret = null;

                if (!this.GetDigit(out var prot))
                    return null;

                //var prot = this.GetDigit();
                switch (prot)
                {
                    case 2:
                        ret = new byte[0];
                        break;
                    case 0:
                        this.GetDigit(out prot);
                        ret = Read((int)((uint)prot));
                        //ret = Read((int)((uint)this.GetDigit()));
                        break;
                }

                return ret;
#endif
            }

            public Guid GetGuid()
            {
                var res = GetByteArray();
                return new Guid(res);
            }

            public Guid? GetGuid_NULL()
            {
                var res = GetByteArray();
                if (res == null)
                    return null;
                return new Guid(res);
            }

        }//eoc Decoder

    }
}
