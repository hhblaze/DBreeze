using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Serialization;

namespace DBreeze.Utils
{
    // XmlSerializer on .NET 8 treats DateOnly and TimeOnly as empty structures.
    // For affected contracts only, give the serializer the same XML members with
    // text-bearing date/time structures. No user object is serialized twice.
    internal sealed partial class XmlObjectContract
    {
        private readonly XmlSerializer serializer;
        private readonly Shape projection;
        private readonly PortableContract portable;

        internal XmlObjectContract(Type type)
        {
            var graph = new Dictionary<Type, Shape>();
            Shape root = Inspect(type, graph);
            // A recursive model can reach a date via a later sibling.
            bool changed;
            do
            {
                changed = false;
                foreach (Shape shape in graph.Values)
                {
                    if (shape.Changed || !(shape.Element?.Changed == true ||
                        shape.Members.Any(m => m.Shape.Changed)))
                        continue;
                    shape.Changed = true;
                    changed = true;
                }
            } while (changed);

            // The serializer must retain the original inheritance hierarchy for
            // polymorphic contracts. Project only concrete member declarations.
            if (!root.Changed || graph.Values.Any(s => s.Changed && s.HasPolymorphism()))
            {
                serializer = new XmlSerializer(type);
                return;
            }

            if (!RuntimeFeature.IsDynamicCodeSupported)
            {
                portable = new PortableContract(root, graph);
                return;
            }

            var overrides = new XmlAttributeOverrides();
            BuildTypes(graph, overrides);
            foreach (Shape shape in graph.Values)
                if (shape.Changed)
                    shape.Prepare();
            projection = root;
            serializer = new XmlSerializer(root.WireType, overrides);
        }

        internal void Write(XmlWriter writer, object value)
        {
            if (!RuntimeFeature.IsDynamicCodeSupported && portable != null)
            {
                portable.Write(writer, value);
                return;
            }
            if (projection != null)
                value = projection.Encode(value, new HashSet<object>(ReferenceEqualityComparer.Instance));
            serializer.Serialize(writer, value);
        }

        internal object Read(XmlReader reader)
        {
            if (!RuntimeFeature.IsDynamicCodeSupported && portable != null)
                return portable.Read(reader);
            object value = serializer.Deserialize(reader);
            if (projection == null)
                return value;
            try
            {
                return projection.Decode(value);
            }
            catch (Exception error) when (error is FormatException or TargetInvocationException)
            {
                throw new InvalidOperationException("There is an error in the XML document.", error);
            }
        }

        private const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

        private static Shape Inspect(Type type, Dictionary<Type, Shape> graph)
        {
            if (graph.TryGetValue(type, out Shape found))
                return found;

            var shape = new Shape(type);
            graph.Add(type, shape);
            if (shape.Temporal || type.IsPrimitive || type.IsEnum || type == typeof(string) ||
                type == typeof(decimal) || type == typeof(DateTime) || type == typeof(Guid) ||
                type == typeof(TimeSpan) || typeof(IXmlSerializable).IsAssignableFrom(type) ||
                typeof(XmlNode).IsAssignableFrom(type))
                return shape;

            Type element = Nullable.GetUnderlyingType(type);
            if (element != null)
                shape.Nullable = true;
            else if (type.IsArray && type.GetArrayRank() == 1)
                element = type.GetElementType();
            else if (typeof(IEnumerable).IsAssignableFrom(type))
                element = type.GetInterfaces().FirstOrDefault(t => t.IsGenericType &&
                    t.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];

            if (element != null)
            {
                shape.Element = Inspect(element, graph);
                return shape;
            }

            foreach (MemberInfo member in SerializableMembers(type))
            {
                if (member.IsDefined(typeof(XmlIgnoreAttribute)) || member.IsDefined(typeof(ObsoleteAttribute)))
                    continue;
                Type memberType = member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;
                shape.Members.Add(new Slot(member, Inspect(memberType, graph)));
            }
            return shape;
        }

