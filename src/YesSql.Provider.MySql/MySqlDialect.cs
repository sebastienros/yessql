using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;
using YesSql.Sql;
using YesSql.Utils;

namespace YesSql.Provider.MySql
{
    /// <summary>
    /// Represents the SQL dialect for MySQL.
    /// </summary>
    public sealed class MySqlDialect : BaseDialect
    {
        private static readonly Dictionary<DbType, string> _columnTypes = new Dictionary<DbType, string>
        {
            {DbType.Guid, "char(36)"},
            {DbType.Binary, "varbinary(8000)"},
            {DbType.Time, "time"},
            {DbType.Date, "datetime"},
            {DbType.DateTime, "datetime" },
            {DbType.DateTime2, "datetime" },
            {DbType.DateTimeOffset, "varchar(255)" },
            {DbType.Boolean, "bit"},
            {DbType.Byte, "tinyint unsigned"},
            {DbType.SByte, "tinyint unsigned"},
            {DbType.Decimal, "decimal({0}, {1})"},
            {DbType.Double, "double"},
            {DbType.Single, "float"},
            {DbType.Int16, "smallint"},
            {DbType.UInt16, "smallint unsigned"},
            {DbType.Int32, "int"},
            {DbType.UInt32, "int unsigned"},
            {DbType.Int64, "bigint"},
            {DbType.UInt64, "bigint unsigned"},
            {DbType.AnsiStringFixedLength, "char"},
            {DbType.AnsiString, "varchar(127)"},
            {DbType.StringFixedLength, "char"},
            {DbType.String, "varchar(255)"},
        };

        private readonly string _caseInsensitiveCollation = "utf8mb4_unicode_520_ci";

