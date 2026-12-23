/*
 Made by Frantisek Konopecky, Prague, 2014 - 2016
 Fast Deep Copy by Expression Trees https://www.codeproject.com/Articles/1111658/Fast-Deep-Copy-by-Expression-Trees-C-Sharp?fid=1907758&select=5469139&fr=1&tid=5467411
 Code comes under MIT licence - Can be used without  limitations for both personal and commercial purposes.

 Adopted for .NET8_Or_Greater by DBreeze team.
 */

#nullable enable
using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace DBreeze.Utils
{
    /// <summary>
    /// return (new MyObject()).CloneByExpressionTree();
    /// </summary>
    public static partial class DeepCopyByExpressionTrees
    {
        // Replaced locking/dictionary swapping with highly-optimized ConcurrentDictionary
        private static readonly ConcurrentDictionary<Type, bool> IsStructTypeToDeepCopyDictionary = new();

        private static readonly ConcurrentDictionary<Type, CopyFunction> CompiledCopyFunctionsDictionary = new();

        private static readonly Type ObjectType = typeof(object);
        private delegate object CopyFunction(object source, ref CopyContext context);

        // A caller can reuse a map across roots. On failure discard only this call's additions.
        private struct CopyContext
        {
            internal readonly Dictionary<object, object> References;
            private object[]? added;
            private int addedCount;
            private List<Action>? deferred;

            internal CopyContext(Dictionary<object, object>? references)
            {
                References = references ?? new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
                // No log is needed when the caller supplied an empty map.
                addedCount = References.Count == 0 ? -1 : 0;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal void Register(object source, object copy)
            {
                if (addedCount >= 0 && (added == null || addedCount == added.Length))
                    Grow();
                References.Add(source, copy);
                if (addedCount >= 0)
                    added![addedCount++] = source;
            }

            private void Grow()
            {
                if (added == null)
                    added = ArrayPool<object>.Shared.Rent(32);
                else
                {
                    var next = ArrayPool<object>.Shared.Rent(checked(addedCount * 2));
                    added.CopyTo(next, 0);
                    ArrayPool<object>.Shared.Return(added, clearArray: true);
                    added = next;
                }
            }

            internal void Undo()
            {
                if (addedCount < 0)
                    References.Clear();
                else
                    for (int i = 0; i < addedCount; i++)
                        References.Remove(added![i]);
            }

            internal void Release()
            {
                if (added != null)
                    ArrayPool<object>.Shared.Return(added, clearArray: true);
            }

            internal void Defer(Action fill) => (deferred ??= new()).Add(fill);

            internal void Finish()
            {
                if (deferred != null)
                    foreach (var fill in deferred)
                        fill();
            }
        }

        /// <summary>
        /// Creates a deep copy of an object.
        /// </summary>
        /// <typeparam name="T">Object type.</typeparam>
        /// <param name="original">Object to copy.</param>
        /// <param name="copiedReferencesDict">Dictionary of already copied objects (Keys: original objects, Values: their copies).</param>
        /// <returns></returns>
        public static T DeepCopyByExpressionTree<T>(this T original, Dictionary<object, object>? copiedReferencesDict = null)
        {
            return CopyRoot(original, copiedReferencesDict);
        }

        /// <summary>
        /// Creates a deep copy of an object.
        /// </summary>
        public static T CloneByExpressionTree<T>(this T original, Dictionary<object, object>? copiedReferencesDict = null)
        {
            return CopyRoot(original, copiedReferencesDict);
        }

        private static class ArrayRoot<T>
        {
            internal static readonly bool IsFlat = typeof(T).IsArray && !IsTypeToDeepCopy(typeof(T).GetElementType()!);
        }

        private static T CopyRoot<T>(T original, Dictionary<object, object>? references)
        {
            // With no external substitutions, flat arrays cannot reach another object to copy.
            if (references == null && original is Array array && ArrayRoot<T>.IsFlat)
                return (T)(object)array.Clone();

            var context = new CopyContext(references);
            try
            {
                T result = (T)DeepCopyByExpressionTreeObj(original, false, ref context)!;
                context.Finish();
                return result;
            }
            catch
            {
                if (references != null)
                    context.Undo();
                throw;
            }
            finally
            {
                context.Release();
            }
        }

        private static object? DeepCopyByExpressionTreeObj(object? original, bool forceDeepCopy, ref CopyContext context)
        {
            if (original is null)
            {
                return null;
            }

            var type = original.GetType();

            if (IsDelegate(type))
            {
                return null;
            }

            if (!forceDeepCopy && !IsTypeToDeepCopy(type))
            {
                return original;
            }

            // Inline out var
            if (context.References.TryGetValue(original, out var alreadyCopiedObject))
            {
                return alreadyCopiedObject;
            }

            if (type == ObjectType)
            {
                var copy = new object();
                context.Register(original, copy);
                return copy;
            }

            var compiledCopyFunction = GetOrCreateCompiledLambdaCopyFunction(type);
            return compiledCopyFunction(original, ref context);
        }

        // Include the generic arity of each copier resolved through reflection.
        [DynamicDependency(nameof(CopyDictionary) + "``2")]
        [DynamicDependency(nameof(CopySet) + "``1")]
        private static CopyFunction GetOrCreateCompiledLambdaCopyFunction(Type type)
        {
            // Replaced entire lock and manual copy implementation with GetOrAdd
            return CompiledCopyFunctionsDictionary.GetOrAdd(type, static t =>
            {
                if (!RuntimeFeature.IsDynamicCodeSupported)
                    return CreatePortableCopy(t);

                // Scalar entries have stable hashes. Clone the backing arrays directly.
                if (IsHashCollection(t) && t.GetGenericArguments().Any(IsTypeToDeepCopy))
                {
                    var method = t.GetGenericTypeDefinition() == typeof(Dictionary<,>) ? nameof(CopyDictionary) : nameof(CopySet);
                    return ThisType.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!
                        .MakeGenericMethod(t.GetGenericArguments()).CreateDelegate<CopyFunction>();
                }
                return CreateCompiledLambdaCopyFunctionForType(t).Compile();
            });
        }

        private static bool IsHashCollection(Type type) => type.IsConstructedGenericType &&
            (type.GetGenericTypeDefinition() == typeof(Dictionary<,>) || type.GetGenericTypeDefinition() == typeof(HashSet<>));

        private static class Item<T>
        {
            internal static readonly bool NeedsCopy = IsTypeToDeepCopy(typeof(T));

            internal static T Copy(T value, ref CopyContext context) => NeedsCopy
                ? (T)DeepCopyByExpressionTreeObj(value, false, ref context)!
                : value;
        }

        // Copy entries through the collection API. Cached bucket hashes belong to the old keys.
        // A key can point back to a parent whose fields have not all been assigned yet.
        private static object CopyDictionary<TKey, TValue>(object original, ref CopyContext context) where TKey : notnull
        {
            var source = (Dictionary<TKey, TValue>)original;
            var result = new Dictionary<TKey, TValue>(source.Count, source.Comparer);
            bool defer = source.Count != 0 && Item<TKey>.NeedsCopy && context.References.Count != 0;
            context.Register(source, result);
            if (defer)
            {
                var entries = new KeyValuePair<TKey, TValue>[source.Count];
                int i = 0;
                foreach (var pair in source)
                    entries[i++] = new(Item<TKey>.Copy(pair.Key, ref context), Item<TValue>.Copy(pair.Value, ref context));
                DeferDictionary(result, entries, ref context);
            }
            else
            {
                foreach (var pair in source)
                    result.Add(Item<TKey>.Copy(pair.Key, ref context), Item<TValue>.Copy(pair.Value, ref context));
            }
            return result;
        }

        private static void DeferDictionary<TKey, TValue>(Dictionary<TKey, TValue> result,
            KeyValuePair<TKey, TValue>[] entries, ref CopyContext context) where TKey : notnull
        {
            context.Defer(() =>
            {
                foreach (var pair in entries)
                    result.Add(pair.Key, pair.Value);
            });
        }

        private static object CopySet<T>(object original, ref CopyContext context)
        {
            var source = (HashSet<T>)original;
            var result = new HashSet<T>(source.Count, source.Comparer);
            bool defer = source.Count != 0 && Item<T>.NeedsCopy && context.References.Count != 0;
            context.Register(source, result);
            if (defer)
            {
                var entries = new T[source.Count];
                int i = 0;
                foreach (var item in source)
                    entries[i++] = Item<T>.Copy(item, ref context);
                DeferSet(result, entries, ref context);
            }
            else
            {
                foreach (var item in source)
                    AddUnique(result, Item<T>.Copy(item, ref context));
            }
            return result;
        }

        private static void DeferSet<T>(HashSet<T> result, T[] entries, ref CopyContext context)
        {
            context.Defer(() =>
            {
                foreach (var item in entries)
                    AddUnique(result, item);
            });
        }

        private static void AddUnique<T>(HashSet<T> set, T item)
        {
            if (!set.Add(item))
                throw new ArgumentException("Distinct elements became equal while copying a HashSet.");
        }

        private static Expression<CopyFunction> CreateCompiledLambdaCopyFunctionForType(Type type)
        {
            // Inline out declarations via the refactored Initialization method
            InitializeExpressions(type,
                                  out var inputParameter,
                                  out var contextParameter,
                                  out var outputVariable,
                                  out var boxingVariable,
                                  out var endLabel,
                                  out var variables,
                                  out var expressions);

            IfNullThenReturnNullExpression(inputParameter, endLabel, expressions);
            MemberwiseCloneInputToOutputExpression(type, inputParameter, outputVariable, expressions);

            if (IsClassOtherThanString(type))
            {
                StoreReferencesIntoDictionaryExpression(inputParameter, contextParameter, outputVariable, expressions);
            }

            FieldsCopyExpressions(type, inputParameter, contextParameter, outputVariable, boxingVariable, expressions);

            if (IsArray(type) && IsTypeToDeepCopy(type.GetElementType()!))
            {
                CreateArrayCopyLoopExpression(type, inputParameter, contextParameter, outputVariable, variables, expressions);
            }

            return CombineAllIntoLambdaFunctionExpression(inputParameter, contextParameter, outputVariable, endLabel, variables, expressions);
        }

        private static void InitializeExpressions(Type type,
                                                  out ParameterExpression inputParameter,
                                                  out ParameterExpression contextParameter,
                                                  out ParameterExpression outputVariable,
                                                  out ParameterExpression boxingVariable,
                                                  out LabelTarget endLabel,
                                                  out List<ParameterExpression> variables,
                                                  out List<Expression> expressions)
        {
            inputParameter = Expression.Parameter(ObjectType);
            contextParameter = Expression.Parameter(typeof(CopyContext).MakeByRefType());
            outputVariable = Expression.Variable(type);
            boxingVariable = Expression.Variable(ObjectType);
            endLabel = Expression.Label();

            // Target-typed new and Collection Expressions
            variables = [outputVariable, boxingVariable];
            expressions = [];
        }

        private static void IfNullThenReturnNullExpression(ParameterExpression inputParameter, LabelTarget endLabel, List<Expression> expressions)
        {
            var ifNullThenReturnNullExpression =
                Expression.IfThen(
                    Expression.Equal(inputParameter, Expression.Constant(null, ObjectType)),
                    Expression.Return(endLabel));

            expressions.Add(ifNullThenReturnNullExpression);
        }

        private static void MemberwiseCloneInputToOutputExpression(
            Type type, ParameterExpression inputParameter, ParameterExpression outputVariable, List<Expression> expressions)
        {
            var memberwiseCloneMethod = ObjectType.GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var memberwiseCloneInputExpression =
                Expression.Assign(
                    outputVariable,
                    Expression.Convert(Expression.Call(inputParameter, memberwiseCloneMethod), type));

            expressions.Add(memberwiseCloneInputExpression);
        }

        private static void StoreReferencesIntoDictionaryExpression(ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression outputVariable, List<Expression> expressions)
        {
            expressions.Add(Expression.Call(contextParameter, nameof(CopyContext.Register), null,
                inputParameter, Expression.Convert(outputVariable, ObjectType)));
        }

        private static Expression<CopyFunction> CombineAllIntoLambdaFunctionExpression(
            ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression outputVariable, LabelTarget endLabel, List<ParameterExpression> variables, List<Expression> expressions)
        {
            expressions.Add(Expression.Label(endLabel));
            expressions.Add(Expression.Convert(outputVariable, ObjectType));

            var finalBody = Expression.Block(variables, expressions);
            return Expression.Lambda<CopyFunction>(finalBody, inputParameter, contextParameter);
        }

        private static void CreateArrayCopyLoopExpression(Type type, ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression outputVariable, List<ParameterExpression> variables, List<Expression> expressions)
        {
            var rank = type.GetArrayRank();
            var indices = GenerateIndices(rank);
            variables.AddRange(indices);

            // Count offsets from zero. Only non-vector CLR arrays need actual lower bounds.
            // Adding the offset at access time also works when the last index is Int32.MaxValue.
            IEnumerable<Expression> coordinates = indices;
            if (!type.IsSZArray)
            {
                var bounded = new Expression[rank];
                for (int i = 0; i < rank; i++)
                {
                    var lower = Expression.Variable(typeof(int));
                    variables.Add(lower);
                    expressions.Add(Expression.Assign(lower,
                        Expression.Call(outputVariable, nameof(Array.GetLowerBound), null, Expression.Constant(i))));
                    bounded[i] = Expression.Add(lower, indices[i]);
                }
                coordinates = bounded;
            }

            var elementType = type.GetElementType()!;
            var assignExpression = ArrayFieldToArrayFieldAssignExpression(inputParameter, contextParameter, outputVariable, elementType, type, coordinates);

            Expression forExpression = assignExpression;

            for (int dimension = 0; dimension < rank; dimension++)
            {
                var indexVariable = indices[dimension];
                forExpression = LoopIntoLoopExpression(inputParameter, indexVariable, forExpression, dimension);
            }

            if (rank > 1)
            {
                // An empty inner dimension can coexist with a very large outer dimension.
                forExpression = Expression.IfThen(
                    Expression.NotEqual(Expression.Property(outputVariable, nameof(Array.LongLength)), Expression.Constant(0L)),
                    forExpression);
            }
            expressions.Add(forExpression);
        }

        private static List<ParameterExpression> GenerateIndices(int arrayRank)
        {
            var indices = new List<ParameterExpression>(arrayRank);
            for (int i = 0; i < arrayRank; i++)
            {
                indices.Add(Expression.Variable(typeof(int)));
            }
            return indices;
        }

        private static BinaryExpression ArrayFieldToArrayFieldAssignExpression(
            ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression outputVariable, Type elementType, Type arrayType, IEnumerable<Expression> indices)
        {
            var indexTo = Expression.ArrayAccess(outputVariable, indices);
            var indexFrom = Expression.ArrayIndex(Expression.Convert(inputParameter, arrayType), indices);
            var forceDeepCopy = elementType != ObjectType;

            var rightSide =
                Expression.Convert(
                    Expression.Call(
                        DeepCopyByExpressionTreeObjMethod,
                        Expression.Convert(indexFrom, ObjectType),
                        Expression.Constant(forceDeepCopy, typeof(bool)),
                        contextParameter),
                    elementType);

            return Expression.Assign(indexTo, rightSide);
        }

        private static BlockExpression LoopIntoLoopExpression(
            ParameterExpression inputParameter, ParameterExpression indexVariable, Expression loopToEncapsulate, int dimension)
        {
            var lengthVariable = Expression.Variable(typeof(int));
            var endLabelForThisLoop = Expression.Label();

            var newLoop =
                Expression.Loop(
                    Expression.Block(
                        [], // C# 12 empty array collection expression
                        Expression.IfThen(
                            Expression.GreaterThanOrEqual(indexVariable, lengthVariable),
                            Expression.Break(endLabelForThisLoop)),
                        loopToEncapsulate,
                        Expression.PostIncrementAssign(indexVariable)),
                    endLabelForThisLoop);

            var lengthAssignment = GetLengthForDimensionExpression(lengthVariable, inputParameter, dimension);
            var indexAssignment = Expression.Assign(indexVariable, Expression.Constant(0));

            return Expression.Block([lengthVariable], lengthAssignment, indexAssignment, newLoop);
        }

        private static BinaryExpression GetLengthForDimensionExpression(ParameterExpression lengthVariable, ParameterExpression inputParameter, int i)
        {
            var getLengthMethod = typeof(Array).GetMethod("GetLength", BindingFlags.Public | BindingFlags.Instance)!;
            var dimensionConstant = Expression.Constant(i);

            return Expression.Assign(
                lengthVariable,
                Expression.Call(
                    Expression.Convert(inputParameter, typeof(Array)),
                    getLengthMethod,
                    [dimensionConstant])); // C# 12 Collection expression
        }

        private static void FieldsCopyExpressions(Type type, ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression outputVariable, ParameterExpression boxingVariable, List<Expression> expressions)
        {
            var fields = GetAllRelevantFields(type);
            // Keep the equality policy, including user-supplied callbacks, on the flat path too.
            if (IsHashCollection(type))
                fields = fields.Where(f => !f.FieldType.IsConstructedGenericType ||
                    f.FieldType.GetGenericTypeDefinition() != typeof(IEqualityComparer<>)).ToArray();

            var readonlyFields = fields.Where(f => f.IsInitOnly).ToList();
            var writableFields = fields.Where(f => !f.IsInitOnly).ToList();

            bool shouldUseBoxing = readonlyFields.Count > 0;

            if (shouldUseBoxing)
            {
                var boxingExpression = Expression.Assign(boxingVariable, Expression.Convert(outputVariable, ObjectType));
                expressions.Add(boxingExpression);
            }

            foreach (var field in readonlyFields)
            {
                if (IsDelegate(field.FieldType))
                {
                    ReadonlyFieldToNullExpression(field, boxingVariable, expressions);
                }
                else
                {
                    ReadonlyFieldCopyExpression(type, field, inputParameter, contextParameter, boxingVariable, expressions);
                }
            }

            if (shouldUseBoxing)
            {
                var unboxingExpression = Expression.Assign(outputVariable, Expression.Convert(boxingVariable, type));
                expressions.Add(unboxingExpression);
            }

            foreach (var field in writableFields)
            {
                if (IsDelegate(field.FieldType))
                {
                    WritableFieldToNullExpression(field, outputVariable, expressions);
                }
                else
                {
                    WritableFieldCopyExpression(type, field, inputParameter, contextParameter, outputVariable, expressions);
                }
            }
        }

        // Preserve the fields of framework containers inspected as part of a graph.
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,,,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,,,,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,,,,,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,,,,,,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicFields, typeof(ValueTuple<,,,,,,,>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(List<>))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(KeyValuePair<,>))]
        private static FieldInfo[] GetAllRelevantFields(Type type, bool forceAllFields = false)
        {
            var fieldsList = new List<FieldInfo>();
            var typeCache = type;

            while (typeCache != null)
            {
                fieldsList.AddRange(
                    typeCache
                        .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy)
                        .Where(field => forceAllFields || IsTypeToDeepCopy(field.FieldType)));

                typeCache = typeCache.BaseType;
            }

            return [.. fieldsList]; // C# 12 Collection expressions spread operator
        }

        private static FieldInfo[] GetAllFields(Type type) => GetAllRelevantFields(type, forceAllFields: true);

        private static readonly Type FieldInfoType = typeof(FieldInfo);
        private static readonly MethodInfo SetValueMethod = FieldInfoType.GetMethod("SetValue", [ObjectType, ObjectType])!;

        private static void ReadonlyFieldToNullExpression(FieldInfo field, ParameterExpression boxingVariable, List<Expression> expressions)
        {
            var fieldToNullExpression = Expression.Call(
                Expression.Constant(field),
                SetValueMethod,
                boxingVariable,
                Expression.Constant(null, field.FieldType));

            expressions.Add(fieldToNullExpression);
        }

        private static readonly Type ThisType = typeof(DeepCopyByExpressionTrees);
        private static readonly MethodInfo DeepCopyByExpressionTreeObjMethod = ThisType.GetMethod("DeepCopyByExpressionTreeObj", BindingFlags.NonPublic | BindingFlags.Static)!;

        private static void ReadonlyFieldCopyExpression(Type type, FieldInfo field, ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression boxingVariable, List<Expression> expressions)
        {
            var fieldFrom = Expression.Field(Expression.Convert(inputParameter, type), field);
            var forceDeepCopy = field.FieldType != ObjectType;

            var fieldDeepCopyExpression =
                Expression.Call(
                    Expression.Constant(field, FieldInfoType),
                    SetValueMethod,
                    boxingVariable,
                    Expression.Call(
                        DeepCopyByExpressionTreeObjMethod,
                        Expression.Convert(fieldFrom, ObjectType),
                        Expression.Constant(forceDeepCopy, typeof(bool)),
                        contextParameter));

            expressions.Add(fieldDeepCopyExpression);
        }

        private static void WritableFieldToNullExpression(FieldInfo field, ParameterExpression outputVariable, List<Expression> expressions)
        {
            var fieldTo = Expression.Field(outputVariable, field);
            var fieldToNullExpression = Expression.Assign(fieldTo, Expression.Constant(null, field.FieldType));
            expressions.Add(fieldToNullExpression);
        }

        private static void WritableFieldCopyExpression(Type type, FieldInfo field, ParameterExpression inputParameter, ParameterExpression contextParameter, ParameterExpression outputVariable, List<Expression> expressions)
        {
            var fieldFrom = Expression.Field(Expression.Convert(inputParameter, type), field);
            var fieldTo = Expression.Field(outputVariable, field);
            var forceDeepCopy = field.FieldType != ObjectType;

            var fieldDeepCopyExpression =
                Expression.Assign(
                    fieldTo,
                    Expression.Convert(
                        Expression.Call(
                            DeepCopyByExpressionTreeObjMethod,
                            Expression.Convert(fieldFrom, ObjectType),
                            Expression.Constant(forceDeepCopy, typeof(bool)),
                            contextParameter),
                        field.FieldType));

            expressions.Add(fieldDeepCopyExpression);
        }

        private static bool IsArray(Type type) => type.IsArray;

        private static bool IsDelegate(Type type) => typeof(Delegate).IsAssignableFrom(type);

        private static bool IsTypeToDeepCopy(Type type) => IsClassOtherThanString(type) || IsStructWhichNeedsDeepCopy(type);

        private static bool IsClassOtherThanString(Type type) => !type.IsValueType && type != typeof(string);

        private static bool IsStructWhichNeedsDeepCopy(Type type)
        {
            // Replaced locking/dictionary logic with GetOrAdd
            return IsStructTypeToDeepCopyDictionary.GetOrAdd(type, IsStructWhichNeedsDeepCopy_NoDictionaryUsed);
        }

        private static bool IsStructWhichNeedsDeepCopy_NoDictionaryUsed(Type type)
        {
            return IsStructOtherThanBasicValueTypes(type) && HasInItsHierarchyFieldsWithClasses(type);
        }

        private static bool IsStructOtherThanBasicValueTypes(Type type)
        {
            return type.IsValueType
                   && !type.IsPrimitive
                   && !type.IsEnum
                   && type != typeof(decimal);
        }

        private static bool HasInItsHierarchyFieldsWithClasses(Type type, HashSet<Type>? alreadyCheckedTypes = null)
        {
            alreadyCheckedTypes ??= []; // Target typed new collection initialization
            alreadyCheckedTypes.Add(type);

            var allFields = GetAllFields(type);
            var allFieldTypes = allFields.Select(f => f.FieldType).Distinct().ToList();

            if (allFieldTypes.Exists(IsClassOtherThanString))
            {
                return true;
            }

            var notBasicStructsTypes = allFieldTypes.Where(IsStructOtherThanBasicValueTypes).ToList();
            var typesToCheck = notBasicStructsTypes.Where(t => !alreadyCheckedTypes.Contains(t)).ToList();

            foreach (var typeToCheck in typesToCheck)
            {
                if (HasInItsHierarchyFieldsWithClasses(typeToCheck, alreadyCheckedTypes))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