        private static IEnumerable<MemberInfo> SerializableMembers(Type type)
        {
            if (type.BaseType != null && type.BaseType != typeof(object) && type.BaseType != typeof(ValueType))
                foreach (MemberInfo inherited in SerializableMembers(type.BaseType))
                    yield return inherited;

            const BindingFlags flags = PublicInstance | BindingFlags.DeclaredOnly;
            foreach (FieldInfo field in type.GetFields(flags))
                if (!field.IsInitOnly)
                    yield return field;
            foreach (PropertyInfo property in type.GetProperties(flags))
            {
                if (property.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0 ||
                    property.GetMethod.GetBaseDefinition() != property.GetMethod)
                    continue;
                if (property.SetMethod?.IsPublic == true ||
                    (!property.PropertyType.IsArray && typeof(IList).IsAssignableFrom(property.PropertyType)))
                    yield return property;
            }
        }

        private static void BuildTypes(Dictionary<Type, Shape> graph, XmlAttributeOverrides overrides)
        {
            // XmlSerializer needs visible types. These runtime types contain fields
            // only and are private to the cached serialization contract.
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("DBreeze.Xml." + Guid.NewGuid().ToString("N")),
                AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("Contracts");
            var types = graph.Values.Where(s => s.Changed && s.Element == null).ToArray();
            int index = 0;
            foreach (Shape shape in types)
            {
                Type type = shape.Source;
                string name = type.IsGenericType ? new XmlReflectionImporter().ImportTypeMapping(type).TypeName : type.Name;
                var flags = TypeAttributes.Public | TypeAttributes.Sealed;
                if (type.IsValueType)
                    flags |= TypeAttributes.SequentialLayout;
                shape.Model = module.DefineType("Schema" + index++ + "." + name, flags,
                    type.IsValueType ? typeof(ValueType) : typeof(object));
            }

            foreach (Shape shape in types)
            {
                var builder = (TypeBuilder)shape.Model;
                if (shape.Temporal)
                    builder.DefineField("Text", typeof(string), FieldAttributes.Public);
                foreach (Slot slot in shape.Members)
                {
                    builder.DefineField(slot.Name, slot.Shape.WireType, FieldAttributes.Public);
                    if (!shape.Members.Any(m => m.Name == slot.Name + "Specified"))
                        builder.DefineField(slot.Name + "Specified", typeof(bool), FieldAttributes.Public);
                }
            }
            foreach (Shape shape in types)
                shape.CompleteType();

            foreach (Shape shape in types)
            {
                if (shape.Temporal)
                {
                    shape.Text = shape.Model.GetField("Text");
                    overrides.Add(shape.Model, "Text", new XmlAttributes { XmlText = new XmlTextAttribute() });
                    continue;
                }

                overrides.Add(shape.Model, new XmlAttributes(shape.Source));
                foreach (Slot slot in shape.Members)
                {
                    slot.Bind(shape, graph);
                    overrides.Add(shape.Model, slot.Name, slot.Attributes);
                    if (!shape.Members.Any(m => m.Name == slot.Present.Name))
                        overrides.Add(shape.Model, slot.Present.Name, new XmlAttributes { XmlIgnore = true });
                }
            }
        }

        private sealed class Slot
        {
            internal readonly MemberInfo Member;
            internal XmlAttributes Attributes;
            internal readonly Shape Shape;
            internal string Name => Member.Name;
            internal FieldInfo Field, Present;
            internal MethodInfo shouldSerialize;
            internal MemberInfo specified;

            internal Slot(MemberInfo member, Shape shape)
            {
                Member = member;
                Shape = shape;
            }

            internal void Bind(Shape owner, Dictionary<Type, Shape> graph)
            {
                Attributes = new XmlAttributes(Member);
                foreach (XmlElementAttribute element in Attributes.XmlElements)
                    if (element.Type != null && graph.TryGetValue(element.Type, out var choice))
                        element.Type = choice.WireType;
                foreach (XmlArrayItemAttribute item in Attributes.XmlArrayItems)
                    if (item.Type != null && graph.TryGetValue(item.Type, out var choice))
                        item.Type = choice.WireType;
                Field = owner.Model.GetField(Name);
                Present = owner.Model.GetField(Name + "Specified");
                BindConditions(owner);
            }

            internal void BindConditions(Shape owner)
            {
                shouldSerialize = owner.Source.GetMethod("ShouldSerialize" + Name, PublicInstance, null, Type.EmptyTypes, null);
                string flag = Present?.Name ?? Name + "Specified";
                specified = (MemberInfo)owner.Source.GetField(flag, PublicInstance) ??
                    owner.Source.GetProperty(flag, PublicInstance);
            }

