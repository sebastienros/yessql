using Dapper;
using Microsoft.Extensions.Logging;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using YesSql.Data;
using YesSql.Diagnostics;
using YesSql.Indexes;
using YesSql.Provider;
using YesSql.Sql;
using YesSql.Utils;

namespace YesSql.Services
{
    public class QueryState
    {
        public QueryState(ISqlBuilder sqlBuilder, IStore store, string collection)
        {
            _collection = collection;
            _documentTable = store.Configuration.TableNameConvention.GetDocumentTable(collection);
            _fromTable = _documentTable;
            _sqlBuilder = sqlBuilder;
            _store = store;
            _bindings[_bindingName] = new List<Type>();

            _currentPredicate = new AndNode();
            _predicate = _currentPredicate;
        }

        public string _bindingName = "a1";
        public Dictionary<string, List<Type>> _bindings = new();
        public readonly string _documentTable;
        internal string _fromTable; // the table the query selects from, what its telemetry is about
        public string _lastParameterName;
        public ISqlBuilder _sqlBuilder;
        public List<Action<object, ISqlBuilder>> _parameterBindings;
        public string _collection;
        public IStore _store;
        internal CompositeNode _predicate; // the default root predicate is an AND expression
        internal CompositeNode _currentPredicate; // the current predicate when Any() or All() is called
        public bool _processed = false;
        public bool _deduplicate = true;
        internal bool _withTracking = true; // whether loaded documents are read from and added to the session identity map
        internal bool _noIndexOptimizations; // whether the query ignores what its indexes declare
        internal bool _filtersDocumentType; // whether the query only returns documents of _documentType, instead of any type
        public Type _documentType; // the type of the documents a query returns, set by For<T>
        internal string _filters; // the flushed filters, without the condition on the type of the documents
        internal List<IndexJoin> _indexJoins; // the indexes joined to the document table, to count from the index tables
        internal bool _hasSqlFilters; // whether a filter is raw SQL, which could reference the document table
        internal IndexJoin? _rootIndex; // the index an index query selects from, which the other indexes are joined to instead of the document table
        internal bool _rootBridgeJoined; // whether the bridge table of a reduce root index is joined, for its DocumentId column

        // Whether the query is being built to be cached as a compiled query, in which case the
        // parameter bindings need to be recorded so they can be re-evaluated on each execution.
        internal bool _trackParameterBindings;

        public void FlushFilters()
        {
            if (_predicate != null)
            {
                var builder = new RentedStringBuilder(Store.SmallBufferSize);
                _predicate.Build(builder);

                if (builder.Length > 0)
                {
                    _filters = builder.ToString();
                    _sqlBuilder.WhereAnd(_filters);
                }

                builder.Dispose();

                _predicate = null;
            }
        }

        public string GetTableAlias(string tableName)
        {
            return GetTableAlias(tableName, _bindingName);
        }

        internal static string GetTableAlias(string tableName, string bindingName)
        {
            return tableName + "_" + bindingName;
        }

        public string GetBridgeAlias(Type t)
        {
            return GetTableAlias(t.Name + "_Document");
        }

        public string GetTypeAlias(Type t)
        {
            return GetTableAlias(t.Name);
        }

        public void AddBinding(Type t)
        {
            if (!_bindings.TryGetValue(_bindingName, out var bindings))
            {
                _bindings.Add(_bindingName, bindings = new List<Type>());
            }

            bindings.Add(t);
        }

        public void RemoveBinding()
        {
            if (!_bindings.TryGetValue(_bindingName, out var bindings))
            {
                return;
            }

            bindings.RemoveAt(bindings.Count - 1);
        }

        public List<Type> GetBindings()
        {
            return _bindings[_bindingName];
        }

        /// <summary>
        /// Switches to a new binding, for the indexes of a predicate of Any() or All() to be joined with new aliases.
        /// </summary>
        internal void StartBinding()
        {
            _bindingName = "a" + (_bindings.Count + 1);
            _bindings.Add(_bindingName, new List<Type>());
        }

        public QueryState Clone()
        {
            var clone = new QueryState(_sqlBuilder.Clone(), _store, _collection)
            {
                _bindingName = _bindingName,
                _bindings = new Dictionary<string, List<Type>>()
            };

            foreach (var binding in _bindings)
            {
                clone._bindings.Add(binding.Key, new List<Type>(binding.Value));
            }

            clone._currentPredicate = (CompositeNode)_predicate.Clone();
            clone._predicate = clone._currentPredicate;
            clone._deduplicate = _deduplicate;
            clone._withTracking = _withTracking;
            clone._noIndexOptimizations = _noIndexOptimizations;
            clone._filtersDocumentType = _filtersDocumentType;
            clone._documentType = _documentType;
            clone._indexJoins = _indexJoins == null ? null : new List<IndexJoin>(_indexJoins);
            clone._hasSqlFilters = _hasSqlFilters;
            clone._rootIndex = _rootIndex;
            clone._rootBridgeJoined = _rootBridgeJoined;

            clone._lastParameterName = _lastParameterName;
            clone._fromTable = _fromTable;
            clone._parameterBindings = _parameterBindings == null ? null : new List<Action<object, ISqlBuilder>>(_parameterBindings);

            return clone;
        }
    }

    /// <summary>
    /// An index joined to the document table, which can be joined to another index table instead.
    /// </summary>
    internal readonly record struct IndexJoin(Type IndexType, string BindingName)
    {
        public bool IsMapIndex => typeof(MapIndex).IsAssignableFrom(IndexType);
        public string IndexAlias => QueryState.GetTableAlias(IndexType.Name, BindingName);

        // The alias of the table that holds the DocumentId column of the index, which is the bridge table of a reduce index.
        public string DocumentAlias => IsMapIndex ? IndexAlias : QueryState.GetTableAlias(IndexType.Name + "_Document", BindingName);
    }

    public class DefaultQuery : IQuery
    {
        internal QueryState _queryState;
        private readonly Session _session;
        private readonly ISqlDialect _dialect;
        private readonly object _compiledQuery = null;
        private readonly string _collection;

        public static Dictionary<MethodInfo, Action<DefaultQuery, IStringBuilder, ISqlDialect, MethodCallExpression>> MethodMappings = [];

