using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using System.Xml.Serialization;

namespace DBreeze.Utils
{
    internal sealed partial class XmlObjectContract
    {
        // On AOT runtimes the temporal wire model cannot be emitted. Walk just
        // the affected nodes, delegating ordinary XML subtrees to XmlSerializer.
        private sealed class PortableContract
        {
            private static readonly XName Nil = XName.Get("nil", XmlSchema.InstanceNamespace);
            private static readonly XmlSerializerNamespaces EmptyNamespaces = new(new[] { XmlQualifiedName.Empty });
            private readonly Shape root;
            private readonly XName rootName;
            private readonly Dictionary<Shape, Binding[]> bindings = new();
            private readonly ConcurrentDictionary<(Type type, XName name), XmlSerializer> serializers = new();

            private sealed class Binding
            {
                internal readonly Slot Slot;
                internal readonly XmlAttributes Attributes;
                internal readonly XmlElementAttribute Element;
                internal readonly XmlArrayItemAttribute Item;
                internal int Order => Attributes.XmlAttribute != null ? -2 :
                    Element?.Order ?? Attributes.XmlArray?.Order ?? -1;

                internal Binding(Shape owner, Slot slot)
                {
                    Slot = slot;
                    slot.BindConditions(owner);
                    Attributes = new XmlAttributes(slot.Member);
                    if (Attributes.XmlElements.Count > 1 || Attributes.XmlArrayItems.Count > 1 ||
                        Attributes.XmlText != null || Attributes.XmlAnyElements.Count != 0 ||
                        Attributes.XmlAnyAttribute != null || Attributes.XmlChoiceIdentifier != null ||
                        Attributes.Xmlns)
                        throw new NotSupportedException("Unsupported AOT temporal XML mapping on " + slot.Member);
                    if (Attributes.XmlElements.Count != 0) Element = Attributes.XmlElements[0];
                    if (Attributes.XmlArrayItems.Count != 0) Item = Attributes.XmlArrayItems[0];
                }

                internal XName Name(string ns)
                {
                    var attribute = Attributes.XmlAttribute;
                    if (attribute != null)
                        return XmlName(attribute.AttributeName, Slot.Name, attribute.Namespace ??
                            (attribute.Form == XmlSchemaForm.Qualified ? ns : ""));
                    var array = Attributes.XmlArray;
                    string space = (Element?.Form ?? array?.Form) == XmlSchemaForm.Unqualified
                        ? "" : Element?.Namespace ?? array?.Namespace ?? ns;
                    return XmlName(Element?.ElementName ?? array?.ElementName, Slot.Name, space);
                }

                internal bool Repeated => Element != null && Slot.Shape.Changed &&
                    Slot.Shape.Element != null && !Slot.Shape.Nullable;
            }

            // XmlReflectionImporter looks up the collection indexer and Add method by name.
            [DynamicDependency("get_Item", typeof(List<>))]
            [DynamicDependency("Add", typeof(List<>))]
            internal PortableContract(Shape root, Dictionary<Type, Shape> graph)
            {
                this.root = root;
                var mapping = new XmlReflectionImporter().ImportTypeMapping(root.Source);
                rootName = XName.Get(mapping.ElementName, mapping.Namespace ?? "");
                foreach (var shape in graph.Values)
                    if (shape.Changed && !shape.Temporal && shape.Element == null)
                        bindings.Add(shape, shape.Members.Select(s => new Binding(shape, s))
                            .OrderBy(b => b.Order).ToArray());
            }

            private static XName XmlName(string name, string fallback, string ns) =>
                XName.Get(XmlConvert.EncodeLocalName(string.IsNullOrEmpty(name) ? fallback : name), ns);

            private static XName ItemName(Shape shape, string ns, XmlArrayItemAttribute item)
            {
                var type = shape.Nullable ? shape.Element.Source : shape.Source;
                var xml = type.GetCustomAttribute<XmlTypeAttribute>();
                string fallback = string.IsNullOrEmpty(xml?.TypeName) ? type.Name : xml.TypeName;
                return XmlName(item?.ElementName, fallback, item?.Form == XmlSchemaForm.Unqualified ? "" : item?.Namespace ?? ns);
            }

            private XmlSerializer Serializer(Type type, XName name) =>
                serializers.GetOrAdd((type, name), static key => new XmlSerializer(key.type,
                    new XmlRootAttribute(key.name.LocalName) { Namespace = key.name.NamespaceName }));

            private static object Get(MemberInfo member, object obj) =>
                member is FieldInfo field ? field.GetValue(obj) : ((PropertyInfo)member).GetValue(obj);

            private static void Set(MemberInfo member, object obj, object value)
            {
                if (member is FieldInfo { IsInitOnly: false } field) field.SetValue(obj, value);
                else if (member is PropertyInfo { CanWrite: true } property) property.SetValue(obj, value);
            }

            internal void Write(XmlWriter writer, object value) =>
                WriteNode(writer, rootName, root, value, new HashSet<object>(ReferenceEqualityComparer.Instance), null, true);

