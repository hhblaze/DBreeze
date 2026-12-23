/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;

using DBreeze.Utils;
using DBreeze.Exceptions;

namespace DBreeze.DataTypes
{
    public static class DataTypesConvertor
    {

        public static Type TYPE_BYTE_ARRAY = typeof(byte[]);
        public static Type TYPE_INT = typeof(int);
        public static Type TYPE_INT_NULL = typeof(int?);
        public static Type TYPE_UINT = typeof(uint);
        public static Type TYPE_UINT_NULL = typeof(uint?);
        public static Type TYPE_LONG = typeof(long);
        public static Type TYPE_LONG_NULL = typeof(long?);
        public static Type TYPE_ULONG = typeof(ulong);
        public static Type TYPE_ULONG_NULL = typeof(ulong?);
        public static Type TYPE_SHORT = typeof(short);
        public static Type TYPE_SHORT_NULL = typeof(short?);
        public static Type TYPE_USHORT = typeof(ushort);
        public static Type TYPE_USHORT_NULL = typeof(ushort?);
        public static Type TYPE_BYTE = typeof(byte);
        public static Type TYPE_BYTE_NULL = typeof(byte?);
        public static Type TYPE_SBYTE = typeof(sbyte);
        public static Type TYPE_SBYTE_NULL = typeof(sbyte?);
        public static Type TYPE_DATETIME = typeof(DateTime);
        public static Type TYPE_DATETIME_NULL = typeof(DateTime?);

        public static Type TYPE_DOUBLE = typeof(double);
        public static Type TYPE_DOUBLE_NULL = typeof(double?);
        public static Type TYPE_FLOAT = typeof(float);
        public static Type TYPE_FLOAT_NULL = typeof(float?);
        public static Type TYPE_DECIMAL = typeof(decimal);
        public static Type TYPE_DECIMAL_NULL = typeof(decimal?);

        public static Type TYPE_STRING = typeof(string);
        public static Type TYPE_DB_UTF8 = typeof(DbUTF8);
        public static Type TYPE_DB_ASCII = typeof(DbAscii);
        public static Type TYPE_DB_UNICODE = typeof(DbUnicode);

        public static Type TYPE_BOOL = typeof(bool);
        public static Type TYPE_BOOL_NULL = typeof(bool?);

        public static Type TYPE_OBJECT = typeof(object);

        public static Type TYPE_CHAR = typeof(char);
        public static Type TYPE_CHAR_NULL = typeof(char?);

        public static Type TYPE_GUID = typeof(Guid);


        // The CLR publishes the complete set once, even for calls made before the first engine.
        // TYPE_* fields remain writable for compatibility. Built-ins always use their CLR type.
        private static readonly Dictionary<Type, Func<object, byte[]>> ValueEncoders = new(34);
        private static readonly Dictionary<Type, Func<object, byte[]>> KeyEncoders = new(19);
        private static readonly Dictionary<Type, Func<object, byte[]>> EnumEncoders = new(8);
        private static readonly Dictionary<Type, Func<byte[], object>> ValueDecoders = new(34);
        private static readonly Dictionary<Type, Func<byte[], object>> EnumDecoders = new(8);