        static DefaultQuery()
        {
            MethodMappings[typeof(String).GetMethod("StartsWith", new Type[] { typeof(string) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Object);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[0]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = parameter.ToString() + "%";
                builder.Append(")");
            };

            MethodMappings[typeof(String).GetMethod("EndsWith", new Type[] { typeof(string) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Object);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[0]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = "%" + parameter.ToString();
                builder.Append(")");

            };

            MethodMappings[typeof(String).GetMethod("Contains", new Type[] { typeof(string) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Object);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[0]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = "%" + parameter.ToString() + "%";
                builder.Append(")");
            };

            MethodMappings[typeof(String).GetMethod("StartsWith", new Type[] { typeof(char) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Object);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[0]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = parameter.ToString() + "%";
                builder.Append(")");
            };

            MethodMappings[typeof(String).GetMethod("EndsWith", new Type[] { typeof(char) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Object);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[0]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = "%" + parameter.ToString();
                builder.Append(")");

            };

            MethodMappings[typeof(String).GetMethod("Contains", new Type[] { typeof(char) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Object);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[0]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = "%" + parameter.ToString() + "%";
                builder.Append(")");
            };

            MethodMappings[typeof(String).GetMethod(nameof(string.Concat), new Type[] { typeof(string[]) })] =
            MethodMappings[typeof(String).GetMethod(nameof(string.Concat), new Type[] { typeof(string), typeof(string) })] =
            MethodMappings[typeof(String).GetMethod(nameof(string.Concat), new Type[] { typeof(string), typeof(string), typeof(string) })] =
            MethodMappings[typeof(String).GetMethod(nameof(string.Concat), new Type[] { typeof(string), typeof(string), typeof(string), typeof(string) })] =
                static (query, builder, dialect, expression) =>
            {
                var generators = new List<Action<IStringBuilder>>();

                foreach (var argument in expression.Arguments)
                {
                    generators.Add(sb => query.ConvertFragment(sb, argument));
                }

                dialect.Concat(builder, generators.ToArray());
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.Min))] = static (query, builder, dialect, expression) =>
            {
                builder.Append("MIN(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(")");
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.Max))] = static (query, builder, dialect, expression) =>
            {
                builder.Append("MAX(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(")");
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.Count))] = static (query, builder, dialect, expression) =>
            {
                builder.Append("COUNT(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(")");
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.Average))] = static (query, builder, dialect, expression) =>
            {
                builder.Append("AVG(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(")");
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.Sum))] = static (query, builder, dialect, expression) =>
            {
                builder.Append("SUM(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(")");
            };


            MethodMappings[typeof(DefaultQueryExtensions).GetMethod("IsLike", new Type[] { typeof(string), typeof(string) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(" like ");
                query.ConvertFragment(builder, expression.Arguments[1]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = parameter.ToString();
                builder.Append(")");
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod("IsNotLike", new Type[] { typeof(string), typeof(string) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(" not like ");
                query.ConvertFragment(builder, expression.Arguments[1]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = parameter.ToString();
                builder.Append(")");
            };

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod("NotContains", new Type[] { typeof(string), typeof(string) })] = static (query, builder, dialect, expression) =>
            {
                builder.Append("(");
                query.ConvertFragment(builder, expression.Arguments[0]);
                builder.Append(" not like ");
                query.ConvertFragment(builder, expression.Arguments[1]);
                var parameter = query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName];
                query._queryState._sqlBuilder.Parameters[query._queryState._lastParameterName] = "%" + parameter.ToString() + "%";
                builder.Append(")");
            };

            foreach (var textType in new Type[] { typeof(string), typeof(char) })
            {
                var parameterTypes = new Type[] { textType, typeof(StringComparison) };

                MapStringMatch(typeof(string).GetMethod(nameof(string.Contains), parameterTypes), StringMatch.Contains);
                MapStringMatch(typeof(string).GetMethod(nameof(string.StartsWith), parameterTypes), StringMatch.StartsWith);
                MapStringMatch(typeof(string).GetMethod(nameof(string.EndsWith), parameterTypes), StringMatch.EndsWith);
            }

            var extensionParameterTypes = new Type[] { typeof(string), typeof(string), typeof(StringComparison) };

            MapStringMatch(typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.NotContains), extensionParameterTypes), StringMatch.Contains, negate: true);
            MapStringMatch(typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.IsLike), extensionParameterTypes), StringMatch.Like);
            MapStringMatch(typeof(DefaultQueryExtensions).GetMethod(nameof(DefaultQueryExtensions.IsNotLike), extensionParameterTypes), StringMatch.Like, negate: true);

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod("IsIn")] =
                static (query, builder, dialect, expression) => InValues(query, builder, dialect, expression, false);

            MethodMappings[typeof(DefaultQueryExtensions).GetMethod("IsNotIn")] =
                static (query, builder, dialect, expression) => InValues(query, builder, dialect, expression, true);

            MethodMappings[typeof(DefaultQueryExtensionsIndex).GetMethod("IsIn")] =
                static (query, builder, dialect, expression) =>
                {
                    InFilter(query, builder, dialect, expression, false, expression.Arguments[1], expression.Arguments[2]);
                };

            MethodMappings[typeof(DefaultQueryExtensionsIndex).GetMethod("IsNotIn")] =
                static (query, builder, dialect, expression) =>
                {
                    InFilter(query, builder, dialect, expression, true, expression.Arguments[1], expression.Arguments[2]);
                };

            MethodMappings[typeof(DefaultQueryExtensionsIndex).GetMethod("IsInAny")] =
                static (query, builder, dialect, expression) =>
                {
                    InFilter(query, builder, dialect, expression, false, expression.Arguments[1], null);
                };

            MethodMappings[typeof(DefaultQueryExtensionsIndex).GetMethod("IsNotInAny")] =
                static (query, builder, dialect, expression) =>
                {
                    InFilter(query, builder, dialect, expression, true, expression.Arguments[1], null);
                };
        }

        /// <summary>
        /// Maps a method with a <see cref="StringComparison"/> as its last argument.
        /// </summary>
        private static void MapStringMatch(MethodInfo method, StringMatch match, bool negate = false)
        {
            // StartsWith and EndsWith only have an overload for a char since .NET 11.
            if (method == null)
            {
                return;
            }

            MethodMappings[method] = (query, builder, dialect, expression) =>
            {
                // The value to filter is the first argument of the extension methods.
                var (value, text, comparison) = expression.Object != null
                    ? (expression.Object, expression.Arguments[0], expression.Arguments[1])
                    : (expression.Arguments[0], expression.Arguments[1], expression.Arguments[2]);

                StringMatchFilter(query, builder, dialect, value, text, comparison, match, negate);
            };
        }

        private static void StringMatchFilter(DefaultQuery query, IStringBuilder builder, ISqlDialect dialect, Expression value, Expression text, Expression comparison, StringMatch match, bool negate)
        {
            if (dialect is not IStringComparisonDialect comparisonDialect)
            {
                throw new NotSupportedException($"The dialect '{dialect.Name}' doesn't support filters with a StringComparison.");
            }

            var ignoreCase = query.IgnoresCase(comparison);

            string valueSql;
            var valueBuilder = new RentedStringBuilder(Store.SmallBufferSize);

            try
            {
                query.ConvertFragment(valueBuilder, value);
                valueSql = valueBuilder.ToString();
            }
            finally
            {
                valueBuilder.Dispose();
            }

            var parameterName = query.AddMatchPattern(text, x => comparisonDialect.GetMatchPattern(x, match, ignoreCase));

            builder.Append("(");
            builder.Append(comparisonDialect.GetMatchCondition(valueSql, parameterName, match, ignoreCase, negate));
            builder.Append(")");
        }

        /// <summary>
        /// Returns whether a <see cref="StringComparison"/> ignores the case, which is the only part of it that is used
        /// since the database doesn't know about the cultures of .NET.
        /// </summary>
        private bool IgnoresCase(Expression expression)
        {
            if (_queryState._trackParameterBindings && InstanceValueFinder.Find(expression))
            {
                throw new NotSupportedException("The StringComparison of a filter has to be a literal in a compiled query, as the SQL is not generated again when it is reused.");
            }

            var comparison = (StringComparison)GetExpressionValue(expression);

            return comparison switch
            {
                StringComparison.CurrentCulture or StringComparison.InvariantCulture or StringComparison.Ordinal => false,
                StringComparison.CurrentCultureIgnoreCase or StringComparison.InvariantCultureIgnoreCase or StringComparison.OrdinalIgnoreCase => true,
                _ => throw new NotSupportedException($"Not supported string comparison: {comparison}"),
            };
        }

        /// <summary>
        /// Adds a parameter with the pattern of a text to match, and returns its name.
        /// </summary>
        private string AddMatchPattern(Expression text, Func<string, string> getPattern)
        {
            if (IndexParameterFinder.Find(text))
            {
                throw new NotSupportedException("The text to match in a filter with a StringComparison can't be based on a column.");
            }

            if (_queryState._trackParameterBindings)
            {
                // A property of the compiled query is evaluated again every time it is reused, and so is its pattern.
                if (text is MemberExpression { Expression: null or ConstantExpression } memberExpression)
                {
                    var name = GetParameterName(_queryState._sqlBuilder.Parameters.Count);

                    _queryState._parameterBindings ??= new List<Action<object, ISqlBuilder>>();
                    _queryState._parameterBindings.Add((o, sqlBuilder) =>
                    {
                        var value = memberExpression.Member is FieldInfo field
                            ? field.GetValue(o)
                            : ((PropertyInfo)memberExpression.Member).GetValue(o);

                        sqlBuilder.Parameters[name] = GetPattern(value);
                    });
                }
                else if (InstanceValueFinder.Find(text))
                {
                    throw new NotSupportedException("The text to match in a filter with a StringComparison has to be a literal or a property of the query in a compiled query, as other expressions are not evaluated again when it is reused.");
                }
            }

            return AddParameterValue(GetPattern(EvaluateText(text)));

            string GetPattern(object value)
            {
                value = _dialect.TryConvert(value);

                return value == null
                    ? throw new ArgumentNullException(nameof(text), "The text to match in a filter with a StringComparison can't be null.")
                    : getPattern(Convert.ToString(value, CultureInfo.InvariantCulture));
            }

            // Conversions are not ignored, as they can change the value, e.g. from a StringValues.
            static object EvaluateText(Expression expression) => expression is ConstantExpression or MemberExpression
                ? GetExpressionValue(expression)
                : Expression.Lambda(expression).Compile().DynamicInvoke();
        }

        /// <summary>
        /// Detects whether an expression is based on the index of the predicate.
        /// </summary>
        private sealed class IndexParameterFinder : ExpressionVisitor
        {
            private bool _found;

            public static bool Find(Expression expression)
            {
                var finder = new IndexParameterFinder();
                finder.Visit(expression);
                return finder._found;
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                _found |= typeof(IIndex).IsAssignableFrom(node.Type);
                return base.VisitParameter(node);
            }
        }

        private static void InValues(DefaultQuery query, IStringBuilder builder, ISqlDialect dialect, MethodCallExpression expression, bool negate)
        {
            // The number of parameters depends on the values, so they can't be bound again when a compiled query
            // is reused. Reject values that can change, as every execution would get those of the first one.
            if (query._queryState._trackParameterBindings && InstanceValueFinder.Find(expression.Arguments[1]))
            {
                throw new NotSupportedException("IsIn and IsNotIn only support literal values in a compiled query, as the values are not evaluated again when it is reused.");
            }

            // Could be simplified if int[] could be casted to IEnumerable<object>
            var objects = GetExpressionValue(expression.Arguments[1]) as IEnumerable;
            var enumerator = objects.GetEnumerator();
            RentedStringBuilder elements = null;

            try
            {
                if (!enumerator.MoveNext())
                {
                    builder.Append(negate ? " 1 = 1" : " 1 = 0");
                    return;
                }

                var first = enumerator.Current;

                query.ConvertFragment(builder, expression.Arguments[0]);

                if (!enumerator.MoveNext())
                {
                    builder.Append(negate ? " <> " : " = ");
                    query.AddParameter(builder, first);
                    return;
                }

                // Databases accepting arrays get all the values in a single parameter, so that the SQL text doesn't
                // depend on the number of values (each length would otherwise be a different prepared statement or plan).
                if (dialect is IArrayParameterDialect arrayDialect)
                {
                    var values = new List<object> { first };

                    do
                    {
                        values.Add(enumerator.Current);
                    }
                    while (enumerator.MoveNext());

                    if (query.TryCreateArrayParameter(arrayDialect, values, out var array))
                    {
                        var parameterName = query.AddParameterValue(new ArrayParameter(array));
                        builder.Append(negate ? arrayDialect.NotInArrayOperator(parameterName) : arrayDialect.InArrayOperator(parameterName));
                        return;
                    }

                    elements = new RentedStringBuilder(128);

                    for (var i = 0; i < values.Count; i++)
                    {
                        if (i > 0)
                        {
                            elements.Append(", ");
                        }

                        query.AddParameter(elements, values[i]);
                    }
                }
                else
                {
                    // The values are added as parameters directly, without creating a constant expression for each of them.
                    elements = new RentedStringBuilder(128);
                    query.AddParameter(elements, first);

                    do
                    {
                        elements.Append(", ");
                        query.AddParameter(elements, enumerator.Current);
                    }
                    while (enumerator.MoveNext());
                }

                builder.Append(negate ? dialect.NotInOperator(elements.ToString()) : dialect.InOperator(elements.ToString()));
            }
            finally
            {
                elements?.Dispose();
                (enumerator as IDisposable)?.Dispose();
            }
        }

        /// <summary>
        /// Detects whether an expression reads a value from an instance (e.g. a compiled query or a closure).
        /// </summary>
        private sealed class InstanceValueFinder : ExpressionVisitor
        {
            private bool _found;

            public static bool Find(Expression expression)
            {
                var finder = new InstanceValueFinder();
                finder.Visit(expression);
                return finder._found;
            }

            protected override Expression VisitMember(MemberExpression node)
            {
                _found |= node.Expression != null;
                return base.VisitMember(node);
            }

            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                _found |= node.Object != null;
                return base.VisitMethodCall(node);
            }
        }

        private static readonly string[] _parameterNames = CreateParameterNames(64);

        private static string[] CreateParameterNames(int count)
        {
            var names = new string[count];

            for (var i = 0; i < names.Length; i++)
            {
                names[i] = "@p" + i.ToString(CultureInfo.InvariantCulture);
            }

            return names;
        }

        /// <summary>
        /// Returns the name of the parameter at the specified index, e.g. <c>@p0</c>, without allocating for the most common ones.
        /// </summary>
        private static string GetParameterName(int index)
        {
            return (uint)index < (uint)_parameterNames.Length
                ? _parameterNames[index]
                : "@p" + index.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Creates a typed array from the values of an <c>IsIn</c> filter, converted like individual parameters. Returns
        /// <c>false</c> if a value is null, or the values don't have the same type, or the dialect doesn't support it,
        /// in which case one parameter is used per value.
        /// </summary>
        private bool TryCreateArrayParameter(IArrayParameterDialect arrayDialect, List<object> values, out Array array)
        {
            array = null;
            Type elementType = null;
            var converted = new object[values.Count];

            for (var i = 0; i < values.Count; i++)
            {
                var value = _dialect.TryConvert(values[i]);

                if (value is null)
                {
                    // Keep the semantics of NULL in an IN list.
                    return false;
                }

                // Like Dapper does for single parameters, enums are passed as their underlying value.
                if (value is Enum)
                {
                    value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);
                }

                if (elementType is null)
                {
                    elementType = value.GetType();

                    if (!arrayDialect.SupportsArrayParameter(elementType))
                    {
                        return false;
                    }
                }
                else if (value.GetType() != elementType)
                {
                    return false;
                }

                converted[i] = value;
            }

            array = Array.CreateInstance(elementType, converted.Length);
            Array.Copy(converted, array, converted.Length);

            return true;
        }

        /// <summary>
        /// Adds a parameter with a value that is already converted, and returns its name.
        /// </summary>
        private string AddParameterValue(object value)
        {
            var parameters = _queryState._sqlBuilder.Parameters;
            var name = _queryState._lastParameterName = GetParameterName(parameters.Count);
            parameters.Add(name, value);

            return name;
        }

        private void AddParameter(IStringBuilder builder, object value)
        {
            var parameters = _queryState._sqlBuilder.Parameters;
            var name = _queryState._lastParameterName = GetParameterName(parameters.Count);
            parameters.Add(name, _dialect.TryConvert(value));
            builder.Append(name);
        }

        private static void InFilter(DefaultQuery query, IStringBuilder builder, ISqlDialect dialect, MethodCallExpression expression, bool negate, Expression selector, Expression indexFilter)
        {
            // type of the index
            var tIndex = ((LambdaExpression)((UnaryExpression)selector).Operand).Parameters[0].Type;

            // create new query here as the inner join should be in the sub query

            var sqlBuilder = query._dialect.CreateBuilder(query._session._store.Configuration.TablePrefix);

            query._queryState.AddBinding(tIndex);

            // Build inner query
            var _builder = new RentedStringBuilder(Store.MediumBufferSize);

            sqlBuilder.Select();

            query.ConvertFragment(_builder, ((LambdaExpression)((UnaryExpression)selector).Operand).Body);
            sqlBuilder.Selector(_builder.ToString());
            _builder.Clear();

            // Get the current collection name from the query state.
            var tableName = query._session._store.Configuration.TableNameConvention.GetIndexTable(tIndex, query._queryState._collection);
            sqlBuilder.Table(tableName, query._queryState.GetTypeAlias(tIndex), query._session._store.Configuration.Schema);

            if (indexFilter != null)
            {
                query.ConvertPredicate(_builder, ((LambdaExpression)((UnaryExpression)indexFilter).Operand).Body);
                sqlBuilder.WhereAnd(_builder.ToString());
            }

            _builder.Dispose();

            query._queryState.RemoveBinding();

            // Insert query
            query.ConvertFragment(builder, expression.Arguments[0]);

            if (negate)
            {
                builder.Append(dialect.NotInSelectOperator(sqlBuilder.ToSqlString()));
            }
            else
            {
                builder.Append(dialect.InSelectOperator(sqlBuilder.ToSqlString()));
            }
        }

        public DefaultQuery(Session session, string tablePrefix, string collection)
        {
            _collection = collection;
            _session = session;
            _dialect = session.Store.Configuration.SqlDialect;
            _queryState = new QueryState(_dialect.CreateBuilder(tablePrefix), session.Store, collection);
        }

        public DefaultQuery(Session session, QueryState queryState, object compiledQuery)
        {
            _queryState = queryState;
            _compiledQuery = compiledQuery;
            _session = session;
            _dialect = session.Store.Configuration.SqlDialect;
        }

        public override string ToString()
        {
            return _queryState._sqlBuilder.ToSqlString();
        }

        private void Bind<TIndex>() where TIndex : IIndex
        {
            Bind(typeof(TIndex));
        }

        private void Bind(Type tIndex)
        {
            var bindings = _queryState.GetBindings();
            var bindingIndex = bindings.IndexOf(tIndex);
            if (bindingIndex != -1)
            {
                // When a binding is reused it should be last to be correctly applied to a filter predicate.
                if (bindingIndex != bindings.Count - 1)
                {
                    var binding = bindings[bindingIndex];
                    bindings.RemoveAt(bindingIndex);
                    bindings.Insert(bindings.Count, binding);
                }

                return;
            }

            var indexJoin = new IndexJoin(tIndex, _queryState._bindingName);

            _queryState.AddBinding(tIndex);
            (_queryState._indexJoins ??= []).Add(indexJoin);

            if (_queryState._rootIndex is { } root)
            {
                // An index query doesn't select from the document table, the index is joined on the DocumentId column of the first one.
                var rootAlias = JoinRootBridgeTable(root);
                JoinIndex(_queryState._sqlBuilder, indexJoin, rootAlias, "DocumentId", rootAlias);
            }
            else
            {
                JoinIndex(_queryState._sqlBuilder, indexJoin, _queryState._documentTable, "Id", null);
            }
        }

        /// <summary>
        /// Returns the alias of the table holding the DocumentId column of the index an index query selects from,
        /// joining the bridge table of a reduce index the first time.
        /// </summary>
        private string JoinRootBridgeTable(IndexJoin root)
        {
            if (!root.IsMapIndex && !_queryState._rootBridgeJoined)
            {
                // inner join [ArticlesByDay_Document] as [ArticlesByDay_Document_a1] on [ArticlesByDay_Document_a1].[ArticlesByDayId] = [ArticlesByDay_a1].[Id]
                _queryState._sqlBuilder.InnerJoin(GetDocumentIdTable(root), root.DocumentAlias, root.IndexType.Name + "Id", root.IndexAlias, "Id", _queryState._store.Configuration.Schema, root.DocumentAlias, root.IndexAlias);
                _queryState._rootBridgeJoined = true;
            }

            return root.DocumentAlias;
        }

        /// <summary>
        /// Joins an index to a column of another table, through its bridge table for a reduce index. Without a table to join to,
        /// which is the case of the first index of a count, only a reduce index is joined to its bridge table.
        /// </summary>
        private void JoinIndex(ISqlBuilder builder, IndexJoin indexJoin, string toTable, string toColumn, string toAlias)
        {
            var schema = _queryState._store.Configuration.Schema;
            var documentTable = GetDocumentIdTable(indexJoin);
            var documentAlias = indexJoin.DocumentAlias;

            if (toTable != null)
            {
                // inner join [PersonByName] as [PersonByName_a1] on [PersonByName_a1].[DocumentId] = [Document].[Id]
                // inner join [ArticlesByDay_Document] as [ArticlesByDay_Document_a1] on [ArticlesByDay_Document_a1].[DocumentId] = [Document].[Id]
                builder.InnerJoin(documentTable, documentAlias, "DocumentId", toTable, toColumn, schema, documentAlias, toAlias);
            }

            if (!indexJoin.IsMapIndex)
            {
                var indexAlias = indexJoin.IndexAlias;

                // inner join [ArticlesByDay] as [ArticlesByDay_a1] on [ArticlesByDay_a1].[Id] = [ArticlesByDay_Document_a1].[ArticlesByDayId]
                builder.InnerJoin(GetIndexTable(indexJoin.IndexType), indexAlias, "Id", documentTable, indexJoin.IndexType.Name + "Id", schema, indexAlias, documentAlias);
            }
        }

        /// <summary>
        /// Returns the columns an index query selects, which are only those of the returned index when other tables are joined.
        /// </summary>
        private string GetIndexSelector(Type indexType)
            => _queryState._rootIndex != null && _queryState._sqlBuilder.HasJoin
                ? _queryState._sqlBuilder.FormatColumn(_queryState.GetTypeAlias(indexType), "*", _queryState._store.Configuration.Schema, true)
                : "*";

        // The query state has the collection of a compiled query, which isn't set on this instance.
        private string GetIndexTable(Type tIndex)
            => _queryState._store.Configuration.TableNameConvention.GetIndexTable(tIndex, _queryState._collection);

        private string GetDocumentIdTable(IndexJoin indexJoin)
            => indexJoin.IsMapIndex
                ? GetIndexTable(indexJoin.IndexType)
                : GetIndexTable(indexJoin.IndexType) + "_" + _queryState._documentTable;

        private void Page(int count, int skip)
        {
            if (skip > 0)
            {
                _queryState._sqlBuilder.Skip(skip.ToString());
            }

            if (count > 0)
            {
                _queryState._sqlBuilder.Take(count.ToString());
            }
        }

        private void Filter<TIndex>(Expression<Func<TIndex, bool>> predicate) where TIndex : IIndex
        {
            // For<T> hasn't been called already
            if (string.IsNullOrEmpty(_queryState._sqlBuilder.Clause))
            {
                var indexTable = _queryState._store.Configuration.TableNameConvention.GetIndexTable(typeof(TIndex), _collection);

                _queryState.GetBindings().Clear();
                _queryState.AddBinding(typeof(TIndex));

                _queryState._sqlBuilder.Select();
                _queryState._fromTable = indexTable;
                _queryState._sqlBuilder.Table(indexTable, null, _queryState._store.Configuration.Schema);
                _queryState._sqlBuilder.Selector(typeof(TIndex).Name, "DocumentId", _queryState._store.Configuration.Schema);
            }

            var builder = new RentedStringBuilder(Store.SmallBufferSize);
            // if Filter is called, the Document type is implicit so there is no need to filter on TIndex
            ConvertPredicate(builder, predicate.Body);

            _queryState._currentPredicate.Children.Add(new FilterNode(builder.ToString()));
            builder.Dispose();
        }

        /// <summary>
        /// Converts an expression that is not based on a lambda parameter to its atomic constant value.
        /// </summary>
        // Reads the runtime value of an expression without compiling a lambda for the common
        // cases (constants and field/property access on closures or constants). Falls back to
        // compiling only for shapes that aren't handled here. Unlike <see cref="Evaluate"/>, this
        // has no side effects (it doesn't register parameter bindings) and is used when the value
        // is inlined rather than parameterized for a compiled query.
        private static object GetExpressionValue(Expression expression)
        {
            switch (expression.NodeType)
            {
                case ExpressionType.Constant:
                    return ((ConstantExpression)expression).Value;

                case ExpressionType.Convert:
                    return GetExpressionValue(((UnaryExpression)expression).Operand);

                case ExpressionType.MemberAccess:
                    var memberExpression = (MemberExpression)expression;
                    var instance = memberExpression.Expression == null
                        ? null
                        : GetExpressionValue(memberExpression.Expression);

                    switch (memberExpression.Member)
                    {
                        case FieldInfo field:
                            return field.GetValue(instance);
                        case PropertyInfo property:
                            return property.GetValue(instance);
                    }

                    break;
            }

            return Expression.Lambda(expression).Compile().DynamicInvoke();
        }

        private ConstantExpression Evaluate(Expression expression, bool convertValue = true)
        {
            switch (expression.NodeType)
            {
                case ExpressionType.Constant:
                    return (ConstantExpression)expression;

                case ExpressionType.Convert:
                    return Evaluate(((UnaryExpression)expression).Operand);

                case ExpressionType.New:
                    var newExpression = (NewExpression)expression;
                    var arguments = newExpression.Arguments.Select(a => Evaluate(a).Value).ToArray();
                    var value = newExpression.Constructor.Invoke(arguments);
                    return Expression.Constant(value);

                case ExpressionType.Call:
                    var methodExpression = (MethodCallExpression)expression;
                    arguments = methodExpression.Arguments.Select(a => Evaluate(a).Value).ToArray();
                    object obj = null;

                    // Static method?
                    if (methodExpression.Object != null)
                    {
                        obj = Evaluate(methodExpression.Object).Value;
                    }

                    return Expression.Constant(methodExpression.Method.Invoke(obj, arguments));

                case ExpressionType.MemberAccess:
                    var memberExpression = (MemberExpression)expression;

                    if (memberExpression.Member.MemberType == MemberTypes.Field)
                    {
                        // Evaluate the containing object of the Field
                        // i.e. if the expression is "x.Field", then x is evaluated
                        // Don't convert the intermediate expressions, only the final result
                        if (memberExpression.Expression != null)
                        {
                            obj = Evaluate(memberExpression.Expression, false).Value;

                            if (obj == null)
                            {
                                return Expression.Constant(null);
                            }
                        }
                        else
                        {
                            // Static members
                            obj = null;
                        }

                        if (_queryState._trackParameterBindings)
                        {
                            _queryState._parameterBindings ??= new List<Action<object, ISqlBuilder>>();

                            // Create a delegate that will be invoked every time a compiled query is reused,
                            // which will re-evaluate the current node, for the current parameter.
                            var _parameterName = GetParameterName(_queryState._sqlBuilder.Parameters.Count);

                            _queryState._parameterBindings.Add((o, sqlBuilder) =>
                            {
                                var localValue = ((FieldInfo)memberExpression.Member).GetValue(o);

                                sqlBuilder.Parameters[_parameterName] = convertValue ? _dialect.TryConvert(localValue) : localValue;
                            });
                        }

                        value = ((FieldInfo)memberExpression.Member).GetValue(obj);

                        return Expression.Constant(convertValue ? _dialect.TryConvert(value) : value);
                    }
                    else if (memberExpression.Member.MemberType == MemberTypes.Property)
                    {
                        // Evaluate the containing object of the property
                        // i.e. if the expression is "x.Property", then x is evaluated
                        // Don't convert the intermediate expressions, only the final result
                        if (memberExpression.Expression != null)
                        {
                            obj = Evaluate(memberExpression.Expression, false).Value;

                            if (obj == null)
                            {
                                return Expression.Constant(null);
                            }
                        }
                        else
                        {
                            // Static members
                            obj = null;
                        }

                        if (_queryState._trackParameterBindings)
                        {
                            _queryState._parameterBindings ??= new List<Action<object, ISqlBuilder>>();

                            // Create a delegate that will be invoked every time a compiled query is reused,
                            // which will re-evaluate the current node, for the current parameter.
                            var _parameterName = GetParameterName(_queryState._sqlBuilder.Parameters.Count);

                            _queryState._parameterBindings.Add((o, sqlBuilder) =>
                            {
                                var localValue = ((PropertyInfo)memberExpression.Member).GetValue(o);

                                sqlBuilder.Parameters[_parameterName] = convertValue ? _dialect.TryConvert(localValue) : localValue;
                            });
                        }

                        value = ((PropertyInfo)memberExpression.Member).GetValue(obj);

                        return Expression.Constant(convertValue ? _dialect.TryConvert(value) : value);
                    }
                    break;
            }

            // TODO: Detect the code paths that can reach this point, but testing various expression or
            // logging, then enhance this method to take the case into account. This is critical
            // to not have to compile as the performance difference is 100x.
            return Expression.Constant(Expression.Lambda(expression).Compile().DynamicInvoke());
        }

        private static string GetBinaryOperator(Expression expression)
        {
            switch (expression.NodeType)
            {
                case ExpressionType.LessThan:
                    return " < ";
                case ExpressionType.LessThanOrEqual:
                    return " <= ";
                case ExpressionType.GreaterThan:
                    return " > ";
                case ExpressionType.GreaterThanOrEqual:
                    return " >= ";
                case ExpressionType.And:
                case ExpressionType.AndAlso:
                    return " and ";
                case ExpressionType.Or:
                case ExpressionType.OrElse:
                    return " or ";
                case ExpressionType.Equal:
                    return " = ";
                case ExpressionType.NotEqual:
                    return " <> ";
                case ExpressionType.Add:
                    return " + ";
                case ExpressionType.Subtract:
                    return " - ";
                case ExpressionType.Multiply:
                    return " * ";
                case ExpressionType.Divide:
                    return " / ";
            }

            throw new ArgumentException(nameof(expression));
        }

        public void ConvertFragment(IStringBuilder builder, Expression expression)
        {
            if (!IsParameterBased(expression))
            {
                switch (expression.NodeType)
                {
                    case ExpressionType.GreaterThan:
                    case ExpressionType.GreaterThanOrEqual:
                    case ExpressionType.LessThan:
                    case ExpressionType.LessThanOrEqual:
                    case ExpressionType.And:
                    case ExpressionType.Or:
                    case ExpressionType.AndAlso:
                    case ExpressionType.OrElse:
                    case ExpressionType.Equal:
                    case ExpressionType.NotEqual:
                    case ExpressionType.Add:
                    case ExpressionType.Multiply:
                    case ExpressionType.Divide:
                    case ExpressionType.Subtract:
                        // Don't reduce to a single value, just render both ends

                        var binaryExpression = (BinaryExpression)expression;
                        if (binaryExpression.Left is ConstantExpression left1 && binaryExpression.Right is ConstantExpression right1)
                        {
                            AddConstantParameter(left1);

                            builder.Append(GetBinaryOperator(expression));

                            AddConstantParameter(right1);

                            return;
                        }
                        else if (binaryExpression.Left is MemberExpression left2 && binaryExpression.Right is ConstantExpression right2)
                        {
                            AddMemberParameter(left2);

                            builder.Append(GetBinaryOperator(expression));

                            AddConstantParameter(right2);

                            return;
                        }
                        else if (binaryExpression.Left is ConstantExpression left3 && binaryExpression.Right is MemberExpression right3)
                        {
                            AddConstantParameter(left3);

                            builder.Append(GetBinaryOperator(expression));

                            AddMemberParameter(right3);

                            return;
                        }

                        break;
                }

                expression = Evaluate(expression);
            }

            switch (expression.NodeType)
            {
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.Subtract:
                case ExpressionType.Multiply:
                case ExpressionType.Divide:
                    ConvertComparisonBinaryExpression(builder, (BinaryExpression)expression, GetBinaryOperator(expression));
                    break;
                case ExpressionType.And:
                case ExpressionType.AndAlso:
                case ExpressionType.Or:
                case ExpressionType.OrElse:
                    ConvertEqualityBinaryExpression(builder, (BinaryExpression)expression, GetBinaryOperator(expression));
                    break;
                case ExpressionType.Add:
                    var binaryExpression = (BinaryExpression)expression;

                    // Is it supposed to be a concatenation?
                    if (binaryExpression.Left.Type == typeof(string) || binaryExpression.Right.Type == typeof(string))
                    {
                        ConvertConcatenateBinaryExpression(builder, binaryExpression);
                    }
                    else
                    {
                        ConvertComparisonBinaryExpression(builder, binaryExpression, " + ");
                    }
                    break;
                case ExpressionType.Convert:
                    ConvertFragment(builder, ((UnaryExpression)expression).Operand);
                    break;
                case ExpressionType.IsTrue:
                    ConvertFragment(builder, ((UnaryExpression)expression).Operand);
                    break;
                case ExpressionType.IsFalse:
                    builder.Append(" not ");
                    ConvertFragment(builder, ((UnaryExpression)expression).Operand);
                    break;
                case ExpressionType.Not:
                    ConvertFragment(builder, Expression.MakeBinary(ExpressionType.NotEqual, ((UnaryExpression)expression).Operand, Expression.Constant(true)));
                    break;
                case ExpressionType.MemberAccess:
                    var memberExpression = (MemberExpression)expression;
                    var bound = _queryState.GetBindings().Last();

                    if (bound == typeof(Document))
                    {
                        var boundTable = _queryState._store.Configuration.TableNameConvention.GetDocumentTable(_queryState._collection);
                        builder.Append(_queryState._sqlBuilder.FormatColumn(boundTable, memberExpression.Member.Name, _queryState._store.Configuration.Schema));
                    }
                    else
                    {
                        var boundTable = _queryState.GetTypeAlias(bound);
                        builder.Append(_queryState._sqlBuilder.FormatColumn(boundTable, memberExpression.Member.Name, _queryState._store.Configuration.Schema, true));
                    }

                    break;
                case ExpressionType.Constant:
                    AddParameter(builder, ((ConstantExpression)expression).Value);
                    break;
                case ExpressionType.Call:
                    var methodCallExpression = (MethodCallExpression)expression;
                    var methodInfo = methodCallExpression.Method;
                    Action<DefaultQuery, IStringBuilder, ISqlDialect, MethodCallExpression> action;
                    if (MethodMappings.TryGetValue(methodInfo, out action)
                        || (methodInfo.IsGenericMethod && MethodMappings.TryGetValue(methodInfo.GetGenericMethodDefinition(), out action)))
                    {
                        action(this, builder, _dialect, methodCallExpression);
                    }
                    else
                    {
                        throw new ArgumentException("Not supported method: " + methodInfo.Name);
                    }
                    break;
                default:
                    throw new ArgumentException("Not supported expression: " + expression);
            }

            void AddConstantParameter(ConstantExpression expression)
            {
                AddParameter(builder, expression.Value);
            }

            void AddMemberParameter(MemberExpression expression)
            {
                object value = null;

                if (expression.Member.MemberType == MemberTypes.Field)
                {
                    ConstantExpression obj = null;
                    if (expression.Expression != null)
                    {
                        obj = Expression.Constant(Evaluate(expression.Expression).Value) ?? Expression.Constant(null);
                    }

                    value = ((FieldInfo)expression.Member).GetValue(obj.Value);
                }

                builder.Append(_dialect.GetSqlValue(value));
            }
        }

        /// <summary>
        /// Converts an expression that has to be a binary expression. Unary expressions
        /// are converted to a binary expression and evaluated.
        /// </summary>
        public void ConvertPredicate(IStringBuilder builder, Expression expression)
        {
            switch (expression.NodeType)
            {
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.And:
                case ExpressionType.AndAlso:
                case ExpressionType.Or:
                case ExpressionType.OrElse:
                case ExpressionType.Equal:
                case ExpressionType.Not:
                case ExpressionType.NotEqual:
                    ConvertFragment(builder, expression);
                    break;
                case ExpressionType.Call:
                    // A method call is something like x.Name.StartsWith("B") thus it is supposed
                    // to be part of the method mappings
                    ConvertFragment(builder, expression);
                    break;
                case ExpressionType.MemberAccess:
                    ConvertFragment(builder, Expression.Equal(expression, Expression.Constant(true, typeof(bool))));
                    break;
                case ExpressionType.Constant:
                    ConvertFragment(builder, Expression.Equal(expression, Expression.Constant(true, typeof(bool))));
                    break;
                default:
                    throw new ArgumentException("Not supported expression: " + expression);
            }
        }

        /// <summary>
        /// Return true if an expression path is based on the parameter of the predicate.
        /// If false it means the expression should be evaluated, otherwise converted to
        /// its sql equivalent.
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private static bool IsParameterBased(Expression expression)
        {
            switch (expression.NodeType)
            {
                case ExpressionType.Parameter:
                    if (!typeof(IIndex).IsAssignableFrom(expression.Type))
                    {
                        return false;
                    }

                    return true;
                case ExpressionType.Not:
                case ExpressionType.Convert:
                    return true;
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.And:
                case ExpressionType.Or:
                case ExpressionType.AndAlso:
                case ExpressionType.OrElse:
                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.Add:
                case ExpressionType.Multiply:
                case ExpressionType.Divide:
                case ExpressionType.Subtract:
                    var binaryExpression = (BinaryExpression)expression;
                    return IsParameterBased(binaryExpression.Left) || IsParameterBased(binaryExpression.Right);
                case ExpressionType.IsTrue:
                case ExpressionType.IsFalse:
                case ExpressionType.Constant:
                    return false;
                case ExpressionType.Call:
                    var methodCallExpression = (MethodCallExpression)expression;

                    if (methodCallExpression.Object == null)
                    {
                        // Static call
                        return IsParameterBased(methodCallExpression.Arguments[0]);
                    }

                    return IsParameterBased(methodCallExpression.Object);
                case ExpressionType.MemberAccess:
                    var memberExpression = (MemberExpression)expression;

                    if (memberExpression.Expression == null)
                    {
                        // Static method
                        return false;
                    }

                    return IsParameterBased(memberExpression.Expression);
                default:
                    return false;
            }
        }

        private void ConvertComparisonBinaryExpression(IStringBuilder builder, BinaryExpression expression, string operation)
        {
            if (operation == " = " || operation == " <> ")
            {
                // Checking for NULL comparison
                var leftIsNull = IsNull(expression.Left);
                var rightIsNull = IsNull(expression.Right);

                if (leftIsNull && rightIsNull)
                {
                    builder.Append("(");
                    builder.Append(_dialect.GetSqlValue(true));
                    builder.Append(operation);
                    builder.Append(_dialect.GetSqlValue(true));
                    builder.Append(")");
                    return;
                }
                else if (leftIsNull)
                {
                    builder.Append("(");
                    ConvertFragment(builder, expression.Right);
                    builder.Append(operation == " = " ? " IS NULL" : " IS NOT NULL");
                    builder.Append(")");
                    return;
                }
                else if (rightIsNull)
                {
                    builder.Append("(");
                    ConvertFragment(builder, expression.Left);
                    builder.Append(operation == " = " ? " IS NULL" : " IS NOT NULL");
                    builder.Append(")");
                    return;
                }

            }

            builder.Append("(");
            ConvertFragment(builder, expression.Left);
            builder.Append(operation);
            ConvertFragment(builder, expression.Right);
            builder.Append(")");

            bool IsNull(Expression e)
            {
                switch (e.NodeType)
                {
                    case ExpressionType.Constant:
                        return (e as ConstantExpression).Value == null;
                    case ExpressionType.MemberAccess:
                        return !IsParameterBased(e) && Evaluate(e).Value == null;
                }

                return false;
            }
        }

        private void ConvertConcatenateBinaryExpression(IStringBuilder builder, BinaryExpression expression)
        {
            _dialect.Concat(builder, b => ConvertFragment((RentedStringBuilder)b, expression.Left), b => ConvertFragment((RentedStringBuilder)b, expression.Right));
        }

        private void ConvertEqualityBinaryExpression(IStringBuilder builder, BinaryExpression expression, string operation)
        {
            builder.Append("(");
            ConvertPredicate(builder, expression.Left);
            builder.Append(operation);
            ConvertPredicate(builder, expression.Right);
            builder.Append(")");
        }

        private static Expression RemoveUnboxing(Expression e)
        {
            // If an expression is a conversion, extract its body.
            // This is used when an OrderBy expression uses a ValueType but
            // it's automatically using unboxing conversion (to object)

            if (e.NodeType == ExpressionType.Convert)
            {
                return ((UnaryExpression)e).Operand;
            }

            return e;
        }

        private void OrderBy<T>(Expression<Func<T, object>> keySelector)
        {
            var builder = new RentedStringBuilder(Store.SmallBufferSize);
            ConvertFragment(builder, RemoveUnboxing(keySelector.Body));
            _queryState._sqlBuilder.OrderBy(builder.ToString());
            builder.Dispose();
        }

        private void GroupBy<T>(Expression<Func<T, object>> keySelector)
        {
            var builder = new RentedStringBuilder(Store.SmallBufferSize);
            ConvertFragment(builder, RemoveUnboxing(keySelector.Body));
            _queryState._sqlBuilder.GroupBy(builder.ToString());
            builder.Dispose();
        }

        private void ThenBy<T>(Expression<Func<T, object>> keySelector)
        {
            var builder = new RentedStringBuilder(Store.SmallBufferSize);
            ConvertFragment(builder, RemoveUnboxing(keySelector.Body));
            _queryState._sqlBuilder.ThenOrderBy(builder.ToString());
            builder.Dispose();
        }

        private void OrderByDescending<T>(Expression<Func<T, object>> keySelector)
        {
            var builder = new RentedStringBuilder(Store.SmallBufferSize);
            ConvertFragment(builder, RemoveUnboxing(keySelector.Body));
            _queryState._sqlBuilder.OrderByDescending(builder.ToString());
            builder.Dispose();
        }

        private void OrderByRandom()
        {
            _queryState._sqlBuilder.OrderByRandom();
        }

        private void ThenByDescending<T>(Expression<Func<T, object>> keySelector)
        {
            var builder = new RentedStringBuilder(Store.SmallBufferSize);
            ConvertFragment(builder, RemoveUnboxing(keySelector.Body));
            _queryState._sqlBuilder.ThenOrderByDescending(builder.ToString());
            builder.Dispose();
        }

        private void ThenByRandom()
        {
            _queryState._sqlBuilder.ThenOrderByRandom();
        }

        public async Task<int> CountAsync(CancellationToken cancellationToken = default)
        {
            // Commit any pending changes before doing a query (auto-flush)
            await _session.FlushAsync(cancellationToken);

            var connection = await _session.CreateConnectionAsync(cancellationToken);
            var transaction = _session.CurrentTransaction;

            _queryState.FlushFilters();

            var deduplicate = ShouldDeduplicate();

            ISqlBuilder localBuilder = CreateIndexOnlyCountBuilder(deduplicate);

            if (localBuilder == null)
            {
                localBuilder = _queryState._sqlBuilder.Clone();

                // An index query counts the records it returns, while a document query counts distinct documents.
                if (localBuilder.HasJoin && deduplicate && _queryState._rootIndex == null)
                {
                    localBuilder.Selector($"count(distinct {_queryState._sqlBuilder.FormatColumn(_queryState._documentTable, "Id", _queryState._store.Configuration.Schema)})");
                }
                else
                {
                    localBuilder.Selector("count(*)");
                }
            }

            // Clear paging and order when counting 
            localBuilder.ClearOrder();
            localBuilder.ClearGroupBy();
            localBuilder.ClearTrail();
            localBuilder.Skip(null);
            localBuilder.Take(null);

            if (_compiledQuery != null && _queryState._parameterBindings != null)
            {
                foreach (var binding in _queryState._parameterBindings)
                {
                    binding(_compiledQuery, localBuilder);
                }
            }

            var sql = localBuilder.ToSqlString();
            var parameters = PrefixedParameters.FromDictionary(localBuilder.Parameters);
            var key = new WorkerQueryKey(sql, localBuilder.Parameters);

            _session.EnterAsyncExecution();

            try
            {
                return await _session._store.ProduceAsync(key, static (key, state) =>
                {
                    var logger = state.Session._store.Configuration.Logger;

                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.LogDebug(state.Sql);
                    }
                    return YesSqlInstrumentation.ExecuteAsync(
                        new DbOperation(state.Session._store.Configuration, state.Connection, DbOperation.Select, state.Table, state.Sql, state.Session._statistics),
                        (state.Connection, Definition: new CommandDefinition(state.Sql, state.Parameters, state.Transaction, flags: CommandFlags.Buffered, cancellationToken: state.CancellationToken)),
                        static query => query.Connection.ExecuteScalarAsync<int>(query.Definition));
                },
                new { Session = _session, Sql = sql, Parameters = parameters, Connection = connection, Transaction = transaction, Table = _queryState._fromTable, CancellationToken = cancellationToken });
            }
            catch
            {
                // Don't use CancelAsync as we don't want to trigger a thread safety check, it's done in the finally block
                await _session.CancelAsyncInternal();

                throw;
            }
            finally
            {
                _session.ExitAsyncExecution();
            }
        }

        public Task<int> CountAsync()
            => CountAsync(CancellationToken.None);

        /// <summary>
        /// Creates a builder counting the documents of the query from its index tables, without joining the document table,
        /// or returns <see langword="null"/> when the document table is needed.
        /// </summary>
        /// <remarks>
        /// <c>SELECT count(distinct [Document].[Id]) FROM [Document] INNER JOIN [PersonByName] AS [PersonByName_a1] ON [PersonByName_a1].[DocumentId] = [Document].[Id] WHERE [Document].[Type] = @Type AND ...</c>
        /// becomes <c>SELECT count(distinct [PersonByName_a1].[DocumentId]) FROM [PersonByName] AS [PersonByName_a1] WHERE ...</c>,
        /// the other indexes being joined on the DocumentId column of the first one. The count stays distinct as a map index can have
        /// multiple rows for the same document, unless all the indexes declare a single record per document or the query uses
        /// <see cref="IQuery{T}.SkipDeduplication"/>.
        /// </remarks>
        private SqlBuilder CreateIndexOnlyCountBuilder(bool deduplicate)
        {
            var indexJoins = _queryState._indexJoins;

            // A raw SQL filter could reference the document table, so it is kept.
            if (_queryState._noIndexOptimizations ||
                _queryState._documentType == null ||
                _queryState._hasSqlFilters ||
                indexJoins == null ||
                indexJoins.Count == 0)
            {
                return null;
            }

            // The indexes are all inner joined on the same document, so a single one that is exclusive to the queried type is enough.
            var isExclusive = false;

            foreach (var indexJoin in indexJoins)
            {
                if (_session.IsIndexExclusiveTo(indexJoin.IndexType, _queryState._documentType, _queryState._collection))
                {
                    isExclusive = true;
                    break;
                }
            }

            if (!isExclusive)
            {
                return null;
            }

            if (_queryState._sqlBuilder.Clone() is not SqlBuilder builder)
            {
                return null;
            }

            // Only keep the filters of the query, without the condition on the type of the documents.
            builder.ClearWhere();
            builder.WhereAnd(_queryState._filters);
            builder.Parameters.Remove("@Type");

            var schema = _queryState._store.Configuration.Schema;
            var root = indexJoins[0];
            var rootAlias = root.DocumentAlias;

            // FROM [PersonByName] AS [PersonByName_a1]
            builder.Table(GetDocumentIdTable(root), rootAlias, schema);
            builder.ClearJoins();

            foreach (var indexJoin in indexJoins)
            {
                // The first index is in the FROM clause, the others are joined on its DocumentId column.
                JoinIndex(builder, indexJoin, indexJoin == root ? null : rootAlias, "DocumentId", rootAlias);
            }

            builder.Selector(deduplicate ? $"count(distinct {builder.FormatColumn(rootAlias, "DocumentId", schema, true)})" : "count(*)");

            return builder;
        }

        /// <summary>
        /// Returns whether the results and the count of a query with joins need to remove the documents returned several times,
        /// as neither its indexes declare a single record per document nor the query uses <see cref="IQuery{T}.SkipDeduplication"/>.
        /// </summary>
        private bool ShouldDeduplicate()
        {
            return _queryState._deduplicate && !HasSingleRecordPerDocument();
        }

        /// <summary>
        /// Returns whether the joins of the query can't return a document several times. The rows of the joined indexes multiply
        /// for a document, so they all need to have at most one row for it, including an index joined again by Any() or All().
        /// </summary>
        private bool HasSingleRecordPerDocument()
        {
            var indexJoins = _queryState._indexJoins;

            if (_queryState._noIndexOptimizations ||
                indexJoins == null ||
                indexJoins.Count == 0)
            {
                return false;
            }

            var documentType = _queryState._filtersDocumentType ? _queryState._documentType : null;

            foreach (var indexJoin in indexJoins)
            {
                if (!indexJoin.IsMapIndex ||
                    !_session.IsIndexSingleRecord(indexJoin.IndexType, documentType, _queryState._collection))
                {
                    return false;
                }
            }

            return true;
        }

        IQuery<T> IQuery.For<T>(bool filterType)
        {
            _queryState.GetBindings().Clear();
            _queryState.AddBinding(typeof(Document));
            _queryState._documentType = typeof(T);
            _queryState._filtersDocumentType = filterType;

            _queryState._sqlBuilder.Select();
            _queryState._fromTable = _queryState._documentTable;
            _queryState._sqlBuilder.Table(_queryState._documentTable, null, _queryState._store.Configuration.Schema);

            if (filterType)
            {
                _queryState._sqlBuilder.WhereAnd(_queryState._sqlBuilder.FormatColumn(_queryState._documentTable, "Type", _queryState._store.Configuration.Schema) + " = @Type"); // TODO: investigate, this makes the query 3 times slower on sqlite
                _queryState._sqlBuilder.Parameters["@Type"] = _session.Store.TypeNames[typeof(T)];
            }

            return new Query<T>(this);
        }

        IQueryIndex<TIndex> IQuery.ForIndex<TIndex>()
        {
            _queryState.GetBindings().Clear();
            _queryState.AddBinding(typeof(TIndex));
            _queryState._sqlBuilder.Select();
            _queryState._fromTable = _queryState._store.Configuration.TableNameConvention.GetIndexTable(typeof(TIndex), _collection);
            _queryState._sqlBuilder.Table(_queryState._fromTable, _queryState.GetTypeAlias(typeof(TIndex)), _queryState._store.Configuration.Schema);
            _queryState._rootIndex = new IndexJoin(typeof(TIndex), _queryState._bindingName);
            _queryState._rootBridgeJoined = false;

            return new QueryIndex<TIndex>(this);
        }

        IQuery<object> IQuery.Any()
        {
            _queryState.GetBindings().Clear();
            _queryState.AddBinding(typeof(Document));

            _queryState._sqlBuilder.Select();
            _queryState._fromTable = _queryState._documentTable;
            _queryState._sqlBuilder.Table(_queryState._documentTable, null, _queryState._store.Configuration.Schema);
            _queryState._sqlBuilder.Selector("*");
            return new Query<object>(this);
        }

        public class Query<T> : IQuery<T> where T : class
        {
            internal readonly DefaultQuery _query;

            public Query(DefaultQuery query)
            {
                _query = query;
            }

            public string GetTypeAlias(Type type)
            {
                return _query._queryState.GetTypeAlias(type);
            }

            public Task<T> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
            {
                return FirstOrDefaultImpl(cancellationToken);
            }

            protected async Task<T> FirstOrDefaultImpl(CancellationToken cancellationToken = default)
            {
                // Flush any pending changes before doing a query (auto-flush)
                await _query._session.FlushAsync(cancellationToken);

                var connection = await _query._session.CreateConnectionAsync(cancellationToken);
                var transaction = _query._session.CurrentTransaction;

                _query._queryState.FlushFilters();

                if (_query._compiledQuery != null && _query._queryState._parameterBindings != null)
                {
                    foreach (var binding in _query._queryState._parameterBindings)
                    {
                        binding(_query._compiledQuery, _query._queryState._sqlBuilder);
                    }
                }

                _query.Page(1, 0);

                _query._session.EnterAsyncExecution();

                try
                {
                    if (typeof(IIndex).IsAssignableFrom(typeof(T)))
                    {
                        _query._queryState._sqlBuilder.Selector(_query.GetIndexSelector(typeof(T)));
                        var sql = _query._queryState._sqlBuilder.ToSqlString();
                        var key = new WorkerQueryKey(sql, _query._queryState._sqlBuilder.Parameters);
                        return (await _query._session._store.ProduceAsync(key, static (key, state) =>
                        {
                            var logger = state.Query._session._store.Configuration.Logger;

                            if (logger.IsEnabled(LogLevel.Debug))
                            {
                                logger.LogDebug(state.Sql);
                            }
                            return YesSqlInstrumentation.ExecuteAsync(
                                new DbOperation(state.Query._session._store.Configuration, state.Connection, DbOperation.Select, state.Query._queryState._fromTable, state.Sql, state.Query._session._statistics),
                                (state.Connection, Definition: new CommandDefinition(state.Sql, PrefixedParameters.FromDictionary(state.Query._queryState._sqlBuilder.Parameters), state.Transaction, flags: CommandFlags.Buffered, cancellationToken: state.CancellationToken)),
                                static query => query.Connection.QueryAsync<T>(query.Definition));
                        }, new { Query = _query, Sql = sql, Connection = connection, Transaction = transaction, CancellationToken = cancellationToken })).FirstOrDefault();
                    }
                    else
                    {
                        _query._queryState._sqlBuilder.Selector(_query._queryState._documentTable, "*", _query._queryState._store.Configuration.Schema);
                        var sql = _query._queryState._sqlBuilder.ToSqlString();
                        var key = new WorkerQueryKey(sql, _query._queryState._sqlBuilder.Parameters);
                        var document = await _query._session._store.ProduceAsync(key, static (key, state) =>
                        {
                            var logger = state.Query._session._store.Configuration.Logger;

                            if (logger.IsEnabled(LogLevel.Debug))
                            {
                                logger.LogDebug(state.Sql);
                            }

                            return YesSqlInstrumentation.ExecuteAsync(
                                new DbOperation(state.Query._session._store.Configuration, state.Connection, DbOperation.Select, state.Query._queryState._fromTable, state.Sql, state.Query._session._statistics),
                                (state.Connection, Definition: new CommandDefinition(state.Sql, PrefixedParameters.FromDictionary(state.Query._queryState._sqlBuilder.Parameters), state.Transaction, flags: CommandFlags.Buffered, cancellationToken: state.CancellationToken)),
                                static query => query.Connection.QueryFirstOrDefaultAsync<Document>(query.Definition));
                        }, new { Query = _query, Sql = sql, Connection = connection, Transaction = transaction, CancellationToken = cancellationToken });

                        if (document is null)
                        {
                            return default;
                        }

                        // Clone documents returned from ProduceAsync as they might be shared across sessions
                        return _query._session.Get<T>([document.Clone()], _query._collection, _query._queryState._withTracking).FirstOrDefault();
                    }
                }
                catch
                {
                    // Don't use CancelAsync as we don't want to trigger a thread safety check, it's done in the finally block
                    await _query._session.CancelAsyncInternal();

                    throw;
                }
                finally
                {
                    _query._session.ExitAsyncExecution();
                }
            }

            async Task<IReadOnlyList<T>> IQuery<T>.ListAsync(CancellationToken cancellationToken)
            {
                var results = new List<T>();
                await foreach (var item in ListImpl(cancellationToken))
                {
                    results.Add(item);
                }
                return results;
            }

            IAsyncEnumerable<T> IQuery<T>.ToAsyncEnumerable(CancellationToken cancellationToken)
            {
                return ListImpl(cancellationToken);
            }

            internal async IAsyncEnumerable<T> ListImpl([EnumeratorCancellation] CancellationToken cancellationToken)
            {
                // Flush any pending changes before doing a query (auto-flush)
                await _query._session.FlushAsync(cancellationToken);

                var connection = await _query._session.CreateConnectionAsync(cancellationToken);
                var transaction = _query._session.CurrentTransaction;
                var schema = _query._queryState._store.Configuration.Schema;
                var sqlBuilder = _query._queryState._sqlBuilder;

                _query._queryState.FlushFilters();

                if (_query._compiledQuery != null && _query._queryState._parameterBindings != null)
                {
                    foreach (var binding in _query._queryState._parameterBindings)
                    {
                        binding(_query._compiledQuery, sqlBuilder);
                    }
                }

                _query._session.EnterAsyncExecution();

                try
                {
                    if (typeof(IIndex).IsAssignableFrom(typeof(T)))
                    {
                        sqlBuilder.Selector(_query.GetIndexSelector(typeof(T)));

                        // If a page is requested without order add a default one
                        if (!sqlBuilder.HasOrder && sqlBuilder.HasPaging)
                        {
                            sqlBuilder.OrderBy(_query._queryState._sqlBuilder.FormatColumn(_query._queryState.GetTypeAlias(typeof(T)), "Id", schema, true));
                        }

                        var sql = sqlBuilder.ToSqlString();
                        var logger = _query._session._store.Configuration.Logger;

                        if (logger.IsEnabled(LogLevel.Debug))
                        {
                            logger.LogDebug(sql);
                        }

                        // Stream the results without buffering them. The enumeration is driven manually so that
                        // a failure while reading from the database still cancels the session (releasing the
                        // transaction), as 'yield return' cannot be used inside a try/catch block.
                        var enumerable = connection.QueryStreamAsync<T>(new CommandDefinition(sql, PrefixedParameters.FromDictionary(_query._queryState._sqlBuilder.Parameters), transaction, cancellationToken: cancellationToken), cancellationToken);

                        await using var enumerator = enumerable.GetAsyncEnumerator(cancellationToken);

                        // The operation ends with the first row: the rest of the time depends on the consumer.
                        var operation = YesSqlInstrumentation.Start(new DbOperation(_query._session._store.Configuration, connection, DbOperation.Select, _query._queryState._fromTable, sql, _query._session._statistics));

                        while (true)
                        {
                            T item;

                            try
                            {
                                var hasItem = await enumerator.MoveNextAsync();

                                operation.Stop();

                                if (!hasItem)
                                {
                                    break;
                                }

                                item = enumerator.Current;
                            }
                            catch (Exception exception)
                            {
                                operation.Stop(exception);

                                // Don't use CancelAsync as we don't want to trigger a thread safety check, it's done in the finally block
                                await _query._session.CancelAsyncInternal();

                                throw;
                            }

                            yield return item;
                        }
                    }
                    else
                    {
                        // If a page is requested without order add a default one
                        if (!sqlBuilder.HasOrder && sqlBuilder.HasPaging)
                        {
                            sqlBuilder.OrderBy(sqlBuilder.FormatColumn(_query._queryState._documentTable, "Id", schema));
                        }

                        sqlBuilder.Selector(sqlBuilder.FormatColumn(_query._queryState._documentTable, "*", schema));

                        // Group by document id to de-duplicate records if the index has multiple matches for a single document,
                        // unless all the indexes of the query declare a single record per document, or the query disabled it.

                        // Without any join each document can only be returned once, so the query doesn't need to be de-duplicated.
                        // Paged queries are still applied on the document ids only (a deferred join), which some databases
                        // (e.g. SQLite) execute much faster than sorting whole documents.
                        var sql = sqlBuilder.HasJoin
                            ? GetDocumentIdsQuery(group: _query.ShouldDeduplicate())
                            : (sqlBuilder.HasPaging ? GetPagedQuery() : sqlBuilder.ToSqlString());
                        var logger = _query._session._store.Configuration.Logger;

                        if (logger.IsEnabled(LogLevel.Debug))
                        {
                            logger.LogDebug(sql);
                        }

                        List<T> items;

                        var operation = YesSqlInstrumentation.Start(new DbOperation(_query._session._store.Configuration, connection, DbOperation.Select, _query._queryState._fromTable, sql, _query._session._statistics));

                        try
                        {
                            // The documents are read entirely before being returned, so they are buffered by Dapper.
                            var documents = (await connection.QueryAsync<Document>(new CommandDefinition(sql, PrefixedParameters.FromDictionary(_query._queryState._sqlBuilder.Parameters), transaction, flags: CommandFlags.Buffered, cancellationToken: cancellationToken))).AsList();

                            operation.Stop();

                            // The documents are materialized for this query only (they don't go through the shared
                            // query gating), so they don't need to be cloned.
                            items = documents.Count == 0
                                ? []
                                : _query._session.Get<T>(documents, _query._collection, _query._queryState._withTracking).ToList();
                        }
                        catch (Exception exception)
                        {
                            operation.Stop(exception);

                            // Don't use CancelAsync as we don't want to trigger a thread safety check, it's done in the finally block
                            await _query._session.CancelAsyncInternal();

                            throw;
                        }

                        foreach (var item in items)
                        {
                            yield return item;
                        }
                    }
                }
                finally
                {
                    _query._session.ExitAsyncExecution();
                }
            }

            /// <summary>
            /// Applies the filters, the order and the paging on the document ids only, then loads the matching documents. Without
            /// grouping, which is for queries that can't return a document several times, a page can stop as soon as it's full when
            /// a database index serves the order, while still only sorting document ids otherwise.
            /// </summary>
            private string GetDocumentIdsQuery(bool group)
            {
                var schema = _query._queryState._store.Configuration.Schema;
                var sqlBuilder = _query._queryState._sqlBuilder;

                // A page always has an order, so this reads all the documents and there is nothing to sort.
                if (!group && !sqlBuilder.HasOrder)
                {
                    return sqlBuilder.ToSqlString();
                }

                var selector = sqlBuilder.FormatColumn(_query._queryState._documentTable, "Id", schema);

                sqlBuilder.Selector(selector);

                if (group)
                {
                    sqlBuilder.GroupBy(selector);
                }

                var results = group
                    ? _query._dialect.GetAggregateOrders(sqlBuilder.GetSelectors().ToList(), sqlBuilder.GetOrders().ToList())
                    : GetOrders(sqlBuilder.GetOrders().ToList());

                if (sqlBuilder.HasOrder)
                {
                    sqlBuilder.ClearOrder();
                    foreach (var result in results)
                    {
                        sqlBuilder.AddSelector(", ");
                        sqlBuilder.AddSelector(result.aggregate);
                        sqlBuilder.ThenOrderBy(result.alias);
                    }

                    // Add a 0 offset if not offset was specified as it might be required by the RDBMS
                    if (!sqlBuilder.HasPaging)
                    {
                        sqlBuilder.Skip("0");
                    }
                }

                var sql = JoinDocuments(sqlBuilder.ToSqlString());

                if (sqlBuilder.HasOrder)
                {
                    sql += $" ORDER BY {string.Join(", ", results.Select(x => x.alias).ToList())}";
                }

                return sql;
            }

            /// <summary>
            /// Selects the ordered fields with an alias, for the outer query to sort on them too.
            /// </summary>
            private List<(string aggregate, string alias)> GetOrders(List<string> orderBy)
            {
                var results = new List<(string, string)>();

                for (var i = 0; i < orderBy.Count; i++)
                {
                    var order = orderBy[i].AsSpan().Trim();

                    // Each order segment can be a field name, or a punctuation, so we filter out the punctuations
                    if (order.Equals(",", StringComparison.Ordinal) || order.Equals("DESC", StringComparison.Ordinal) || order.Equals("ASC", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var next = i + 1 < orderBy.Count ? orderBy[i + 1].AsSpan().Trim() : default;
                    var alias = _query._dialect.QuoteForAliasName("order_" + (results.Count + 1));
                    var selector = $"{orderBy[i]} AS {alias}";

                    if (next.Equals("DESC", StringComparison.Ordinal) || next.Equals("ASC", StringComparison.Ordinal))
                    {
                        alias += " " + next.ToString();
                    }

                    results.Add((selector, alias));
                }

                return results;
            }

            /// <summary>
            /// Applies the paging on the document ids only, then loads the matching documents. This is for queries without
            /// joins, whose documents can't be duplicated and can only be ordered by columns the outer query has access to.
            /// </summary>
            private string GetPagedQuery()
            {
                var sqlBuilder = _query._queryState._sqlBuilder;

                sqlBuilder.Selector(sqlBuilder.FormatColumn(_query._queryState._documentTable, "Id", _query._queryState._store.Configuration.Schema));

                return $"{JoinDocuments(sqlBuilder.ToSqlString())} ORDER BY {string.Concat(sqlBuilder.GetOrders())}";
            }

            private string JoinDocuments(string documentIdsQuery)
            {
                var schema = _query._queryState._store.Configuration.Schema;
                var sqlBuilder = _query._queryState._sqlBuilder;

                return $"SELECT {sqlBuilder.FormatColumn(_query._queryState._documentTable, "*", schema)} " +
                    $"FROM {sqlBuilder.FormatTable(_query._queryState._documentTable, schema)} " +
                    $"INNER JOIN ({documentIdsQuery}) AS {_query._dialect.QuoteForAliasName("IndexQuery")} ON {sqlBuilder.FormatColumn("IndexQuery", "Id", schema, true)} = {sqlBuilder.FormatColumn(_query._queryState._documentTable, "Id", schema)}";
            }

            IQuery<T> IQuery<T>.Skip(int count)
            {
                if (!_query._queryState._sqlBuilder.HasOrder)
                {
                    _query._queryState._sqlBuilder.OrderBy(_query._queryState._sqlBuilder.FormatColumn(_query._queryState._documentTable, "Id", _query._queryState._store.Configuration.Schema));
                }

                _query._queryState._sqlBuilder.Skip(count.ToString());
                return this;
            }

            IQuery<T> IQuery<T>.Take(int count)
            {
                if (!_query._queryState._sqlBuilder.HasOrder)
                {
                    _query._queryState._sqlBuilder.OrderBy(_query._queryState._sqlBuilder.FormatColumn(_query._queryState._documentTable, "Id", _query._queryState._store.Configuration.Schema));
                }

                _query._queryState._sqlBuilder.Take(count.ToString());
                return this;
            }

            Task<int> IQuery<T>.CountAsync(CancellationToken cancellationToken)
            {
                return _query.CountAsync(cancellationToken);
            }

            IQuery<T> IQuery<T>.Any(params Func<IQuery<T>, IQuery<T>>[] predicates)
            {
                // Scope the currentPredicate so multiple calls will not act on the new predicate.
                var currentPredicate = _query._queryState._currentPredicate;
                var query = ComposeQuery(predicates, new OrNode());
                // Return the currentPredicate to it's previous value, so another method call will act on the previous predicate.
                _query._queryState._currentPredicate = currentPredicate;

                return query;
            }

            async ValueTask<IQuery<T>> IQuery<T>.AnyAsync(params Func<IQuery<T>, ValueTask<IQuery<T>>>[] predicates)
            {
                // Scope the currentPredicate so multiple calls will not act on the new predicate.
                var currentPredicate = _query._queryState._currentPredicate;
                var query = await ComposeQueryAsync(predicates, new OrNode());
                // Return the currentPredicate to it's previous value, so another method call will act on the previous predicate.
                _query._queryState._currentPredicate = currentPredicate;

                return query;
            }

            IQuery<T> IQuery<T>.All(params Func<IQuery<T>, IQuery<T>>[] predicates)
            {
                // Scope the currentPredicate so multiple calls will not act on the new predicate.
                var currentPredicate = _query._queryState._currentPredicate;
                var query = ComposeQuery(predicates, new AndNode());
                // Return the currentPredicate to it's previous value, so another method call will act on the previous predicate.
                _query._queryState._currentPredicate = currentPredicate;

                return query;
            }

            async ValueTask<IQuery<T>> IQuery<T>.AllAsync(params Func<IQuery<T>, ValueTask<IQuery<T>>>[] predicates)
            {
                // Scope the currentPredicate so multiple calls will not act on the new predicate.
                var currentPredicate = _query._queryState._currentPredicate;
                var query = await ComposeQueryAsync(predicates, new AndNode());
                // Return the currentPredicate to it's previous value, so another method call will act on the previous predicate.
                _query._queryState._currentPredicate = currentPredicate;

                return query;
            }

            private Query<T> ComposeQuery(Func<IQuery<T>, IQuery<T>>[] predicates, CompositeNode predicate)
            {
                _query._queryState._currentPredicate.Children.Add(predicate);

                _query._queryState._currentPredicate = predicate;

                foreach (var p in predicates)
                {
                    _query._queryState.StartBinding();

                    p(this);
                }

                return new Query<T>(_query);
            }

            private async ValueTask<IQuery<T>> ComposeQueryAsync(Func<IQuery<T>, ValueTask<IQuery<T>>>[] predicates, CompositeNode predicate)
            {
                _query._queryState._currentPredicate.Children.Add(predicate);

                _query._queryState._currentPredicate = predicate;

                foreach (var p in predicates)
                {
                    _query._queryState.StartBinding();

                    await p(this);
                }

                return new Query<T>(_query);
            }

            IQuery<T, TIndex> IQuery<T>.With<TIndex>()
            {
                _query.Bind<TIndex>();
                return new Query<T, TIndex>(_query);
            }

            IQuery<T> IQuery<T>.With(Type indexType)
            {
                if (!typeof(IIndex).IsAssignableFrom(indexType))
                {
                    throw new ArgumentException("The type must implement IIndex.", nameof(indexType));
                }

                if (!indexType.IsClass)
                {
                    throw new ArgumentException("The type must be a class.", nameof(indexType));
                }

                _query.Bind(indexType);
                return new Query<T>(_query);
            }

            IQuery<T, TIndex> IQuery<T>.With<TIndex>(Expression<Func<TIndex, bool>> predicate)
            {
                _query.Bind<TIndex>();
                _query.Filter(predicate);
                return new Query<T, TIndex>(_query);
            }

            IQuery<T> IQuery<T>.SkipDeduplication()
            {
                _query._queryState._deduplicate = false;
                return new Query<T>(_query);
            }

            IQuery<T> IQuery<T>.NoDuplicates()
            {
                return ((IQuery<T>)this).SkipDeduplication();
            }

            IQuery<T> IQuery<T>.NoIndexOptimizations()
            {
                _query._queryState._noIndexOptimizations = true;
                return new Query<T>(_query);
            }

            IQuery<T> IQuery<T>.AsNoTracking()
            {
                _query._queryState._withTracking = false;
                return this;
            }
        }

        class QueryIndex<T> : Query<T>, IQueryIndex<T> where T : class, IIndex
        {
            // The binding T is joined with. The predicates of Any() and All() join their indexes with new bindings,
            // while their filters on T still use the alias of T.
            private readonly string _bindingName;

            public QueryIndex(DefaultQuery query) : base(query)
            {
                _bindingName = query._queryState._bindingName;
            }

            /// <summary>
            /// Switches to the binding of T, with T as its last bound type for the expressions on T to use its alias,
            /// and returns the current binding to restore.
            /// </summary>
            private string UseBinding()
            {
                var queryState = _query._queryState;
                var bindingName = queryState._bindingName;

                queryState._bindingName = _bindingName;
                _query.Bind<T>();

                return bindingName;
            }

            IQueryIndex<T> IQueryIndex<T>.Any(params Action<IQueryIndex<T>>[] predicates)
            {
                return ComposeIndexQuery(predicates, new OrNode());
            }

            ValueTask<IQueryIndex<T>> IQueryIndex<T>.AnyAsync(params Func<IQueryIndex<T>, ValueTask>[] predicates)
            {
                return ComposeIndexQueryAsync(predicates, new OrNode());
            }

            IQueryIndex<T> IQueryIndex<T>.All(params Action<IQueryIndex<T>>[] predicates)
            {
                return ComposeIndexQuery(predicates, new AndNode());
            }

            ValueTask<IQueryIndex<T>> IQueryIndex<T>.AllAsync(params Func<IQueryIndex<T>, ValueTask>[] predicates)
            {
                return ComposeIndexQueryAsync(predicates, new AndNode());
            }

            /// <summary>
            /// Adds the predicates to a composite predicate, each one joining its indexes with a new binding, on the DocumentId column
            /// of the index the query selects from. The current predicate and binding are then restored, for the next calls to act on
            /// them, and for the query to still select the columns of T.
            /// </summary>
            private QueryIndex<T> ComposeIndexQuery(Action<IQueryIndex<T>>[] predicates, CompositeNode predicate)
            {
                var queryState = _query._queryState;
                var currentPredicate = queryState._currentPredicate;
                var bindingName = queryState._bindingName;

                currentPredicate.Children.Add(predicate);
                queryState._currentPredicate = predicate;

                foreach (var p in predicates)
                {
                    queryState.StartBinding();

                    p(this);
                }

                queryState._currentPredicate = currentPredicate;
                queryState._bindingName = bindingName;

                return this;
            }

            private async ValueTask<IQueryIndex<T>> ComposeIndexQueryAsync(Func<IQueryIndex<T>, ValueTask>[] predicates, CompositeNode predicate)
            {
                var queryState = _query._queryState;
                var currentPredicate = queryState._currentPredicate;
                var bindingName = queryState._bindingName;

                currentPredicate.Children.Add(predicate);
                queryState._currentPredicate = predicate;

                foreach (var p in predicates)
                {
                    queryState.StartBinding();

                    await p(this);
                }

                queryState._currentPredicate = currentPredicate;
                queryState._bindingName = bindingName;

                return this;
            }

            Task<T> IQueryIndex<T>.FirstOrDefaultAsync(CancellationToken cancellationToken)
            {
                return FirstOrDefaultImpl(cancellationToken);
            }

            async Task<IReadOnlyList<T>> IQueryIndex<T>.ListAsync(CancellationToken cancellationToken)
            {
                var results = new List<T>();
                await foreach (var item in ListImpl(cancellationToken))
                {
                    results.Add(item);
                }
                return results;
            }

            IAsyncEnumerable<T> IQueryIndex<T>.ToAsyncEnumerable(CancellationToken cancellationToken)
            {
                return ListImpl(cancellationToken);
            }

            IQueryIndex<T> IQueryIndex<T>.Skip(int count)
            {
                if (count > 0)
                {
                    _query._queryState._sqlBuilder.Skip(count.ToString());
                }
                else
                {
                    _query._queryState._sqlBuilder.Skip(null);
                }

                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.Take(int count)
            {
                if (count > 0)
                {
                    _query._queryState._sqlBuilder.Take(count.ToString());
                }
                else
                {
                    _query._queryState._sqlBuilder.Take(null);
                }

                return this;
            }

            async Task<int> IQueryIndex<T>.CountAsync(CancellationToken cancellationToken)
            {
                return await _query.CountAsync(cancellationToken);
            }

            IQueryIndex<TIndex> IQueryIndex<T>.With<TIndex>()
            {
                _query.Bind<TIndex>();
                return new QueryIndex<TIndex>(_query);
            }

            IQueryIndex<TIndex> IQueryIndex<T>.With<TIndex>(Expression<Func<TIndex, bool>> predicate)
            {
                _query.Bind<TIndex>();
                _query.Filter(predicate);
                return new QueryIndex<TIndex>(_query);
            }

            IQueryIndex<T> IQueryIndex<T>.Where(string sql)
            {
                _query._queryState._currentPredicate.Children.Add(new FilterNode(sql));
                _query._queryState._hasSqlFilters = true;

                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.Where(Func<ISqlDialect, string> sql)
            {
                _query._queryState._currentPredicate.Children.Add(new FilterNode(sql?.Invoke(_query._dialect)));
                _query._queryState._hasSqlFilters = true;

                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.Where(Expression<Func<T, bool>> predicate)
            {
                var bindingName = UseBinding();
                _query.Filter<T>(predicate);
                _query._queryState._bindingName = bindingName;
                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.OrderBy(Expression<Func<T, object>> keySelector)
            {
                var bindingName = UseBinding();
                _query.OrderBy(keySelector);
                _query._queryState._bindingName = bindingName;
                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.OrderByDescending(Expression<Func<T, object>> keySelector)
            {
                var bindingName = UseBinding();
                _query.OrderByDescending(keySelector);
                _query._queryState._bindingName = bindingName;
                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.ThenBy(Expression<Func<T, object>> keySelector)
            {
                var bindingName = UseBinding();
                _query.ThenBy(keySelector);
                _query._queryState._bindingName = bindingName;
                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.ThenByDescending(Expression<Func<T, object>> keySelector)
            {
                var bindingName = UseBinding();
                _query.ThenByDescending(keySelector);
                _query._queryState._bindingName = bindingName;
                return this;
            }

            IQueryIndex<T> IQueryIndex<T>.WithParameter(string name, object value)
            {
                _query._queryState._sqlBuilder.Parameters[name] = value;
                return this;
            }
        }

        class Query<T, TIndex> : Query<T>, IQuery<T, TIndex>
            where T : class
            where TIndex : IIndex
        {
            public Query(DefaultQuery query)
                : base(query)
            {
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.Where(string sql)
            {
                _query.Bind<TIndex>();
                //_query._queryState._currentFilter.Add(sql);

                _query._queryState._currentPredicate.Children.Add(new FilterNode(sql));
                _query._queryState._hasSqlFilters = true;

                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.Where(Func<ISqlDialect, string> sql)
            {
                _query.Bind<TIndex>();
                _query._queryState._currentPredicate.Children.Add(new FilterNode(sql?.Invoke(_query._dialect)));
                _query._queryState._hasSqlFilters = true;
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.WithParameter(string name, object value)
            {
                _query.Bind<TIndex>();
                _query._queryState._sqlBuilder.Parameters[name] = value;
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.Where(Expression<Func<TIndex, bool>> predicate)
            {
                _query.Bind<TIndex>();
                _query.Filter(predicate);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.OrderBy(Expression<Func<TIndex, object>> keySelector)
            {
                _query.Bind<TIndex>();
                _query.OrderBy(keySelector);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.OrderBy(string sql)
            {
                _query.Bind<TIndex>();
                _query._queryState._sqlBuilder.OrderBy(sql);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.ThenBy(Expression<Func<TIndex, object>> keySelector)
            {
                _query.Bind<TIndex>();
                _query.ThenBy(keySelector);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.ThenBy(string sql)
            {
                _query.Bind<TIndex>();
                _query._queryState._sqlBuilder.ThenOrderBy(sql);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.OrderByDescending(Expression<Func<TIndex, object>> keySelector)
            {
                _query.Bind<TIndex>();
                _query.OrderByDescending(keySelector);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.OrderByDescending(string sql)
            {
                _query.Bind<TIndex>();
                _query._queryState._sqlBuilder.OrderByDescending(sql);
                return this;
            }

            public IQuery<T, TIndex> OrderByRandom()
            {
                _query.Bind<TIndex>();
                _query.OrderByRandom();
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.ThenByDescending(Expression<Func<TIndex, object>> keySelector)
            {
                _query.Bind<TIndex>();
                _query.ThenByDescending(keySelector);
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.ThenByDescending(string sql)
            {
                _query.Bind<TIndex>();
                _query._queryState._sqlBuilder.ThenOrderByDescending(sql);
                return this;
            }

            public IQuery<T, TIndex> ThenByRandom()
            {
                _query.Bind<TIndex>();
                _query.ThenByRandom();
                return this;
            }

            IQuery<T, TIndex> IQuery<T, TIndex>.AsNoTracking()
            {
                _query._queryState._withTracking = false;
                return this;
            }
        }
    }

    public static class DefaultQueryExtensions
    {
        public static object Min(this object source)
        {
            return source;
        }

        public static object Max(this object source)
        {
            return source;
        }

        public static object Sum(this object source)
        {
            return source;
        }

        public static object Count(this object source)
        {
            return source;
        }

        public static object Average(this object source)
        {
            return source;
        }

        public static bool IsIn(this object source, IEnumerable values)
        {
            return false;
        }

        public static bool IsNotIn(this object source, IEnumerable values)
        {
            return false;
        }

        /// <summary>
        /// Whether the value matches the specified SQL filter with `%`.
        /// </summary>
        public static bool IsLike(this string source, string filter)
        {
            return false;
        }

        /// <summary>
        /// Whether the value doesn't match the specified SQL filter with `%`.
        /// </summary>
        public static bool IsNotLike(this string source, string filter)
        {
            return false;
        }

        /// <summary>
        /// Whether the value doesn't contain the specified text.
        /// </summary>
        public static bool NotContains(this string source, string text)
        {
            return false;
        }

        /// <summary>
        /// Whether the value matches the specified SQL filter with `%`, considering the case or not whatever the default of the database is.
        /// </summary>
        /// <param name="source">The value to match.</param>
        /// <param name="filter">The SQL filter.</param>
        /// <param name="comparisonType">Whether the case is ignored. The culture is not used.</param>
        public static bool IsLike(this string source, string filter, StringComparison comparisonType)
        {
            return false;
        }

        /// <summary>
        /// Whether the value doesn't match the specified SQL filter with `%`, considering the case or not whatever the default of the database is.
        /// </summary>
        /// <param name="source">The value to match.</param>
        /// <param name="filter">The SQL filter.</param>
        /// <param name="comparisonType">Whether the case is ignored. The culture is not used.</param>
        public static bool IsNotLike(this string source, string filter, StringComparison comparisonType)
        {
            return false;
        }

        /// <summary>
        /// Whether the value doesn't contain the specified text, considering the case or not whatever the default of the database is.
        /// </summary>
        /// <param name="source">The value to match.</param>
        /// <param name="text">The text to find, in which `%` and `_` are matched literally.</param>
        /// <param name="comparisonType">Whether the case is ignored. The culture is not used.</param>
        public static bool NotContains(this string source, string text, StringComparison comparisonType)
        {
            return false;
        }
    }

    public static class DefaultQueryExtensionsIndex
    {
        /// <summary>
        /// Matches all values that are in the specified <see cref="TIndex"/> index, and the specified predicate.
        /// </summary>
        public static bool IsIn<TIndex>(this object source, Expression<Func<TIndex, object>> select, Expression<Func<TIndex, bool>> where)
        {
            return false;
        }

        /// <summary>
        /// Matches all values that are in the specified <see cref="TIndex"/> index.
        /// </summary>
        public static bool IsInAny<TIndex>(this object source, Expression<Func<TIndex, object>> select)
        {
            return false;
        }

        /// <summary>
        /// Matches all values that are not in the specified <see cref="TIndex"/> index, and the specified predicate.
        /// </summary>
        public static bool IsNotIn<TIndex>(this object source, Expression<Func<TIndex, object>> select, Expression<Func<TIndex, bool>> where)
        {
            return false;
        }

        /// <summary>
        /// Matches all values that are not in the specified <see cref="TIndex"/> index.
        /// </summary>
        public static bool IsNotInAny<TIndex>(this object source, Expression<Func<TIndex, object>> select)
        {
            return false;
        }
    }
}