            private void WriteNode(XmlWriter writer, XName name, Shape shape, object value,
                HashSet<object> stack, XmlArrayItemAttribute item = null, bool top = false)
            {
                if (shape.Nullable) shape = shape.Element;
                if (value != null && !shape.Changed && shape.Source != typeof(string))
                {
                    Serializer(shape.Source, name).Serialize(writer, value, EmptyNamespaces);
                    return;
                }
                writer.WriteStartElement(name.LocalName, name.NamespaceName);
                if (top)
                {
                    writer.WriteAttributeString("xmlns", "xsi", null, XmlSchema.InstanceNamespace);
                    writer.WriteAttributeString("xmlns", "xsd", null, XmlSchema.Namespace);
                }
                if (value == null)
                    writer.WriteAttributeString("xsi", "nil", XmlSchema.InstanceNamespace, "true");
                else if (shape.Temporal)
                    writer.WriteString(((IFormattable)value).ToString("O", CultureInfo.InvariantCulture));
                else if (shape.Source == typeof(string))
                    writer.WriteString((string)value);
                else
                {
                    if (!stack.Add(value))
                        throw new InvalidOperationException("Circular reference in XML data.");
                    if (shape.Element != null)
                    {
                        var child = ItemName(shape.Element, name.NamespaceName, item);
                        foreach (object entry in (IEnumerable)value)
                            WriteNode(writer, child, shape.Element, entry, stack);
                    }
                    else
                    {
                        if (value.GetType() != shape.Source)
                            throw new InvalidOperationException("Unexpected derived type in XML data: " + value.GetType());
                        foreach (var binding in bindings[shape])
                        {
                            Slot slot = binding.Slot;
                            if (slot.shouldSerialize != null && !(bool)slot.shouldSerialize.Invoke(value, null) ||
                                slot.specified != null && !(bool)Get(slot.specified, value)) continue;
                            object field = Get(slot.Member, value);
                            if (field != null && Equals(field, binding.Attributes.XmlDefaultValue)) continue;
                            var child = binding.Name(name.NamespaceName);
                            if (binding.Attributes.XmlAttribute != null)
                            {
                                if (field != null)
                                    writer.WriteAttributeString(child.LocalName, child.NamespaceName, new XAttribute(child, field).Value);
                            }
                            else if (binding.Repeated)
                            {
                                if (field != null)
                                    foreach (object entry in (IEnumerable)field)
                                        WriteNode(writer, child, slot.Shape.Element, entry, stack);
                            }
                            else if (field != null || slot.Shape.Nullable || binding.Element?.IsNullable == true ||
                                binding.Attributes.XmlArray?.IsNullable == true)
                                WriteNode(writer, child, slot.Shape, field, stack, binding.Item);
                        }
                    }
                    stack.Remove(value);
                }
                writer.WriteEndElement();
            }

            internal object Read(XmlReader reader)
            {
                try
                {
                    var xml = XElement.Load(reader, LoadOptions.PreserveWhitespace);
                    if (xml.Name != rootName)
                        throw new InvalidOperationException("Unexpected XML root " + xml.Name);
                    return ReadNode(xml, root);
                }
                catch (Exception error) when (error is FormatException or TargetInvocationException or XmlException)
                {
                    throw new InvalidOperationException("There is an error in the XML document.", error);
                }
            }

            private object ReadNode(XElement xml, Shape shape, XmlArrayItemAttribute item = null, object current = null)
            {
                if ((bool?)xml.Attribute(Nil) == true && (shape.Nullable || !shape.Source.IsValueType))
                    return null;
                if (shape.Nullable) shape = shape.Element;
                if (shape.Temporal)
                {
                    string text = xml.Value;
                    if (shape.Source == typeof(DateOnly))
                        return string.IsNullOrWhiteSpace(text) ? default(DateOnly) :
                            DateOnly.ParseExact(text, "O", CultureInfo.InvariantCulture);
                    return string.IsNullOrWhiteSpace(text) ? default(TimeOnly) :
                        TimeOnly.ParseExact(text, "O", CultureInfo.InvariantCulture);
                }
                if (shape.Source == typeof(string)) return xml.Value;
                if (!shape.Changed)
                {
                    using var reader = xml.CreateReader();
                    return Serializer(shape.Source, xml.Name).Deserialize(reader);
                }
                if (shape.Element != null)
                    return ReadItems(xml.Elements(ItemName(shape.Element, xml.Name.NamespaceName, item)), shape, current);

                var result = Activator.CreateInstance(shape.Source);
                foreach (var binding in bindings[shape])
                {
                    Slot slot = binding.Slot;
                    var name = binding.Name(xml.Name.NamespaceName);
                    XElement field;
                    if (binding.Attributes.XmlAttribute != null)
                    {
                        var attr = xml.Attribute(name);
                        if (attr == null) continue;
                        field = new XElement(name, attr.Value);
                    }
                    else
                    {
                        field = xml.Element(name);
                        if (field == null) continue;
                    }
                    var existing = !slot.Shape.Source.IsArray && typeof(IList).IsAssignableFrom(slot.Shape.Source)
                        ? Get(slot.Member, result) : null;
                    object decoded = binding.Repeated
                        ? ReadItems(xml.Elements(name), slot.Shape, existing)
                        : ReadNode(field, slot.Shape, binding.Item, existing);
                    if (existing == null || !ReferenceEquals(decoded, existing))
                        Set(slot.Member, result, decoded);
                    Set(slot.specified, result, true);
                }
                return result;
            }

            [DynamicDependency("#ctor()", typeof(List<>))]
            private object ReadItems(IEnumerable<XElement> nodes, Shape shape, object current)
            {
                if (shape.Source.IsArray)
                {
                    var array = Array.CreateInstance(shape.Element.Source, nodes.Count());
                    int i = 0;
                    foreach (var child in nodes) array.SetValue(ReadNode(child, shape.Element), i++);
                    return array;
                }
                object result = current ?? Activator.CreateInstance(shape.Source);
                if (result is IList list)
                    foreach (var child in nodes) list.Add(ReadNode(child, shape.Element));
                else
                {
                    var add = shape.Source.GetMethod("Add", new[] { shape.Element.Source }) ??
                        throw new InvalidOperationException("XML collection has no public Add method: " + shape.Source);
                    foreach (var child in nodes) add.Invoke(result, new[] { ReadNode(child, shape.Element) });
                }
                return result;
            }
        }
    }
}
