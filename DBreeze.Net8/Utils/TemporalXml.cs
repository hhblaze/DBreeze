using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Schema;

namespace DBreeze.Utils
{
    // On .NET 8 XmlSerializer sees no writable members on DateOnly or TimeOnly.
    // Keep its element names, namespaces and nil convention, adding ISO text only
    // where it would otherwise discard the value.
    internal static class TemporalXml<T> where T : struct, IFormattable
    {
        private static readonly string Name = typeof(T).Name;
        private static readonly string ArrayName = "ArrayOf" + Name;

        internal static bool Handles(Type type) =>
            type == typeof(T) || type == typeof(T?) ||
            type == typeof(T[]) || type == typeof(T?[]) ||
            type == typeof(List<T>) || type == typeof(List<T?>);

        internal static void Write(XmlWriter writer, object value)
        {
            bool scalar = value is T;
            writer.WriteStartElement(scalar ? Name : ArrayName);
            writer.WriteAttributeString("xmlns", "xsi", null, XmlSchema.InstanceNamespace);
            writer.WriteAttributeString("xmlns", "xsd", null, XmlSchema.Namespace);
            if (scalar)
                WriteValue(writer, (T)value);
            else if (value is IList<T> items)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    writer.WriteStartElement(Name);
                    WriteValue(writer, items[i]);
                    writer.WriteEndElement();
                }
            }
            else
            {
                var nullable = (IList<T?>)value;
                for (int i = 0; i < nullable.Count; i++)
                {
                    writer.WriteStartElement(Name);
                    T? item = nullable[i];
                    if (item.HasValue)
                        WriteValue(writer, item.Value);
                    else
                        writer.WriteAttributeString("xsi", "nil", XmlSchema.InstanceNamespace, "true");
                    writer.WriteEndElement();
                }
            }
            writer.WriteEndElement();
        }

        private static void WriteValue(XmlWriter writer, T value) =>
            writer.WriteString(value.ToString("O", CultureInfo.InvariantCulture));

        internal static object Read(XmlReader reader, Type type)
        {
            try
            {
                bool scalar = type == typeof(T) || type == typeof(T?);
                bool nullable = type == typeof(T?) || type == typeof(T?[]) || type == typeof(List<T?>);
                string root = scalar ? Name : ArrayName;
                if (!reader.IsStartElement(root, ""))
                    throw new XmlException("Expected " + root + ".");

                object result;
                if (scalar)
                    result = ReadValue(reader, nullable);
                else if (IsNil(reader))
                {
                    reader.Skip();
                    result = null;
                }
                else
                {
                    var items = nullable ? null : new List<T>();
                    var optional = nullable ? new List<T?>() : null;
                    bool empty = reader.IsEmptyElement;
                    reader.ReadStartElement();
                    if (!empty)
                    {
                        while (reader.IsStartElement(Name, ""))
                        {
                            T? item = ReadValue(reader, nullable);
                            if (nullable)
                                optional.Add(item);
                            else
                                items.Add(item.Value);
                        }
                        reader.ReadEndElement();
                    }
                    if (nullable)
                        result = type.IsArray ? optional.ToArray() : optional;
                    else
                        result = type.IsArray ? items.ToArray() : items;
                }
                if (reader.MoveToContent() != XmlNodeType.None)
                    throw new XmlException("Unexpected content after " + root + ".");
                return result;
            }
            catch (Exception error) when (error is XmlException or FormatException or InvalidOperationException)
            {
                throw new InvalidOperationException("There is an error in the XML document.", error);
            }
        }

        private static bool IsNil(XmlReader reader) =>
            reader.GetAttribute("nil", XmlSchema.InstanceNamespace) is string nil && XmlConvert.ToBoolean(nil);

        private static T? ReadValue(XmlReader reader, bool nullable)
        {
            if (nullable && IsNil(reader))
            {
                reader.Skip();
                return null;
            }

            string text = reader.ReadElementContentAsString();
            // Legacy empty elements contain no recoverable date or time.
            if (String.IsNullOrWhiteSpace(text))
                return default(T);
            if (typeof(T) == typeof(DateOnly))
                return (T)(object)DateOnly.ParseExact(text, "O", CultureInfo.InvariantCulture);
            return (T)(object)TimeOnly.ParseExact(text, "O", CultureInfo.InvariantCulture);
        }
    }
}
