#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace DBreeze.Utils
{
    public static partial class DeepCopyByExpressionTrees
    {
        // The expression interpreter cannot bind the by-ref CopyContext delegate
        // on all AOT runtimes. Use the same memo and deferred insertion queue.
        private static CopyFunction CreatePortableCopy(Type type)
        {
            if (IsHashCollection(type))
                return CollectionCopier(type);
            if (type.IsArray)
                return CopyArray;

            var fields = GetAllRelevantFields(type);
            return (object source, ref CopyContext context) =>
            {
                object target = ShallowCopy(source);
                if (!type.IsValueType)
                    context.Register(source, target);
                foreach (var field in fields)
                {
                    object? value = DeepCopyByExpressionTreeObj(field.GetValue(source),
                        field.FieldType != typeof(object), ref context);
                    field.SetValue(target, value);
                }
                return target;
            };
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "MemberwiseClone")]
        private static extern object ShallowCopy(object source);

        private static object CopyArray(object source, ref CopyContext context)
        {
            var array = (Array)source;
            var target = (Array)array.Clone();
            context.Register(source, target);
            var element = array.GetType().GetElementType()!;
            if (array.LongLength == 0 || !IsTypeToDeepCopy(element))
                return target;

            int[] index = new int[array.Rank];
            for (int i = 0; i < index.Length; i++)
                index[i] = array.GetLowerBound(i);
            while (true)
            {
                target.SetValue(DeepCopyByExpressionTreeObj(array.GetValue(index),
                    element != typeof(object), ref context), index);
                int d = index.Length - 1;
                while (index[d] == array.GetUpperBound(d))
                {
                    index[d] = array.GetLowerBound(d);
                    if (--d < 0) return target;
                }
                index[d]++;
            }
        }

        // Reuse the closed collection type already present in the application.
        // Closing a new generic copy method at runtime needs native code that
        // may not exist, in particular when a key is a value type.
        [DynamicDependency("get_Comparer", typeof(Dictionary<,>))]
        [DynamicDependency("#ctor(System.Collections.Generic.IEqualityComparer{`0})", typeof(Dictionary<,>))]
        [DynamicDependency("get_Comparer", typeof(HashSet<>))]
        [DynamicDependency("#ctor(System.Collections.Generic.IEqualityComparer{`0})", typeof(HashSet<>))]
        [DynamicDependency("Add", typeof(HashSet<>))]
        private static CopyFunction CollectionCopier(Type type)
        {
            var comparer = type.GetProperty("Comparer")!;
            var create = type.GetConstructor(new[] { comparer.PropertyType })!;
            var args = type.GetGenericArguments();
            var add = args.Length == 1 ? type.GetMethod("Add", args) : null;
            bool copyKey = IsTypeToDeepCopy(args[0]);
            bool copyValue = args.Length == 2 && IsTypeToDeepCopy(args[1]);

            return (object source, ref CopyContext context) =>
            {
                var target = create.Invoke(new[] { comparer.GetValue(source) });
                bool defer = copyKey && context.References.Count != 0;
                context.Register(source, target);
                if (source is IDictionary dictionary)
                {
                    var result = (IDictionary)target;
                    var entries = defer ? new DictionaryEntry[dictionary.Count] : null;
                    int i = 0;
                    foreach (DictionaryEntry pair in dictionary)
                    {
                        object key = copyKey ? DeepCopyByExpressionTreeObj(pair.Key, false, ref context)! : pair.Key;
                        object? value = copyValue ? DeepCopyByExpressionTreeObj(pair.Value, false, ref context) : pair.Value;
                        if (entries == null) result.Add(key, value);
                        else entries[i++] = new DictionaryEntry(key, value);
                    }
                    if (entries != null)
                        context.Defer(() =>
                        {
                            foreach (var pair in entries) result.Add(pair.Key, pair.Value);
                        });
                }
                else
                {
                    object?[] parameter = new object?[1];
                    void Insert(object? item)
                    {
                        parameter[0] = item;
                        if (!(bool)add!.Invoke(target, BindingFlags.DoNotWrapExceptions, null, parameter, null)!)
                            throw new ArgumentException("Distinct elements became equal while copying a HashSet.");
                    }

                    var items = defer ? new List<object?>() : null;
                    foreach (object? item in (IEnumerable)source)
                    {
                        object? value = copyKey ? DeepCopyByExpressionTreeObj(item, false, ref context) : item;
                        if (items == null) Insert(value);
                        else items.Add(value);
                    }
                    if (items != null) context.Defer(() => items.ForEach(Insert));
                }
                return target;
            };
        }
    }
}