        static MySqlDialect()
        {
            _propertyTypes = new Dictionary<Type, DbType>()
            {
                { typeof(object), DbType.Binary },
                { typeof(byte[]), DbType.Binary },
                { typeof(string), DbType.String },
                { typeof(char), DbType.StringFixedLength },
                { typeof(bool), DbType.Boolean },
                { typeof(byte), DbType.Byte },
                { typeof(sbyte), DbType.SByte }, // not supported
                { typeof(short), DbType.Int16 },
                { typeof(ushort), DbType.UInt16 }, // not supported
                { typeof(int), DbType.Int32 },
                { typeof(uint), DbType.UInt32 },
                { typeof(long), DbType.Int64 },
                { typeof(ulong), DbType.UInt64 },
                { typeof(float), DbType.Single },
                { typeof(double), DbType.Double },
                { typeof(decimal), DbType.Decimal },
                { typeof(DateTime), DbType.DateTime },
                { typeof(DateTimeOffset), DbType.DateTimeOffset },
                { typeof(Guid), DbType.Guid },
                { typeof(TimeSpan), DbType.Int64 },

                // Nullable types to prevent extra reflection on common ones
                { typeof(char?), DbType.StringFixedLength },
                { typeof(bool?), DbType.Boolean },
                { typeof(byte?), DbType.Byte },
                { typeof(sbyte?), DbType.Int16 },
                { typeof(short?), DbType.Int16 },
                { typeof(ushort?), DbType.UInt16 },
                { typeof(int?), DbType.Int32 },
                { typeof(uint?), DbType.UInt32 },
                { typeof(long?), DbType.Int64 },
                { typeof(ulong?), DbType.UInt64 },
                { typeof(float?), DbType.Single },
                { typeof(double?), DbType.Double },
                { typeof(decimal?), DbType.Decimal },
                { typeof(DateTime?), DbType.DateTime },
                { typeof(DateTimeOffset?), DbType.DateTimeOffset },
                { typeof(Guid?), DbType.Guid },
                { typeof(TimeSpan?), DbType.Int64 }
            };
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="MySqlDialect"/> class.
        /// </summary>
        public MySqlDialect()
        {
            AddTypeHandler<TimeSpan, long>(x => x.Ticks);
            AddTypeHandler<DateTimeOffset, string>(x => x.ToString("O"));
            Methods.Add("now", new TemplateFunction("UTC_TIMESTAMP()"));
        }

        /// <summary>
        /// Gets the collation used by the filters ignoring the case with a <see cref="StringComparison"/>.
        /// </summary>
        /// <remarks>
        /// It has to be a case-insensitive collation of <c>utf8mb4</c>, which is not verified. It also defines whether the accents
        /// are ignored, e.g. they aren't with <c>utf8mb4_0900_as_ci</c>, which requires MySQL 8.
        /// </remarks>
        /// <value>
        /// The default value is <c>utf8mb4_unicode_520_ci</c>.
        /// </value>
        /// <exception cref="ArgumentException">The name is empty or contains other characters than letters, digits and underscores.</exception>
        public string CaseInsensitiveCollation
        {
            get => _caseInsensitiveCollation;
            init => _caseInsensitiveCollation = ValidateCollation(value);
        }

        /// <inheritdoc />
        public override string Name => "MySql";

        /// <inheritdoc />
        public override string TelemetrySystemName => "mysql";

        /// <inheritdoc />
        public override string DriverTelemetryName => "MySqlConnector";
        /// <inheritdoc />
        public override string IdentitySelectString => "; select LAST_INSERT_ID()";
        /// <inheritdoc />
        public override string IdentityLastId => "LAST_INSERT_ID()";
        /// <inheritdoc />
        public override string IdentityColumnString => "bigint AUTO_INCREMENT primary key";
        /// <inheritdoc />
        public override string LegacyIdentityColumnString => "int AUTO_INCREMENT primary key";
        /// <inheritdoc />
        public override string RandomOrderByClause => "rand()";
        /// <inheritdoc />
        public override bool SupportsIfExistsBeforeTableName => true;

        /// <inheritdoc />
        public override bool SupportsConcurrentIndexCreation => true;

        /// <inheritdoc />
        public override bool SupportsConcurrentIndexCreationInTransaction => true;

        /// <inheritdoc />
        /// <remarks>
        /// The case-sensitivity of <c>LIKE</c> is the one of the collation of the column, unless another one is specified.
        /// <c>upper()</c> isn't used to ignore the case since its result depends on the collation, which can be different
        /// for the column and the parameter. Older collations like <c>utf8mb4_general_ci</c> consider that all the emojis are equal.
        /// </remarks>
        public override string GetMatchCondition(string value, string parameterName, StringMatch match, bool ignoreCase, bool negate)
            => GetLikeCondition(value, "like", parameterName + " collate " + (ignoreCase ? _caseInsensitiveCollation : "utf8mb4_bin"), match, negate);

        /// <inheritdoc />
        public override string GetTypeName(DbType dbType, int? length, byte? precision, byte? scale)
        {
            if (length.HasValue)
            {
                if (dbType == DbType.Binary)
                {
                    if (length < 256)
                    {
                        return "TINYBLOB";
                    }

                    if (length < 65536)
                    {
                        return "BLOB";
                    }

                    if (length < 16777216)
                    {
                        return "MEDIUMBLOB";
                    }

                    return "LONGBLOB";
                }

                if (length.Value > 4000)
                {
                    if (dbType == DbType.String)
                    {
                        // Mysql uses up to 4 bytes per Unicode char depends on Encoding, so 65536/4 and 16MB/4 make sense
                        return length.Value >= 16384 ?
                            length.Value >= 4194304 ? "LONGTEXT" : "MEDIUMTEXT" : "TEXT";
                    }

                    if (dbType == DbType.AnsiString)
                    {
                        // Mysql uses up to 4 bytes per Unicode char depends on Encoding, so 65536/4 and 16MB/4 make sense
                        return length.Value >= 16384 ?
                            length.Value >= 4194304 ? "LONGTEXT" : "MEDIUMTEXT" : "TEXT";
                    }
                }
                else
                {
                    if (dbType == DbType.String)
                    {
                        return "varchar(" + length + ")";
                    }

                    if (dbType == DbType.AnsiString)
                    {
                        return "varchar(" + length + ")";
                    }
                }
            }

            if (_columnTypes.TryGetValue(dbType, out var value))
            {
                if (dbType == DbType.Decimal)
                {
                    value = string.Format(value, precision ?? DefaultDecimalPrecision, scale ?? DefaultDecimalScale);
                }

                return value;
            }

            throw new Exception("DbType not found for: " + dbType);
        }

        /// <inheritdoc />
        public override string FormatKeyName(string name)
        {
            // https://dev.mysql.com/doc/refman/8.0/en/identifier-length.html
            // MySql limits identifiers to 64 char.
            if (name.Length >= 64)
            {
                return HashHelper.HashName("FK_", name);
            }

            return name;
        }

        /// <inheritdoc />
        public override string FormatIndexName(string name)
        {
            // https://dev.mysql.com/doc/refman/8.0/en/identifier-length.html
            // MySql limits identifiers to 64 char.
            if (name.Length >= 64)
            {
                return HashHelper.HashName("IDX_FK_", name);
            }

            return name;
        }        

        /// <inheritdoc />
        public override string GetDropForeignKeyConstraintString(string name)
        {
            return " drop foreign key " + QuoteForColumnName(FormatKeyName(name));
        }

        /// <inheritdoc />
        public override string GetAddForeignKeyConstraintString(string name, string[] srcColumns, string destQuotedTable, string[] destColumns, bool primaryKey)
        {
            var sql = base.GetAddForeignKeyConstraintString(name, srcColumns, destQuotedTable, destColumns, primaryKey);

            var res = new StringBuilder(sql);

            res.Append(" on delete cascade ")
                .Append(" on update cascade ");

            return res.ToString();
        }

        /// <inheritdoc />
        public override string DefaultValuesInsert => "VALUES()";

        /// <inheritdoc />
        public override byte DefaultDecimalPrecision => 65;

        /// <inheritdoc />
        public override byte DefaultDecimalScale => 30;

        /// <inheritdoc />
        public override void Page(ISqlBuilder sqlBuilder, string offset, string limit)
        {
            if (offset != null && limit == null)
            {
                limit = "-1";
            }

            if (limit != null)
            {
                sqlBuilder.Trail(" LIMIT ");

                // c.f. https://stackoverflow.com/questions/255517/mysql-offset-infinite-rows
                sqlBuilder.Trail(limit == "-1" ? "18446744073709551610" : limit);

                if (offset != null)
                {
                    sqlBuilder.Trail(" OFFSET ");
                    sqlBuilder.Trail(offset);
                }
            }
        }

        /// <inheritdoc />
        public override string GetDropIndexString(string indexName, string tableName, string schema)
        {
            // This is dependent on version of MySql < v10.1.4 does not support IF EXISTS
            return "drop index " + QuoteForColumnName(indexName) + " on " + QuoteForTableName(tableName, schema);
        }

        /// <inheritdoc />
        public override string GetIndexExistsSql(string indexName, string tableName, string schema)
        {
            // MySQL has no "create index if not exists", and checking in the same statement would need a user variable,
            // which MySqlConnector rejects by default. Index names are unique per table.
            return "select 1 from information_schema.statistics where table_schema = database() and table_name = " + GetSqlValue(tableName) + " and index_name = " + GetSqlValue(indexName) + " limit 1";
        }

        /// <inheritdoc />
        public override string QuoteForColumnName(string columnName)
        {
            return "`" + columnName + "`";
        }

        /// <inheritdoc />
        public override string QuoteForTableName(string tableName, string schema)
        {
            return "`" + tableName + "`";
        }

        /// <inheritdoc />
        public override string QuoteForAliasName(string aliasName)
        {
            return "`" + aliasName + "`";
        }

        /// <inheritdoc />
        public override void Concat(IStringBuilder builder, params Action<IStringBuilder>[] generators)
        {
            builder.Append("concat(");

            for (var i = 0; i < generators.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(", ");
                }

                generators[i](builder);
            }

            builder.Append(")");
        }

        /// <inheritdoc />
        public override string GetSqlValue(object value)
        {
            if (value == null)
            {
                return "null";
            }

            if (value is TimeSpan span)
            {
                return span.Ticks.ToString(CultureInfo.InvariantCulture);
            }

            return base.GetSqlValue(value);
        }

        /// <inheritdoc />
        public override string GetCreateSchemaString(string schema)
        {
            // MySQL doesn't support schemas

            return null;
        }
    }
}