            internal Expression Copy(Expression source, Expression wire, Expression stack, bool writing)
            {
                var member = MakeMemberAccess(source, Member);
                var field = Expression.Field(wire, Field);
                var present = Expression.Field(wire, Present);
                var flag = specified == null ? null : MakeMemberAccess(source, specified);
                if (writing)
                {
                    Expression write = Block(Assign(field, Shape.Map(member, stack, true)), Assign(present, Constant(true)));
                    if (flag != null)
                        write = IfThen(flag, write);
                    if (shouldSerialize != null)
                        write = IfThen(Call(source, shouldSerialize), write);
                    return write;
                }

                Expression read = Member is PropertyInfo property && property.SetMethod?.IsPublic != true
                    ? Empty() : Assign(member, Shape.Map(field, stack, false));
                if (!Shape.Source.IsArray && typeof(IList).IsAssignableFrom(Shape.Source))
                {
                    // Append to constructor-initialized collections, even when writable.
                    var append = typeof(Slot).GetMethod(nameof(Append), BindingFlags.Instance | BindingFlags.NonPublic);
                    var appended = Call(Constant(this), append, member, field);
                    read = IfThen(Not(appended), read);
                }
                if (specified is FieldInfo { IsInitOnly: false } || specified is PropertyInfo { CanWrite: true })
                    read = Block(read, Assign(flag, Constant(true)));
                return IfThen(present, read); // Missing elements keep constructor defaults.
            }

            private bool Append(IList target, IEnumerable items)
            {
                if (target == null || items == null)
                    return false;
                foreach (object item in items)
                    target.Add(Shape.Element == null ? item : Shape.Element.Decode(item));
                return true;
            }
        }

        private sealed class Shape
        {
            internal readonly Type Source;
            internal readonly bool Temporal;
            internal bool Changed, Nullable;
            internal Type Model;
            internal FieldInfo Text;
            internal Shape Element;
            internal readonly List<Slot> Members = new List<Slot>();

            private Func<object, HashSet<object>, object> encode, decode;

            internal Shape(Type source)
            {
                Source = source;
                Temporal = Changed = source == typeof(DateOnly) || source == typeof(TimeOnly);
            }

            internal bool HasPolymorphism()
            {
                if (Source.IsDefined(typeof(XmlIncludeAttribute), false))
                    return true;
                foreach (Slot slot in Members)
                {
                    if (!slot.Shape.Changed)
                        continue;
                    Type declared = slot.Shape.Element?.Source ?? slot.Shape.Source;
                    if (slot.Member.GetCustomAttributes<XmlElementAttribute>().Any(a => a.Type != null &&
                        a.Type != declared && a.Type != slot.Shape.Source) ||
                        slot.Member.GetCustomAttributes<XmlArrayItemAttribute>().Any(a => a.Type != null && a.Type != declared))
                        return true;
                }
                return false;
            }

            internal Type WireType => !Changed ? Source : Model ?? (Nullable
                ? typeof(Nullable<>).MakeGenericType(Element.WireType)
                : Element.WireType.MakeArrayType());

            internal void CompleteType()
            {
                if (Model is not TypeBuilder builder)
                    return;
                // The runtime needs the layout of any embedded structures first.
                foreach (Slot slot in Members)
                {
                    Shape data = slot.Shape.Nullable ? slot.Shape.Element : slot.Shape;
                    if (data.Source.IsValueType)
                        data.CompleteType();
                }
                Model = builder.CreateType();
            }

            internal void Prepare()
            {
                if (Element != null)
                {
                    if (!Nullable)
                        typeof(Shape).GetMethod(nameof(PrepareSequence), BindingFlags.Instance | BindingFlags.NonPublic)
                            .MakeGenericMethod(Element.Source, Element.WireType).Invoke(this, null);
                    return;
                }
                // Compile once per concrete type. In particular, avoid reflection
                // for every getter, setter and Specified flag on every operation.
                encode = Compile(true);
                decode = Compile(false);
            }

