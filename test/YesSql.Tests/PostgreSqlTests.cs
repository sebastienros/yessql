using Dapper;
using Npgsql;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using YesSql.Provider;
using YesSql.Provider.PostgreSql;
using YesSql.Sql;
using YesSql.Tests.Fixtures;
using YesSql.Tests.Indexes;
using YesSql.Tests.Models;

namespace YesSql.Tests
{
    /// <summary>
    /// Run all tests with a PostgreSQL document storage using Testcontainers.
    /// </summary>
    [Collection("PostgreSql")]
    public class PostgreSqlTests : CoreTests
    {
        private readonly PostgreSqlContainerFixture _fixture;

        public NpgsqlConnectionStringBuilder ConnectionStringBuilder => new NpgsqlConnectionStringBuilder(_fixture.ConnectionString);

        protected override string DecimalColumnDefinitionFormatString => "decimal({0}, {1})";

        public PostgreSqlTests(PostgreSqlContainerFixture fixture, ITestOutputHelper output) : base(output)
        {
            _fixture = fixture;
        }

        protected override IConfiguration CreateConfiguration()
        {
            return new Configuration()
                .UsePostgreSql(ConnectionStringBuilder.ConnectionString, "BabyYoda")
                .SetTablePrefix(TablePrefix)
                .UseBlockIdGenerator()
                .WithThreadSafetyChecks()
                .SetIdentityColumnSize(IdentityColumnSize.Int64);
        }

        protected override string GetIndexColumnsSql(string table, string indexName)
        {
            var quotedTable = _store.Configuration.SqlDialect.QuoteForTableName(table, _store.Configuration.Schema);

            return $"SELECT a.attname::text FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid JOIN pg_attribute a ON a.attrelid = i.indexrelid " +
                $"WHERE i.indrelid = to_regclass('{quotedTable}') AND c.relname = '{indexName}' ORDER BY a.attnum";
        }

        [Fact(Skip = "Postgres locks on the table")]
        public override Task ShouldReadUncommittedRecords()
        {
            return base.ShouldReadUncommittedRecords();
        }

        [Fact]
        public async Task ShouldIndexPropertyKeys()
        {
            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
                {
                    var builder = new SchemaBuilder(_store.Configuration, transaction);

                    await builder.DropMapIndexTableAsync<PropertyIndex>();

                    await transaction.CommitAsync();
                }

                await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
                {
                    var builder = new SchemaBuilder(_store.Configuration, transaction);
                    await builder
                        .CreateMapIndexTableAsync<PropertyIndex>(column => column
                            .Column<string>(nameof(PropertyIndex.Name), col => col.WithLength(4000))
                            .Column<bool>(nameof(PropertyIndex.ForRent))
                            .Column<bool>(nameof(PropertyIndex.IsOccupied))
                            .Column<string>(nameof(PropertyIndex.Location), col => col.WithLength(4000))
                        );

                    await builder
                        .AlterTableAsync(nameof(PropertyIndex), table => table
                            .CreateIndex("IDX_Property", "Name", "ForRent", "IsOccupied", "Location"));

                    await transaction.CommitAsync();
                }
            }

            _store.RegisterIndexes<PropertyIndexProvider>();

            await using var session = _store.CreateSession();
            var property = new Property
            {
                Name = new string('*', 4000),
                IsOccupied = true,
                ForRent = true,
                Location = new string('*', 4000)
            };

            await session.SaveAsync(property);
        }

        [Fact]
        public async Task ShouldCreateHashedIndexKeyName()
        {
            // NB: Postgres will not throw here when the key is too long. It will simply truncate it.
            // This will cause exceptions in other tables when the 'short' key is truncated again.
            await _store.InitializeCollectionAsync("LongCollection");

            await using var connection = _store.Configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(_store.Configuration, transaction);

                await builder.CreateReduceIndexTableAsync<PersonsByNameCol>(column => column
                    .Column<string>(nameof(PersonsByNameCol.Name))
                    .Column<int>(nameof(PersonsByNameCol.Count)),
                    "LongCollection"
                    );

                await transaction.CommitAsync();
            }

            await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(_store.Configuration, transaction);

                await builder.DropReduceIndexTableAsync<PersonsByNameCol>("LongCollection");
                await transaction.CommitAsync();
            }
        }

        [Fact]
        public async Task ShouldMatchCaseOfColumnsIgnoringIt()
        {
            await using var connection = new NpgsqlConnection(ConnectionStringBuilder.ConnectionString);
            await connection.OpenAsync();

            await connection.ExecuteAsync("create extension if not exists citext");

            // The new type is not known by the connections opened before.
            await connection.ReloadTypesAsync();

            var types = new List<string> { "citext" };

            // Nondeterministic collations are supported since PostgreSQL 12.
            if (connection.PostgreSqlVersion.Major >= 12)
            {
                await connection.ExecuteAsync("create collation if not exists yessql_ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false)");
                types.Add("varchar(255) collate yessql_ci");
            }

            var dialect = new PostgreSqlDialect();

            foreach (var type in types)
            {
                await connection.ExecuteAsync($"create temporary table ignore_case (name {type})");
                await connection.ExecuteAsync("insert into ignore_case values ('Bill'), ('BILL'), ('Elon')");

                Assert.Equal(1, await CountAsync("il", StringMatch.Contains));
                Assert.Equal(0, await CountAsync("bi", StringMatch.StartsWith));
                Assert.Equal(1, await CountAsync("%ll", StringMatch.Like));

                await connection.ExecuteAsync("drop table ignore_case");
            }

            Task<int> CountAsync(string text, StringMatch match)
                => connection.ExecuteScalarAsync<int>(
                    $"select count(*) from ignore_case where {dialect.GetMatchCondition("name", "@p0", match, ignoreCase: false, negate: false)}",
                    new { p0 = dialect.GetMatchPattern(text, match, ignoreCase: false) });
        }

        [Fact]
        public async Task ShouldQuoteForeignKeyConstraintsWithNumericPrefix()
        {
            // Test that foreign key constraints are properly quoted when table prefix starts with a digit
            // This addresses: https://github.com/sebastienros/yessql/issues/XXX
            var numericPrefixConfig = new Configuration()
                .UsePostgreSql(ConnectionStringBuilder.ConnectionString, "BabyYoda")
                .SetTablePrefix("1abcd_") // Prefix starting with a digit
                .UseBlockIdGenerator()
                .SetIdentityColumnSize(IdentityColumnSize.Int64);

            using var store = await StoreFactory.CreateAndInitializeAsync(numericPrefixConfig);

            await using var connection = store.Configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            await using (var transaction = await connection.BeginTransactionAsync(store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(store.Configuration, transaction);

                // This should not throw even with a numeric prefix
                await builder.CreateMapIndexTableAsync<PersonByName>(column => column
                    .Column<string>(nameof(PersonByName.SomeName))
                );

                await transaction.CommitAsync();
            }

            // Clean up
            await using (var transaction = await connection.BeginTransactionAsync(store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(store.Configuration, transaction);
                await builder.DropMapIndexTableAsync<PersonByName>();
                await transaction.CommitAsync();
            }
        }
    }
}