        static DataTypesConvertor()
        {
            static void Register(Type type, Func<object, byte[]> encode, Func<byte[], object> decode,
                bool key = false, bool integral = false)
            {
                ValueEncoders.Add(type, encode);
                ValueDecoders.Add(type, decode);
                if (key || integral)
                    KeyEncoders.Add(type, encode);
                if (integral)
                {
                    EnumEncoders.Add(type, encode);
                    EnumDecoders.Add(type, decode);
                }
            }

            Register(typeof(byte[]), static data => ((byte[])data),
                static dt => dt, key: true);
            Register(typeof(ulong), static data => ((ulong)data).To_8_bytes_array_BigEndian(),
                static dt => dt.To_UInt64_BigEndian(), integral: true);
            Register(typeof(ulong?), static data => ((ulong?)data).To_9_bytes_array_BigEndian(),
                static dt => dt.To_UInt64_BigEndian_NULL());
            Register(typeof(DateTime), static data => ((DateTime)data).To_8_bytes_array(),
                static dt => dt.To_DateTime(), key: true);
            Register(typeof(DateTime?), static data => ((DateTime?)data).To_9_bytes_array(),
                static dt => dt.To_DateTime_NULL());
            Register(typeof(string), static data => new DbUTF8((string)data).GetBytes(),
                static dt => new DbUTF8(dt).Get, key: true);
            Register(typeof(uint), static data => ((uint)data).To_4_bytes_array_BigEndian(),
                static dt => dt.To_UInt32_BigEndian(), integral: true);
            Register(typeof(uint?), static data => ((uint?)data).To_5_bytes_array_BigEndian(),
                static dt => dt.To_UInt32_BigEndian_NULL());
            Register(typeof(decimal), static data => ((decimal)data).To_15_bytes_array_BigEndian(),
                static dt => (dt.To_Decimal_BigEndian()), key: true);
            Register(typeof(decimal?), static data => ((decimal?)data).To_16_bytes_array_BigEndian(),
                static dt => (dt.To_Decimal_BigEndian_NULL()));
            Register(typeof(int), static data => ((int)data).To_4_bytes_array_BigEndian(),
                static dt => dt.To_Int32_BigEndian(), integral: true);
            Register(typeof(int?), static data => ((int?)data).To_5_bytes_array_BigEndian(),
                static dt => dt.To_Int32_BigEndian_NULL());
            Register(typeof(double), static data => ((double)data).To_9_bytes_array_BigEndian(),
                static dt => (dt.To_Double_BigEndian()), key: true);
            Register(typeof(double?), static data => ((double?)data).To_10_bytes_array_BigEndian(),
                static dt => (dt.To_Double_BigEndian_NULL()));
            Register(typeof(float), static data => ((float)data).To_4_bytes_array_BigEndian(),
                static dt => (dt.To_Float_BigEndian()), key: true);
            Register(typeof(float?), static data => ((float?)data).To_5_bytes_array_BigEndian(),
                static dt => (dt.To_Float_BigEndian_NULL()));
            Register(typeof(long), static data => ((long)data).To_8_bytes_array_BigEndian(),
                static dt => dt.To_Int64_BigEndian(), integral: true);
            Register(typeof(long?), static data => ((long?)data).To_9_bytes_array_BigEndian(),
                static dt => dt.To_Int64_BigEndian_NULL());
            Register(typeof(short), static data => ((short)data).To_2_bytes_array_BigEndian(),
                static dt => dt.To_Int16_BigEndian(), integral: true);
            Register(typeof(short?), static data => ((short?)data).To_3_bytes_array_BigEndian(),
                static dt => dt.To_Int16_BigEndian_NULL());
            Register(typeof(ushort), static data => ((ushort)data).To_2_bytes_array_BigEndian(),
                static dt => dt.To_UInt16_BigEndian(), integral: true);
            Register(typeof(ushort?), static data => ((ushort?)data).To_3_bytes_array_BigEndian(),
                static dt => dt.To_UInt16_BigEndian_NULL());
            Register(typeof(DbAscii), static data => ((DbAscii)data).GetBytes(),
                static dt => new DbAscii(dt), key: true);
            Register(typeof(DbUnicode), static data => ((DbUnicode)data).GetBytes(),
                static dt => new DbUnicode(dt), key: true);
            Register(typeof(DbUTF8), static data => ((DbUTF8)data).GetBytes(),
                static dt => new DbUTF8(dt), key: true);
            Register(typeof(byte), static data => ((byte)data).To_1_byte_array(),
                static dt => dt.To_Byte(), integral: true);
            Register(typeof(byte?), static data => ((byte?)data).To_2_byte_array(),
                static dt => dt.To_Byte_NULL());
            Register(typeof(sbyte), static data => ((sbyte)data).To_1_byte_array(),
                static dt => dt.To_SByte(), integral: true);
            Register(typeof(sbyte?), static data => ((sbyte?)data).To_2_byte_array(),
                static dt => dt.To_SByte_NULL());
            Register(typeof(bool), static data => ((bool)data).To_1_byte_array(),
                static dt => dt.To_Bool());
            Register(typeof(bool?), static data => ((bool?)data).To_1_byte_array(),
                static dt => dt.To_Bool_NULL());
            Register(typeof(char), static data => ((char)data).To_2_byte_array(),
                static dt => dt.To_Char(), key: true);
            Register(typeof(char?), static data => ((char?)data).To_3_byte_array(),
                static dt => dt.To_Char_NULL());
            Register(typeof(Guid), static data => ((Guid)data).ToByteArray(),
                static dt => new Guid(dt), key: true);
        }