            private Func<object, HashSet<object>, object> Compile(bool writing)
            {
                var input = Parameter(typeof(object));
                var stack = Parameter(typeof(HashSet<object>));
                var source = Variable(Source);
                var wire = Variable(Model);
                var result = writing ? wire : source;
                var steps = new List<Expression>
                {
                    Assign(source, writing ? Convert(input, Source) : New(Source)),
                    Assign(wire, writing ? New(Model) : Convert(input, Model))
                };
                if (Temporal)
                    steps.Add(Assign(result, Map(writing ? source : wire, stack, writing)));
                else
                    foreach (Slot slot in Members)
                        steps.Add(slot.Copy(source, wire, stack, writing));
                steps.Add(Convert(result, typeof(object)));
                var body = Block(new[] { source, wire }, steps);
                return Lambda<Func<object, HashSet<object>, object>>(body, input, stack).Compile();
            }

            internal Expression Map(Expression value, Expression stack, bool writing)
            {
                if (!Changed)
                    return value;
                if (Nullable)
                {
                    var item = Variable(value.Type);
                    var target = writing ? WireType : Source;
                    return Block(new[] { item }, Assign(item, value),
                        Condition(Property(item, "HasValue"),
                            Convert(Element.Map(Property(item, "Value"), stack, writing), target), Default(target)));
                }
                if (Temporal)
                {
                    var format = Constant("O");
                    var culture = Constant(CultureInfo.InvariantCulture);
                    if (writing)
                        return MemberInit(New(Model), Bind(Text, Call(value, "ToString", null, format, culture)));
                    var text = Field(value, Text);
                    return Condition(Call(typeof(string), nameof(string.IsNullOrWhiteSpace), null, text),
                        Default(Source), Call(Source, "ParseExact", null, text, format, culture, Constant(DateTimeStyles.None)));
                }
                var boxed = Convert(value, typeof(object));
                Expression call = writing ? Call(Constant(this), nameof(Encode), null, boxed, stack)
                    : Call(Constant(this), nameof(Decode), null, boxed);
                return Convert(call, writing ? WireType : Source);
            }

            internal object Encode(object value, HashSet<object> stack)
            {
                if (!Changed || value == null)
                    return value;
                if (Nullable)
                    return Element.Encode(value, stack);
                if (Temporal)
                    return encode(value, stack);
                if (!stack.Add(value))
                    throw new InvalidOperationException("Circular reference in XML data.");
                try
                {
                    if (Element == null && value.GetType() != Source)
                        throw new InvalidOperationException("Unexpected derived type in XML data: " + value.GetType());
                    return encode(value, stack);
                }
                finally { stack.Remove(value); }
            }

            internal object Decode(object value)
            {
                if (!Changed || value == null)
                    return value;
                if (Nullable)
                    return Element.Decode(value);
                return decode(value, null);
            }

            // Map typed items directly. Nullable dates in lists and arrays must
            // not be boxed or copied through a second untyped buffer.
            private void PrepareSequence<T, TWire>()
            {
                var item = Parameter(typeof(T));
                var model = Parameter(typeof(TWire));
                var stack = Parameter(typeof(HashSet<object>));
                var write = Lambda<Func<T, HashSet<object>, TWire>>(Element.Map(item, stack, true), item, stack).Compile();
                var read = Lambda<Func<TWire, T>>(Element.Map(model, stack, false), model).Compile();

                encode = (value, ancestors) =>
                {
                    if (value is IList<T> list)
                    {
                        var buffer = new TWire[list.Count];
                        for (int i = 0; i < buffer.Length; i++)
                            buffer[i] = write(list[i], ancestors);
                        return buffer;
                    }
                    var result = new List<TWire>();
                    foreach (T entry in (IEnumerable<T>)value)
                        result.Add(write(entry, ancestors));
                    return result.ToArray();
                };

                decode = (value, _) =>
                {
                    var items = (TWire[])value;
                    if (Source.IsArray)
                    {
                        var result = new T[items.Length];
                        for (int i = 0; i < items.Length; i++)
                            result[i] = read(items[i]);
                        return result;
                    }
                    object collection = Source == typeof(List<T>) ? new List<T>(items.Length) : Activator.CreateInstance(Source);
                    if (collection is ICollection<T> target)
                    {
                        foreach (TWire entry in items)
                            target.Add(read(entry));
                        return collection;
                    }
                    var add = Source.GetMethod("Add", new[] { typeof(T) }) ??
                        throw new InvalidOperationException("XML collection has no public Add method: " + Source);
                    foreach (TWire entry in items)
                        add.Invoke(collection, new object[] { read(entry) });
                    return collection;
                };
            }
        }
    }
}