        /// <summary>
        /// Converts type to a byte[] 
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="data"></param>
        /// <returns></returns>
        public static byte[] ConvertValue<TData>(TData data)
        {
            //return ConvertValue1(data, typeof(TData));
            return ConvertValue(data, typeof(TData));
        }

        internal static byte[] ConvertValue(object data, Type td)
        {
            if (data == null)
                return null;

            //Type td = typeof(TData);

            Func<object, byte[]> f = null;

            if (ValueEncoders.TryGetValue(td, out f))
                return f(data);

            if (td.Name == "DbMJSON`1" || td.Name == "DbCustomSerializer`1" || td.Name == "DbXML`1")
                return ((IDBConvertable)((object)data)).GetBytes();

            if (td == typeof(object))
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);

            if (td.GetTypeInfo().IsEnum)
            {
                var enumtype = Enum.GetUnderlyingType(td);
                if (EnumEncoders.TryGetValue(enumtype, out f))
                    return f(data);
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);
            }

            //Trying byte serialization for unknown object, in case if byte serializer is set
            var serialize = CustomSerializator.ByteArraySerializator;
            if (serialize != null)
                return serialize(data);

            // Non-empty Nullable<E> boxes as E. Keep both halves of a custom
            // value format together, even if only its reader is installed.
            if (data is Enum && CustomSerializator.ByteArrayDeSerializator == null &&
                td.IsConstructedGenericType && td.GetGenericTypeDefinition() == typeof(Nullable<>) &&
                EnumEncoders.TryGetValue(Enum.GetUnderlyingType(data.GetType()), out f))
                return f(data);

            throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);

        }

        /// <summary>
        /// Converts key type to a byte[] 
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="data"></param>
        /// <returns></returns>
        public static byte[] ConvertKey<TData>(TData data)
        {
            if (data == null)
                return null;

            // The common point-read keys avoid a Type dictionary lookup, delegate dispatch and
            // value-type boxing.  Encoding remains the same helpers used by the legacy map.
            if (typeof(TData) == typeof(long))
                return Unsafe.As<TData, long>(ref data).To_8_bytes_array_BigEndian();
            if (typeof(TData) == typeof(byte[]))
                return Unsafe.As<TData, byte[]>(ref data);
            // These are also used by checked numeric inserts. Keep the existing
            // byte encoders and avoid boxing a number for the dictionary delegate.
            if (typeof(TData) == typeof(double))
                return Unsafe.As<TData, double>(ref data).To_9_bytes_array_BigEndian();
            if (typeof(TData) == typeof(float))
                return Unsafe.As<TData, float>(ref data).To_4_bytes_array_BigEndian();
            if (typeof(TData) == typeof(decimal))
                return Unsafe.As<TData, decimal>(ref data).To_15_bytes_array_BigEndian();

            Type td = typeof(TData);

            // The key map contains no enum types. For a closed value type the JIT
            // can select the right map without first probing the wrong one.
            if (typeof(TData).IsValueType && typeof(TData).IsEnum)
            {
                if (EnumEncoders.TryGetValue(Enum.GetUnderlyingType(td), out var encodeEnum))
                    return encodeEnum(data);
            }
            else if (KeyEncoders.TryGetValue(td, out var encodeKey))
                return encodeKey(data);
            else if (typeof(TData).IsValueType && default(TData) is null && NullableEnum<TData>.Encode != null)
                return NullableEnum<TData>.Encode(data);

            throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);

        }

        // A non-null key has exactly the representation of E. The global
        // value serializer must never see the bytes of a nullable enum key.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TData ConvertBackKey<TData>(byte[] dt)
        {
            if (typeof(TData).IsValueType && default(TData) is null && NullableEnum<TData>.Encode != null)
                return dt == null ? default : NullableEnum<TData>.Read(dt);

            return ConvertBack<TData>(dt);
        }

        private static class NullableEnum<TData>
        {
            internal static readonly Func<object, byte[]> Encode;
            private static readonly Func<byte[], object> Decode;
            private static readonly Type EnumType;
            private static readonly int Width;

            static NullableEnum()
            {
                EnumType = Nullable.GetUnderlyingType(typeof(TData));
                if (EnumType == null || !EnumType.IsEnum)
                    return;

                Type number = Enum.GetUnderlyingType(EnumType);
                if (!EnumEncoders.TryGetValue(number, out Encode))
                    return;

                Decode = EnumDecoders[number];
                Width = Type.GetTypeCode(number) switch
                {
                    TypeCode.Byte or TypeCode.SByte => 1,
                    TypeCode.Int16 or TypeCode.UInt16 => 2,
                    TypeCode.Int32 or TypeCode.UInt32 => 4,
                    _ => 8
                };
            }

            internal static TData Read(byte[] dt)
            {
                if (dt.Length != Width)
                    throw new InvalidOperationException($"Expected {Width} bytes for {EnumType}.");

                // A boxed integer cannot be unboxed directly as Nullable<E>.
                return (TData)Enum.ToObject(EnumType, Decode(dt));
            }
        }

        // Resources owns the input buffer. Built-in decoders other than byte[] read it
        // without retaining it. Give custom decoders and byte[] callers their own copy.
        internal static TData ConvertBackFromResource<TData>(byte[] value)
        {
            if (typeof(TData) != typeof(byte[]) && ValueDecoders.TryGetValue(typeof(TData), out var decode))
                return (TData)decode(value);

            return ConvertBack<TData>(value.Length == 0 ? value : value.CloneArray());
        }

        /// <summary>
        /// CONVERTING FROM byte[] to the generic type
        /// </summary>
        /// <typeparam name="TData"></typeparam>
        /// <param name="dt"></param>
        /// <returns></returns>
        // The serialized wrappers are created through Activator, including in read-only consumers.
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(DbXML<>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(DbMJSON<>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(DbCustomSerializer<>))]
        public static TData ConvertBack<TData>(byte[] dt)
        {
            if (dt == null)
                return default(TData);

            if (typeof(TData) == typeof(byte[]))
                return Unsafe.As<byte[], TData>(ref dt);
            if (typeof(TData) == typeof(double))
                return (TData)(object)dt.To_Double_BigEndian();
            if (typeof(TData) == typeof(float))
                return (TData)(object)dt.To_Float_BigEndian();
            if (typeof(TData) == typeof(decimal))
                return (TData)(object)dt.To_Decimal_BigEndian();

            Type td = typeof(TData);

            Func<byte[], object> f = null;

            if (ValueDecoders.TryGetValue(td, out f))
                return (TData)f(dt);

            if (td.Name.Equals("DbMJSON`1") || td.Name.Equals("DbCustomSerializer`1") || td.Name.Equals("DbXML`1"))
            {
                object o = Activator.CreateInstance(td);
                ((IDBConvertable)o).SetBytes(dt);
                return (TData)o;
            }

            if (td == typeof(object))
                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);


            if (td.GetTypeInfo().IsEnum)
            {
                var enumtype = Enum.GetUnderlyingType(td);
                if (EnumDecoders.TryGetValue(enumtype, out f))
                    return (TData)f(dt);

                throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);
            }

            var deserialize = CustomSerializator.ByteArrayDeSerializator;
            if (deserialize != null)
                return (TData)deserialize(dt, td);

            if (CustomSerializator.ByteArraySerializator == null && NullableEnum<TData>.Encode != null)
                return NullableEnum<TData>.Read(dt);

            throw DBreezeException.Throw(DBreezeException.eDBreezeExceptions.UNSUPPORTED_DATATYPE, td.ToString(), null);

        }



    }
}
