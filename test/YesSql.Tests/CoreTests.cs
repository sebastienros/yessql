using Dapper;
using Microsoft.Extensions.Logging.Testing;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using YesSql.Commands;
using YesSql.Filters.Query;
using YesSql.Indexes;
using YesSql.Provider;
using YesSql.Services;
using YesSql.Sql;
using YesSql.Tests.Commands;
using YesSql.Tests.CompiledQueries;
using YesSql.Tests.Indexes;
using YesSql.Tests.Models;

namespace YesSql.Tests
{
    public abstract class CoreTests : IAsyncLifetime
    {
        protected virtual string TablePrefix => "tp";

        protected virtual string DecimalColumnDefinitionFormatString => "DECIMAL({0},{1})";

        /// <summary>
        /// Returns the SQL selecting the columns of an index in their order, or nothing if it doesn't exist.
        /// </summary>
        protected abstract string GetIndexColumnsSql(string table, string indexName);

        protected IStore _store;
        protected static IConfiguration _configuration;

        protected ITestOutputHelper _output;
        protected abstract IConfiguration CreateConfiguration();


        protected CoreTests(ITestOutputHelper output)
        {
            _output = output;
        }

        public virtual async ValueTask InitializeAsync()
        {
            // Create the tables only once
            if (_configuration == null)
            {
                _configuration = CreateConfiguration();

                await CleanDatabaseAsync(_configuration, false);

                _store = await StoreFactory.CreateAndInitializeAsync(_configuration);
                await _store.InitializeCollectionAsync("Col1");
                _store.TypeNames[typeof(Person)] = "People";

                await CoreTests.CreateTablesAsync(_configuration);
            }
            else
            {
                _store = await StoreFactory.CreateAndInitializeAsync(_configuration);
                await _store.InitializeCollectionAsync("Col1");
                _store.TypeNames[typeof(Person)] = "People";
            }

            // Clear the tables for each new test
            await ClearTablesAsync(_configuration);
        }

        public virtual ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        protected void EnableLogging()
        {
            var logger = new ConsoleLogger(_output);
            _store.Configuration.Logger = logger;
        }

        //[DebuggerNonUserCode]
        protected virtual async Task CleanDatabaseAsync(IConfiguration configuration, bool throwOnError)
        {
            // Remove existing tables
            await using var connection = configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            await using var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel);
            var builder = new SchemaBuilder(configuration, transaction, throwOnError);

            await builder.DropReduceIndexTableAsync<ArticlesByDay>();
            await builder.DropReduceIndexTableAsync<AttachmentByDay>();
            await builder.DropMapIndexTableAsync<ArticleByPublishedDate>();
            await builder.DropMapIndexTableAsync<PersonByName>();
            await builder.DropMapIndexTableAsync<CarIndex>();
            await builder.DropMapIndexTableAsync<PersonByNameCol>();
            await builder.DropMapIndexTableAsync<PersonIdentity>();
            await builder.DropMapIndexTableAsync<EmailByAttachment>();
            await builder.DropMapIndexTableAsync<TypesIndex>();

            await builder.DropMapIndexTableAsync<ShapeIndex>();
            await builder.DropMapIndexTableAsync<PersonByAge>();
            await builder.DropMapIndexTableAsync<PersonByNullableAge>();
            await builder.DropMapIndexTableAsync<Binary>();
            await builder.DropMapIndexTableAsync<PublishedArticle>();
            await builder.DropMapIndexTableAsync<PropertyIndex>();
            await builder.DropReduceIndexTableAsync<UserByRoleNameIndex>();

            await builder.DropMapIndexTableAsync<PersonByName>("Col1");
            await builder.DropMapIndexTableAsync<PersonByNameCol>("Col1");
            await builder.DropMapIndexTableAsync<PersonByBothNamesCol>("Col1");
            await builder.DropReduceIndexTableAsync<PersonsByNameCol>("Col1");
            await builder.DropReduceIndexTableAsync<PersonsByNameCol>("LongCollection");

            await builder.DropTableAsync(configuration.TableNameConvention.GetDocumentTable("Col1"));
            await builder.DropTableAsync(configuration.TableNameConvention.GetDocumentTable(""));

            await builder.DropTableAsync(DbBlockIdGenerator.TableName);

            await OnCleanDatabaseAsync(builder, transaction);

            await transaction.CommitAsync();
        }

        protected virtual async Task ClearTablesAsync(IConfiguration configuration)
        {
            async Task DeleteReduceIndexTableAsync<IndexType>(DbConnection connection, string collection = "")
            {
                var indexTable = configuration.TableNameConvention.GetIndexTable(typeof(IndexType), collection);
                var documentTable = configuration.TableNameConvention.GetDocumentTable(collection);

                var bridgeTableName = indexTable + "_" + documentTable;

                try
                {
                    await connection.ExecuteAsync($"DELETE FROM {configuration.SqlDialect.QuoteForTableName(TablePrefix + bridgeTableName, configuration.Schema)}");
                    await connection.ExecuteAsync($"DELETE FROM {configuration.SqlDialect.QuoteForTableName(TablePrefix + indexTable, configuration.Schema)}");
                }
                catch
                {
                }
            }

            async Task DeleteMapIndexTableAsync<IndexType>(DbConnection connection, string collection = "")
            {
                var indexName = typeof(IndexType).Name;
                var indexTable = configuration.TableNameConvention.GetIndexTable(typeof(IndexType), collection);

                try
                {
                    await connection.ExecuteAsync($"DELETE FROM {configuration.SqlDialect.QuoteForTableName(TablePrefix + indexTable, configuration.Schema)}");
                }
                catch { }
            }

            async Task DeleteDocumentTableAsync(DbConnection connection, string collection = "")
            {
                var tableName = configuration.TableNameConvention.GetDocumentTable(collection);

                try
                {
                    await connection.ExecuteAsync($"DELETE FROM {configuration.SqlDialect.QuoteForTableName(TablePrefix + tableName, configuration.Schema)}");
                }
                catch { }
            }

            // Remove existing tables
            await using (var connection = configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                await DeleteReduceIndexTableAsync<ArticlesByDay>(connection);
                await DeleteReduceIndexTableAsync<AttachmentByDay>(connection);
                await DeleteMapIndexTableAsync<ArticleByPublishedDate>(connection);
                await DeleteMapIndexTableAsync<PersonByName>(connection);
                await DeleteMapIndexTableAsync<CarIndex>(connection);
                await DeleteMapIndexTableAsync<PersonByNameCol>(connection);
                await DeleteMapIndexTableAsync<PersonIdentity>(connection);
                await DeleteMapIndexTableAsync<EmailByAttachment>(connection);
                await DeleteMapIndexTableAsync<TypesIndex>(connection);

                await DeleteMapIndexTableAsync<ShapeIndex>(connection);
                await DeleteMapIndexTableAsync<PersonByAge>(connection);
                await DeleteMapIndexTableAsync<PersonByNullableAge>(connection);
                await DeleteMapIndexTableAsync<Binary>(connection);
                await DeleteMapIndexTableAsync<PublishedArticle>(connection);
                await DeleteMapIndexTableAsync<PropertyIndex>(connection);
                await DeleteReduceIndexTableAsync<UserByRoleNameIndex>(connection);

                await DeleteMapIndexTableAsync<PersonByName>(connection, "Col1");
                await DeleteMapIndexTableAsync<PersonByNameCol>(connection, "Col1");
                await DeleteMapIndexTableAsync<PersonByBothNamesCol>(connection, "Col1");
                await DeleteReduceIndexTableAsync<PersonsByNameCol>(connection, "Col1");

                await DeleteDocumentTableAsync(connection, "Col1");
                await DeleteDocumentTableAsync(connection, "");

                //connection.Execute($"DELETE FROM {TablePrefix}{DbBlockIdGenerator.TableName}");

                await OnClearTablesAsync(connection);
            }
        }

        protected virtual Task OnCleanDatabaseAsync(SchemaBuilder builder, DbTransaction transaction)
            => Task.CompletedTask;

        protected virtual Task OnClearTablesAsync(DbConnection connection)
            => Task.CompletedTask;

        public static async Task CreateTablesAsync(IConfiguration configuration)
        {
            await using var connection = configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            await using var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel);
            var builder = new SchemaBuilder(configuration, transaction);

            await builder.CreateReduceIndexTableAsync<ArticlesByDay>(column => column
                .Column<int>(nameof(ArticlesByDay.Count))
                .Column<int>(nameof(ArticlesByDay.DayOfYear))
            );

            await builder.CreateReduceIndexTableAsync<AttachmentByDay>(column => column
                .Column<int>(nameof(AttachmentByDay.Count))
                .Column<int>(nameof(AttachmentByDay.Date))
            );

            await builder.CreateReduceIndexTableAsync<UserByRoleNameIndex>(column => column
                .Column<int>(nameof(UserByRoleNameIndex.Count))
                .Column<string>(nameof(UserByRoleNameIndex.RoleName))
            );

            await builder.CreateMapIndexTableAsync<ArticleByPublishedDate>(column => column
                .Column<DateTime>(nameof(ArticleByPublishedDate.PublishedDateTime))
                .Column<string>(nameof(ArticleByPublishedDate.Title))
            );

            await builder.CreateMapIndexTableAsync<PersonByName>(column => column
                .Column<string>(nameof(PersonByName.SomeName))
            );

            await builder.CreateMapIndexTableAsync<CarIndex>(column => column
                .Column<string>(nameof(CarIndex.Name))
                .Column<Categories>(nameof(CarIndex.Category))
            );

            await builder.CreateMapIndexTableAsync<PersonByNameCol>(column => column
                .Column<string>(nameof(PersonByNameCol.Name))
            );

            await builder.CreateMapIndexTableAsync<PersonIdentity>(column => column
                .Column<string>(nameof(PersonIdentity.Identity))
            );

            await builder.CreateMapIndexTableAsync<PersonByAge>(column => column
                .Column<int>(nameof(PersonByAge.Age))
                .Column<bool>(nameof(PersonByAge.Adult))
                .Column<string>(nameof(PersonByAge.Name))
            );

            await builder.CreateMapIndexTableAsync<ShapeIndex>(column => column
                .Column<string>(nameof(ShapeIndex.Name))
            );

            await builder.CreateMapIndexTableAsync<PersonByNullableAge>(column => column
                .Column<int?>(nameof(PersonByAge.Age), c => c.Nullable())
            );

            await builder.CreateMapIndexTableAsync<PublishedArticle>(column => { });

            await builder.CreateMapIndexTableAsync<EmailByAttachment>(column => column
                .Column<DateTime>(nameof(EmailByAttachment.Date))
                .Column<string>(nameof(EmailByAttachment.AttachmentName))
            );

            await builder.CreateMapIndexTableAsync<PropertyIndex>(column => column
                .Column<string>(nameof(PropertyIndex.Name), col => col.WithLength(767))
                .Column<bool>(nameof(PropertyIndex.ForRent))
                .Column<bool>(nameof(PropertyIndex.IsOccupied))
                .Column<string>(nameof(PropertyIndex.Location), col => col.WithLength(1000))
            );

            await builder.CreateMapIndexTableAsync<Binary>(column => column
                .Column<byte[]>(nameof(Binary.Content1), c => c.WithLength(255))
                .Column<byte[]>(nameof(Binary.Content2), c => c.WithLength(8000))
                .Column<byte[]>(nameof(Binary.Content3), c => c.WithLength(65535))
                .Column<byte[]>(nameof(Binary.Content4), c => c.WithLength(1))
            );

            await builder.CreateMapIndexTableAsync<TypesIndex>(column => column
                .Column<bool>(nameof(TypesIndex.ValueBool))
                //.Column<char>(nameof(TypesIndex.ValueChar))
                .Column<DateTime>(nameof(TypesIndex.ValueDateTime))
                .Column<DateTimeOffset>(nameof(TypesIndex.ValueDateTimeOffset))
                .Column<decimal>(nameof(TypesIndex.ValueDecimal))
                .Column<double>(nameof(TypesIndex.ValueDouble))
                .Column<float>(nameof(TypesIndex.ValueFloat))
                .Column<Guid>(nameof(TypesIndex.ValueGuid))
                .Column<int>(nameof(TypesIndex.ValueInt))
                .Column<long>(nameof(TypesIndex.ValueLong))
                //.Column<sbyte>(nameof(TypesIndex.ValueSByte))
                .Column<short>(nameof(TypesIndex.ValueShort))
                .Column<TimeSpan>(nameof(TypesIndex.ValueTimeSpan))
                //.Column<uint>(nameof(TypesIndex.ValueUInt))
                //.Column<ulong>(nameof(TypesIndex.ValueULong))
                //.Column<ushort>(nameof(TypesIndex.ValueUShort))
                .Column<bool?>(nameof(TypesIndex.NullableBool), c => c.Nullable())
                //.Column<char?>(nameof(TypesIndex.NullableChar), c => c.Nullable())
                .Column<DateTime?>(nameof(TypesIndex.NullableDateTime), c => c.Nullable())
                .Column<DateTimeOffset?>(nameof(TypesIndex.NullableDateTimeOffset), c => c.Nullable())
                .Column<decimal?>(nameof(TypesIndex.NullableDecimal), c => c.Nullable())
                .Column<double?>(nameof(TypesIndex.NullableDouble), c => c.Nullable())
                .Column<float?>(nameof(TypesIndex.NullableFloat), c => c.Nullable())
                .Column<Guid?>(nameof(TypesIndex.NullableGuid), c => c.Nullable())
                .Column<int?>(nameof(TypesIndex.NullableInt), c => c.Nullable())
                .Column<long?>(nameof(TypesIndex.NullableLong), c => c.Nullable())
                //.Column<sbyte?>(nameof(TypesIndex.NullableSByte), c => c.Nullable())
                .Column<short?>(nameof(TypesIndex.NullableShort), c => c.Nullable())
                .Column<TimeSpan?>(nameof(TypesIndex.NullableTimeSpan), c => c.Nullable())
            //.Column<uint?>(nameof(TypesIndex.NullableUInt), c => c.Nullable())
            //.Column<ulong?>(nameof(TypesIndex.NullableULong), c => c.Nullable())
            //.Column<ushort?>(nameof(TypesIndex.NullableUShort), c => c.Nullable())
            );

            await builder.CreateMapIndexTableAsync<PersonByName>(column => column
                .Column<string>(nameof(PersonByName.SomeName)),
                "Col1"
            );

            await builder.CreateMapIndexTableAsync<PersonByNameCol>(column => column
                .Column<string>(nameof(PersonByNameCol.Name)),
                "Col1"
            );

            await builder.CreateMapIndexTableAsync<PersonByBothNamesCol>(column => column
                .Column<string>(nameof(PersonByBothNamesCol.Firstname))
                .Column<string>(nameof(PersonByBothNamesCol.Lastname)),
                "Col1"
            );

            await builder.CreateReduceIndexTableAsync<PersonsByNameCol>(column => column
                .Column<string>(nameof(PersonsByNameCol.Name))
                .Column<int>(nameof(PersonsByNameCol.Count)),
                "Col1"
            );

            await transaction.CommitAsync();
        }

        [Fact]
        public async Task ShouldCreateDatabase()
        {
            await using var session = _store.CreateSession();
            var doc = new Product();
            await session.SaveAsync(doc);
        }

        [Fact]
        public async Task ShouldSaveCustomObject()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person>().CountAsync());
            }
        }

        [Fact]
        public async Task NotCallingCommitShouldCancelTransaction()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.Query<Person>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCancelTransactionAfterFlush()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                await session.FlushAsync();

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(steve);
            }

            await using (var session = _store.CreateSession())
            {
                var total = await session.Query<Person>().CountAsync();

                Assert.Equal(0, total);
            }
        }

        [Fact]
        public async Task ShouldSaveSeveralObjects()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldSaveAnonymousObject()
        {
            await using var session = _store.CreateSession();
            var bill = new
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            var steve = new
            {
                Firstname = "Steve",
                Lastname = "Balmer"
            };

            await session.SaveAsync(bill);
            await session.SaveAsync(steve);

            await session.SaveChangesAsync();
        }

        [Fact]
        public async Task ShouldLoadAnonymousDocument()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Address = new
                    {
                        Street = "1 Microsoft Way",
                        City = "Redmond"
                    }
                };

                await session.SaveAsync(bill);
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                dynamic person = await session.Query().Any().FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", (string)person.Firstname);
                Assert.Equal("Gates", (string)person.Lastname);

                Assert.NotNull(person.Address);
                Assert.Equal("1 Microsoft Way", (string)person.Address.Street);
                Assert.Equal("Redmond", (string)person.Address.City);
            }
        }


        [Fact]
        public async Task ShouldQueryNonExistentResult()
        {
            await using var session = _store.CreateSession();
            var person = await session.Query<Person>().FirstOrDefaultAsync();
            Assert.Null(person);
        }

        [Fact]
        public async Task ShouldUpdateNewDocument()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person { Firstname = "Bill" };

                await session.SaveAsync(bill);

                bill.Lastname = "Gates";

                await session.SaveAsync(bill);
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person>().CountAsync());

                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.Equal("Bill", person.Firstname);
                Assert.Equal("Gates", person.Lastname);
            }
        }

        [Fact]
        public async Task ShouldQueryIndexWithParameter()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person { Firstname = "Bill" };
                await session.SaveAsync(bill);
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.QueryIndex<PersonByName>().Where(d => d.QuoteForColumnName(nameof(PersonByName.SomeName)) + " = @Name").WithParameter("Name", "Bill").FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", (string)person.SomeName);
            }
        }

        [Fact]
        public async Task ShouldAssignMapIndexIdentifiers()
        {
            var indexProvider = new TrackingPersonIndexProvider();
            _store.RegisterIndexes(indexProvider);

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });
                await session.SaveAsync(new Person { Firstname = "Paul" });
                await session.SaveChangesAsync();
            }

            Assert.Equal(3, indexProvider.Indexes.Count);

            await using (var session = _store.CreateSession())
            {
                var indexes = await session.QueryIndex<PersonByName>().ListAsync();

                // The identifiers assigned when the indexes were inserted are the ones stored
                Assert.Equal(
                    indexes.OrderBy(x => x.Id).Select(x => (x.Id, x.SomeName)),
                    indexProvider.Indexes.OrderBy(x => x.Id).Select(x => (x.Id, x.SomeName)));
                Assert.All(indexProvider.Indexes, x => Assert.True(x.Id > 0));
            }
        }

        private sealed class TrackingPersonIndexProvider : IndexProvider<Person>
        {
            public List<PersonByName> Indexes { get; } = [];

            public override void Describe(DescribeContext<Person> context)
            {
                context
                    .For<PersonByName>()
                    .Map(person =>
                    {
                        var index = new PersonByName { SomeName = person.Firstname };
                        Indexes.Add(index);
                        return index;
                    });
            }
        }

        [Fact]
        public async Task ShouldQueryWithPrefixedParameters()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // A custom parameter defined with its prefix, mixed with parameters generated by the query
                var people = await session.Query<Person, PersonByName>(x => x.SomeName != "Paul")
                    .Where(d => d.QuoteForColumnName(nameof(PersonByName.SomeName)) + " = @Name")
                    .WithParameter("@Name", "Steve")
                    .ListAsync();

                Assert.Equal("Steve", Assert.Single(people).Firstname);

                var person = await session.QueryIndex<PersonByName>().Where(d => d.QuoteForColumnName(nameof(PersonByName.SomeName)) + " = @Name").WithParameter("@Name", "Bill").FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", (string)person.SomeName);

                Assert.Equal(1, await session.Query<Person, PersonByName>().Where(d => d.QuoteForColumnName(nameof(PersonByName.SomeName)) + " = @Name").WithParameter("@Name", "Bill").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldMapEnums()
        {
            _store.RegisterIndexes<CarIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Car { Name = "Truck", Category = Categories.Truck });
                await session.SaveAsync(new Car { Name = "Van", Category = Categories.Van });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal("Van", (await session.QueryIndex<CarIndex>(x => x.Category == Categories.Van).FirstOrDefaultAsync()).Name);
                Assert.Equal("Truck", (await session.QueryIndex<CarIndex>(x => x.Category == Categories.Truck).FirstOrDefaultAsync()).Name);

                Assert.Equal("Van", (await session.Query<Car, CarIndex>(x => x.Category == Categories.Van).FirstOrDefaultAsync()).Name);
                Assert.Equal("Truck", (await session.Query<Car, CarIndex>(x => x.Category == Categories.Truck).FirstOrDefaultAsync()).Name);
            }
        }

        [Fact]
        public async Task ShouldApplyIndexFilter()
        {
            _store.RegisterIndexes<PersonWithAIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Alex" });
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "assan" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.QueryIndex<PersonByName>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldJoinMapIndexesInIndexQuery()
        {
            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 30 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 10 });
                await session.SaveAsync(new Person { Firstname = "Paul", Age = 40 });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // Filters on the joined index, which is the one returned.
                var adults = await session.QueryIndex<PersonByName>().With<PersonByAge>(x => x.Adult).OrderBy(x => x.Age).ListAsync();
                Assert.Equal(new[] { "Bill", "Paul" }, adults.Select(x => x.Name));
                Assert.Equal(new[] { 30, 40 }, adults.Select(x => x.Age));

                // Filters on the first index, and returns the joined one.
                var steve = await session.QueryIndex<PersonByName>(x => x.SomeName == "Steve").With<PersonByAge>().FirstOrDefaultAsync();
                Assert.Equal(10, steve.Age);

                Assert.Equal(2, await session.QueryIndex<PersonByName>().With<PersonByAge>(x => x.Adult).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName != "Bill").With<PersonByAge>(x => x.Adult).CountAsync());

                var page = await session.QueryIndex<PersonByName>().With<PersonByAge>().OrderBy(x => x.Age).Skip(1).Take(1).ListAsync();
                Assert.Equal(30, Assert.Single(page).Age);

                var streamed = new List<PersonByAge>();
                await foreach (var item in session.QueryIndex<PersonByName>(x => x.SomeName == "Paul").With<PersonByAge>().ToAsyncEnumerable())
                {
                    streamed.Add(item);
                }

                Assert.Equal(40, Assert.Single(streamed).Age);
            }
        }

        [Fact]
        public async Task ShouldJoinReduceIndexesInIndexQuery()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            var firstDay = new DateTime(2011, 11, 1);
            var secondDay = new DateTime(2011, 11, 2);

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { Title = "a", PublishedUtc = firstDay });
                await session.SaveAsync(new Article { Title = "b", PublishedUtc = firstDay });
                await session.SaveAsync(new Article { Title = "c", PublishedUtc = secondDay });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // From a reduce index to the map index of its documents.
                var firstDayArticles = await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == firstDay.DayOfYear).With<ArticleByPublishedDate>().OrderBy(x => x.Title).ListAsync();
                Assert.Equal(new[] { "a", "b" }, firstDayArticles.Select(x => x.Title));
                Assert.Equal(2, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == firstDay.DayOfYear).With<ArticleByPublishedDate>().CountAsync());

                // From a map index to the reduce index of its documents.
                var day = await session.QueryIndex<ArticleByPublishedDate>(x => x.Title == "c").With<ArticlesByDay>().FirstOrDefaultAsync();
                Assert.Equal(secondDay.DayOfYear, day.DayOfYear);
                Assert.Equal(1, day.Count);

                // A reduce index record is returned for each of its documents.
                var days = await session.QueryIndex<ArticleByPublishedDate>().With<ArticlesByDay>(x => x.DayOfYear == firstDay.DayOfYear).ListAsync();
                Assert.Equal(2, days.Count);
                Assert.All(days, x => Assert.Equal(2, x.Count));
                Assert.Equal(2, await session.QueryIndex<ArticleByPublishedDate>().With<ArticlesByDay>(x => x.DayOfYear == firstDay.DayOfYear).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldFilterIndexQueryWithAnyAndAll()
        {
            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 30 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 10 });
                await session.SaveAsync(new Person { Firstname = "Paul", Age = 70 });
                await session.SaveAsync(new Person { Firstname = "Anna", Age = 15 });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // The records of the first index whose documents match any of the joined indexes.
                IQueryIndex<PersonByName> MinorsOrSeniors() => session.QueryIndex<PersonByName>()
                    .Any(
                        q => q.With<PersonByAge>(x => x.Age < 18),
                        q => q.With<PersonByAge>(x => x.Age > 60));

                var minorsOrSeniors = await MinorsOrSeniors().OrderBy(x => x.SomeName).ListAsync();
                Assert.Equal(new[] { "Anna", "Paul", "Steve" }, minorsOrSeniors.Select(x => x.SomeName));
                Assert.Equal(3, await MinorsOrSeniors().CountAsync());

                // The default order of a page is on the returned index, not on an index joined by a predicate.
                var byId = await MinorsOrSeniors().OrderBy(x => x.Id).ListAsync();
                var page = await MinorsOrSeniors().Skip(1).Take(1).ListAsync();
                Assert.Equal(byId[1].Id, Assert.Single(page).Id);

                // The records whose documents match all the joined indexes.
                IQueryIndex<PersonByName> AdultsUnder60() => session.QueryIndex<PersonByName>()
                    .All(
                        q => q.With<PersonByAge>(x => x.Adult),
                        q => q.With<PersonByAge>(x => x.Age < 60));

                Assert.Equal("Bill", Assert.Single(await AdultsUnder60().ListAsync()).SomeName);
                Assert.Equal("Bill", (await AdultsUnder60().FirstOrDefaultAsync()).SomeName);
                Assert.Equal(1, await AdultsUnder60().CountAsync());

                // A predicate can filter the returned index, and the query can still be filtered on it before and after.
                IQueryIndex<PersonByName> BillOrSeniors() => session.QueryIndex<PersonByName>()
                    .Any(
                        q => q.Where(x => x.SomeName == "Bill"),
                        q => q.With<PersonByAge>(x => x.Age > 60));

                Assert.Equal(new[] { "Bill", "Paul" }, (await BillOrSeniors().OrderBy(x => x.SomeName).ListAsync()).Select(x => x.SomeName));
                Assert.Equal(2, await BillOrSeniors().CountAsync());

                IQueryIndex<PersonByName> Filtered() => session.QueryIndex<PersonByName>(x => x.SomeName != "Paul")
                    .Any(
                        q => q.With<PersonByAge>(x => x.Age < 18),
                        q => q.With<PersonByAge>(x => x.Age > 60))
                    .Where(x => x.SomeName != "Anna");

                Assert.Equal("Steve", Assert.Single(await Filtered().ListAsync()).SomeName);
                Assert.Equal(1, await Filtered().CountAsync());

                // Nested predicates.
                IQueryIndex<PersonByName> Nested() => session.QueryIndex<PersonByName>()
                    .All(
                        q => q.Any(
                            q => q.With<PersonByAge>(x => x.Age < 18),
                            q => q.With<PersonByAge>(x => x.Age > 60)),
                        q => q.Where(x => x.SomeName != "Steve"));

                Assert.Equal(new[] { "Anna", "Paul" }, (await Nested().OrderBy(x => x.SomeName).ListAsync()).Select(x => x.SomeName));
                Assert.Equal(2, await Nested().CountAsync());

                // Asynchronous predicates.
                var minAge = 12;
                var maxAge = 60;

                var asyncAny = await session.QueryIndex<PersonByName>()
                    .AnyAsync(
                        async q =>
                        {
                            var age = await Task.FromResult(minAge);
                            q.With<PersonByAge>(x => x.Age < age);
                        },
                        async q =>
                        {
                            var age = await Task.FromResult(maxAge);
                            q.With<PersonByAge>(x => x.Age > age);
                        });

                Assert.Equal(new[] { "Paul", "Steve" }, (await asyncAny.OrderBy(x => x.SomeName).ListAsync()).Select(x => x.SomeName));

                var asyncAll = await session.QueryIndex<PersonByName>()
                    .AllAsync(
                        async q =>
                        {
                            var age = await Task.FromResult(minAge);
                            q.With<PersonByAge>(x => x.Age > age);
                        },
                        async q =>
                        {
                            var age = await Task.FromResult(maxAge);
                            q.With<PersonByAge>(x => x.Age < age);
                        });

                Assert.Equal(new[] { "Anna", "Bill" }, (await asyncAll.OrderBy(x => x.SomeName).ListAsync()).Select(x => x.SomeName));
            }
        }

        [Fact]
        public async Task ShouldFilterIndexQueryWithAnyAndAllOnReduceIndexes()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            var firstDay = new DateTime(2011, 11, 1);
            var secondDay = new DateTime(2011, 11, 2);
            var thirdDay = new DateTime(2011, 11, 3);

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { Title = "a", PublishedUtc = firstDay });
                await session.SaveAsync(new Article { Title = "b", PublishedUtc = firstDay });
                await session.SaveAsync(new Article { Title = "c", PublishedUtc = secondDay });
                await session.SaveAsync(new Article { Title = "d", PublishedUtc = thirdDay });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // From a map index, with a reduce index joined by each predicate.
                IQueryIndex<ArticleByPublishedDate> FirstOrThirdDay() => session.QueryIndex<ArticleByPublishedDate>()
                    .Any(
                        q => q.With<ArticlesByDay>(x => x.DayOfYear == firstDay.DayOfYear),
                        q => q.With<ArticlesByDay>(x => x.DayOfYear == thirdDay.DayOfYear));

                Assert.Equal(new[] { "a", "b", "d" }, (await FirstOrThirdDay().OrderBy(x => x.Title).ListAsync()).Select(x => x.Title));
                Assert.Equal(3, await FirstOrThirdDay().CountAsync());

                IQueryIndex<ArticleByPublishedDate> BusyDays() => session.QueryIndex<ArticleByPublishedDate>()
                    .All(
                        q => q.With<ArticlesByDay>(x => x.Count > 1),
                        q => q.Where(x => x.Title != "a"));

                Assert.Equal("b", Assert.Single(await BusyDays().ListAsync()).Title);
                Assert.Equal(1, await BusyDays().CountAsync());

                // From a reduce index, with a map index joined by each predicate. A day is returned for each of its matching articles.
                IQueryIndex<ArticlesByDay> DaysOfAOrC() => session.QueryIndex<ArticlesByDay>()
                    .Any(
                        q => q.With<ArticleByPublishedDate>(x => x.Title == "a"),
                        q => q.With<ArticleByPublishedDate>(x => x.Title == "c"));

                var days = await DaysOfAOrC().OrderBy(x => x.DayOfYear).ListAsync();
                Assert.Equal(new[] { firstDay.DayOfYear, secondDay.DayOfYear }, days.Select(x => x.DayOfYear));
                Assert.Equal(new[] { 2, 1 }, days.Select(x => x.Count));
                Assert.Equal(2, await DaysOfAOrC().CountAsync());

                IQueryIndex<ArticlesByDay> BusyDaysWithoutA() => session.QueryIndex<ArticlesByDay>()
                    .All(
                        q => q.With<ArticleByPublishedDate>(x => x.Title != "a"),
                        q => q.Where(x => x.Count > 1));

                Assert.Equal(firstDay.DayOfYear, Assert.Single(await BusyDaysWithoutA().ListAsync()).DayOfYear);
                Assert.Equal(1, await BusyDaysWithoutA().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldMapAsyncIndex()
        {
            _store.RegisterIndexes<PersonAsyncIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person { Firstname = "Bill" };
                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.QueryIndex<PersonByName>().FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", person.SomeName);
            }
        }

        [Fact]
        public async Task ShouldResolveScopedIndexProviders()
        {
            await using (var session = _store.CreateSession())
            {
                session.RegisterIndexes(new ScopedPersonAsyncIndexProvider(1));

                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                session.RegisterIndexes(new ScopedPersonAsyncIndexProvider(2));

                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var count = await session.QueryIndex<PersonByName>().CountAsync();
                var bill1 = await session.QueryIndex<PersonByName>(x => x.SomeName == "Bill1").FirstOrDefaultAsync();
                var bill2 = await session.QueryIndex<PersonByName>(x => x.SomeName == "Bill2").FirstOrDefaultAsync();
                var steve2 = await session.QueryIndex<PersonByName>(x => x.SomeName == "Steve2").FirstOrDefaultAsync();

                Assert.Equal(3, count);
                Assert.NotNull(bill1);
                Assert.NotNull(bill2);
                Assert.NotNull(steve2);
            }
        }

        [Fact]
        public async Task ShouldQueryNullValues()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = null });
                await session.SaveAsync(new Person { Firstname = "a" });
                await session.SaveAsync(new Person { Firstname = "b" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName == null).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByName>(x => x.SomeName != null).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => null == x.SomeName).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByName>(x => null != x.SomeName).CountAsync());
                Assert.Equal(3, await session.QueryIndex<PersonByName>(x => null == null).CountAsync());
                Assert.Equal(0, await session.QueryIndex<PersonByName>(x => null != null).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryNullVariables()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = null });
                await session.SaveAsync(new Person { Firstname = "a" });
                await session.SaveAsync(new Person { Firstname = "b" });

                await session.SaveChangesAsync();
            }

            string nullVariable = null;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName == nullVariable).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByName>(x => x.SomeName != nullVariable).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => nullVariable == x.SomeName).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByName>(x => nullVariable != x.SomeName).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCompareWithConstants()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { Title = TestConstants.Strings.SomeString, PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { Title = TestConstants.Strings.SomeOtherString, PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { Title = TestConstants.Strings.SomeString, PublishedUtc = new DateTime(2011, 11, 2) });
                await session.SaveAsync(new Article { Title = TestConstants.Strings.SomeOtherString, PublishedUtc = new DateTime(2011, 11, 2) });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Article, ArticleByPublishedDate>(x => x.Title == TestConstants.Strings.SomeString).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticleByPublishedDate>(x => x.Title != TestConstants.Strings.SomeString).CountAsync());
                Assert.Equal(4, await session.Query<Article, ArticleByPublishedDate>(x => x.PublishedDateTime < DateTime.UtcNow).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticleByPublishedDate>(x => x.Title != TestConstants.Strings.SomeString && x.PublishedDateTime < DateTime.UtcNow).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryDocumentWithParameter()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person { Firstname = "Bill" };
                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person, PersonByName>().Where(d => d.QuoteForColumnName(nameof(PersonByName.SomeName)) + " = @Name").WithParameter("Name", "Bill").FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", person.Firstname);
            }
        }

        [Fact]
        public async Task ShouldQuoteString()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person { Firstname = "Bill" };
                var steve = new Person { Firstname = "Steve" };
                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var connection = await session.CreateConnectionAsync();
                var dialect = _store.Configuration.SqlDialect;
                var sql = dialect.QuoteForColumnName(nameof(PersonByName.SomeName)) + " = " + dialect.GetSqlValue("Bill");

                var person = await session.Query<Person, PersonByName>().Where(sql).FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", person.Firstname);
            }
        }

        [Fact]
        public async Task ShouldSerializeComplexObject()
        {
            long productId;

            await using (var session = _store.CreateSession())
            {
                var product = new Product
                {
                    Cost = 3.99m,
                    Name = "Milk",
                };

                await session.SaveAsync(product);
                await session.FlushAsync();
                productId = product.Id;

                await session.SaveAsync(new Order
                {
                    Customer = "customers/microsoft",
                    OrderLines =
                        {
                            new OrderLine
                            {
                                ProductId = product.Id,
                                Quantity = 3
                            },
                        }
                });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var prod = await session.GetAsync<Product>(productId);
                Assert.NotNull(prod);
                Assert.Equal("Milk", prod.Name);
            }
        }

        [Fact]
        public async Task ShouldAssignIdWhenSaved()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                Assert.Equal(0, bill.Id);
                await session.SaveAsync(bill);
                Assert.NotEqual(0, bill.Id);

                await session.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task ShouldAutoFlushOnGet()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);
                var newBill = await session.GetAsync<Person>(bill.Id);

                Assert.Same(newBill, bill);

                await session.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task ShouldKeepTrackedOnAutoFlush()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);
                var newBill = await session.GetAsync<Person>(bill.Id);

                Assert.Same(newBill, bill);

                await session.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task NoSavingChangesShouldRollbackAutoFlush()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);
                var newBill = await session.GetAsync<Person>(bill.Id);

                Assert.Same(newBill, bill);
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.Query<Person>().CountAsync());
            }
        }

        [Fact]
        public async Task IdentityMapShouldBeClearedAfterCommit()
        {
            await using var session = _store.CreateSession();
            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await session.SaveAsync(bill);
            var newBill = await session.GetAsync<Person>(bill.Id);

            Assert.Equal(bill, newBill);

            await session.SaveChangesAsync();

            newBill = await session.GetAsync<Person>(bill.Id);

            Assert.NotEqual(bill, newBill);
        }

        [Fact]
        public async Task ShouldNotKeepIdentityMapOnCommitAsync()
        {
            await using var session = _store.CreateSession(false);
            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await session.SaveAsync(bill);
            await session.SaveChangesAsync();

            var newBill = await session.GetAsync<Person>(bill.Id);

            Assert.NotEqual(bill, newBill);
        }

        [Fact]
        public async Task DetachAllRemoveAllEntitiesFromIdentityMap()
        {
            await using var session = _store.CreateSession();
            var p1 = new Person();
            var p2 = new Person();
            var p3 = new Person();

            await session.SaveAsync(p1);
            await session.SaveAsync(p2);
            await session.SaveAsync(p3);

            await session.SaveChangesAsync();

            // SaveChangesAsync should clear the identity mao

            var p1a = await session.GetAsync<Person>(p1.Id);
            var p2a = await session.GetAsync<Person>(p2.Id);
            var p3a = await session.GetAsync<Person>(p3.Id);

            Assert.NotEqual(p1, p1a);
            Assert.NotEqual(p2, p2a);
            Assert.NotEqual(p3, p3a);

            // The identity should be valid as we do only reads

            var p1b = await session.GetAsync<Person>(p1.Id);
            var p2b = await session.GetAsync<Person>(p2.Id);
            var p3b = await session.GetAsync<Person>(p3.Id);

            Assert.Equal(p1a, p1b);
            Assert.Equal(p2a, p2b);
            Assert.Equal(p3a, p3b);

            // Detach should clear specific items

            session.Detach(p1b);

            var p1c = await session.GetAsync<Person>(p1.Id);
            var p2c = await session.GetAsync<Person>(p2.Id);
            var p3c = await session.GetAsync<Person>(p3.Id);

            Assert.NotEqual(p1a, p1c);
            Assert.Equal(p2a, p2c);
            Assert.Equal(p3a, p3c);

            // DetachAll should clear the identity mao

            session.DetachAll();

            var p1d = await session.GetAsync<Person>(p1.Id);
            var p2d = await session.GetAsync<Person>(p2.Id);
            var p3d = await session.GetAsync<Person>(p3.Id);

            Assert.NotEqual(p1a, p1d);
            Assert.NotEqual(p2a, p2d);
            Assert.NotEqual(p3a, p3d);
        }

        [Fact]
        public async Task SavingRefreshedDocument()
        {
            await using var session = _store.CreateSession();
            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await session.SaveAsync(bill);
            await session.SaveChangesAsync();

            var newBill1 = await session.GetAsync<Person>(bill.Id);
            await session.SaveAsync(newBill1);
            await session.SaveChangesAsync();

            // IdentityMap is cleared after SaveChangesAsync so we should get a new instance
            var newBill2 = await session.GetAsync<Person>(bill.Id);

            // This should be no-op because newBill1 is tracked
            await session.SaveAsync(newBill2);

            // Saving an object whose id is already in the identity map should throw an exception
            // since it shows that two objects representing the same document, with potentially
            // different changes, would be stored, so some changes would be lost.

            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync(newBill1));
        }

        [Fact]
        public async Task CountAsync_WhenCalledAfterListAsync_ReturnCorrectTotal()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                var mike = new Person
                {
                    Firstname = "Mike",
                    Lastname = "Alhayek"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(mike);

                await session.SaveChangesAsync();

                var query = session.Query<Person, PersonByName>().OrderBy(x => x.DocumentId).Skip(1).Take(1);

                var records = await query.ListAsync();

                Assert.Equal(2, await query.CountAsync());

                Assert.Single(records);

                Assert.Equal("Mike", records.First().Firstname);
            }
        }

        [Fact]
        public async Task ShouldUpdateAutoFlushedIndex()
        {
            // When auto-flush is called on an entity
            // its indexes should be updated on the actual commit

            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                // This query triggers an auto-flush

                Assert.Equal(1, await session.Query<Person, PersonByName>().CountAsync());

                bill.Firstname = "Bill2";
                await session.SaveAsync(bill);

                Assert.Equal(1, await session.Query<Person, PersonByName>().Where(x => x.SomeName == "Bill2").CountAsync());

                bill.Firstname = "Bill3";
                await session.SaveAsync(bill);

                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>().Where(x => x.SomeName == "Bill3").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryBoolean()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Adult && x.Adult).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Adult).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Adult == true).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => !x.Adult).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Adult == false).CountAsync());

                var firstname = "Bill";
                Assert.NotNull(await session.Query<Person, PersonByAge>().Where(x => x.Name == "Bill" && x.Adult == true).FirstOrDefaultAsync());
                Assert.NotNull(await session.Query<Person, PersonByAge>().Where(x => x.Name == firstname && x.Adult == true).FirstOrDefaultAsync());

                // bool && IsIn
                Assert.Null(await session.Query<Person, PersonByAge>().Where(x => x.Adult && x.Name.IsIn(Array.Empty<string>())).FirstOrDefaultAsync());
                Assert.NotNull(await session.Query<Person, PersonByAge>().Where(x => x.Adult && x.Name.IsIn(new[] { "Bill" })).FirstOrDefaultAsync());
                Assert.NotNull(await session.Query<Person, PersonByAge>().Where(x => x.Adult && x.Name.IsIn(new[] { "Bill", "Steve" })).FirstOrDefaultAsync());

                Assert.NotNull(await session.Query<Person, PersonByAge>().Where(x => x.Age.IsIn(new[] { 12 })).FirstOrDefaultAsync());
                Assert.Null(await session.Query<Person, PersonByAge>().Where(x => x.Age.IsIn(new[] { 1, 2, 3 }.Cast<object>())).FirstOrDefaultAsync());

                // IsNotIn
                Assert.Null(await session.Query<Person, PersonByAge>().Where(x => x.Age.IsNotIn(new[] { 12, 50 })).FirstOrDefaultAsync());
                Assert.NotNull(await session.Query<Person, PersonByAge>().Where(x => x.Age.IsNotIn(new[] { 1, 2, 3 }.Cast<object>())).FirstOrDefaultAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryWithCompiledQueries()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                var eilon = new Person
                {
                    Firstname = "Eilon",
                    Lastname = "Lipton",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);
                await session.SaveAsync(eilon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.ExecuteQuery(new PersonByNameOrAgeQuery(50, null)).CountAsync());
                Assert.Equal(2, await session.ExecuteQuery(new PersonByNameOrAgeQuery(12, null)).CountAsync());
                Assert.Equal(0, await session.ExecuteQuery(new PersonByNameOrAgeQuery(10, null)).CountAsync());

                Assert.Equal(3, await session.ExecuteQuery(new PersonByNameOrAgeQuery(12, "Bill")).CountAsync());
                Assert.Equal(2, await session.ExecuteQuery(new PersonByNameOrAgeQuery(50, "Elon")).CountAsync());
                Assert.Equal(2, await session.ExecuteQuery(new PersonByNameOrAgeQuery(50, "Eilon")).CountAsync());
                Assert.Equal(0, await session.ExecuteQuery(new PersonByNameOrAgeQuery(10, "Mark")).CountAsync());

                Assert.Single(await session.ExecuteQuery(new PersonByNameOrAgeQuery(50, null)).ListAsync());
                Assert.Single(await session.ExecuteQuery(new PersonByNameOrAgeQuery(50, null)).ListAsync());
                Assert.Empty(await session.ExecuteQuery(new PersonByNameOrAgeQuery(10, null)).ListAsync());

                Assert.Equal("Bill", (await session.ExecuteQuery(new PersonByNameOrAgeQuery(50, null)).FirstOrDefaultAsync()).Firstname);
            }
        }

        [Fact]
        public async Task ShouldOrderCompiledQueries()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.ExecuteQuery(new PersonOrderedAscQuery()).ListAsync();

                Assert.Equal("Elon", results.ElementAt(0).Firstname);
                Assert.Equal("Bill", results.ElementAt(1).Firstname);
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.ExecuteQuery(new PersonOrderedDescQuery()).ListAsync();

                Assert.Equal("Bill", results.ElementAt(0).Firstname);
                Assert.Equal("Elon", results.ElementAt(1).Firstname);
            }
        }

        [Fact]
        public async Task ShouldPageCompiledQueries()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 10; i++)
                {
                    await session.SaveAsync(new Person
                    {
                        Firstname = "Bill",
                        Lastname = "Gates",
                        Age = i
                    });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.ExecuteQuery(new PersonPagedQuery()).ListAsync();

                Assert.Single(results);
            }
        }

        [Fact]
        public virtual async Task ShouldRunCompiledQueriesConcurrently()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            var concurrency = 20;
            var MaxTransactions = 10000;

            var counter = 0;
            var stopping = false;

            var tasks = Enumerable.Range(1, concurrency).Select(i => Task.Run(async () =>
            {
                while (!stopping && Interlocked.Add(ref counter, 1) < MaxTransactions)
                {
                    await using (var session = _store.CreateSession())
                    {
                        Assert.Equal(2, await session.ExecuteQuery(new PersonByNameOrAgeQuery(0, "Bill")).CountAsync());
                    }
                }
            })).ToList();

            tasks.Add(Task.Delay(TimeSpan.FromSeconds(5)));

            await Task.WhenAny(tasks);

            // Flushing tasks
            stopping = true;
            await Task.WhenAll(tasks);
        }

        [Fact]
        public async Task ShouldNotLeakPagingBetweenQueries()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                var eilon = new Person
                {
                    Firstname = "Eilon",
                    Lastname = "Lipton",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);
                await session.SaveAsync(eilon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(12, (await session.ExecuteQuery(new PersonByNameOrAgeQuery(12, null)).FirstOrDefaultAsync()).Age);
                Assert.Equal(2, (await session.ExecuteQuery(new PersonByNameOrAgeQuery(12, null)).ListAsync()).Count());
            }
        }

        [Fact]
        public async Task ShouldSupportAsyncEnumerable()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                var eilon = new Person
                {
                    Firstname = "Eilon",
                    Lastname = "Lipton",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);
                await session.SaveAsync(eilon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = new List<Person>();

                await foreach (var person in session.ExecuteQuery(new PersonByNameOrAgeQuery(12, null)).ToAsyncEnumerable())
                {
                    results.Add(person);
                }

                Assert.Equal(2, results.Count);
            }
        }

        [Fact]
        public async Task ShouldQueryInnerSelect()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsIn<PersonByName>(y => y.SomeName, y => y.SomeName.StartsWith('B') || y.SomeName.StartsWith('C'))).CountAsync());
                Assert.Equal(2, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsIn<PersonByName>(y => y.SomeName, y => y.SomeName.StartsWith('B') || y.SomeName.Contains("lo"))).CountAsync());

                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsNotIn<PersonByName>(y => y.SomeName, y => y.SomeName.StartsWith('B') || y.SomeName.StartsWith('C'))).CountAsync());
                Assert.Equal(0, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsNotIn<PersonByName>(y => y.SomeName, y => y.SomeName.StartsWith('B') || y.SomeName.Contains("lo"))).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryInnerSelectWithNoPredicates()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsInAny<PersonByName>(y => y.SomeName)).CountAsync());
                Assert.Equal(0, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsNotInAny<PersonByName>(y => y.SomeName)).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryInnerSelectWithUnaryPredicate()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsIn<PersonByName>(y => y.SomeName, y => true)).CountAsync());
                Assert.Equal(0, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsNotIn<PersonByName>(y => y.SomeName, y => true)).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldConcatenateMembers()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => x.Name + x.Name == "BillBill").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => x.Name + " " + x.Name == "Bill Bill").CountAsync());
                Assert.Equal(0, await session.Query<Person, PersonByAge>().Where(x => x.Name + " " + x.Name == "Foo").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => (x.Name + x.Name).Contains("Bill")).CountAsync());

                // Concat method
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => string.Concat(x.Name, x.Name) == "BillBill").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => string.Concat(x.Name, x.Name, x.Name) == "BillBillBill").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => string.Concat(x.Name, x.Name, x.Name, x.Name) == "BillBillBillBill").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryWithLike()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsLike("%l%")).CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => x.Name.IsNotLike("%B%")).CountAsync());

                Assert.Equal(2, await session.Query<Person, PersonByAge>().Where(x => x.Name.Contains('l')).CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>().Where(x => x.Name.NotContains("B")).CountAsync());
            }
        }

        [Theory]
        [InlineData(StringComparison.CurrentCulture, false)]
        [InlineData(StringComparison.CurrentCultureIgnoreCase, true)]
        [InlineData(StringComparison.InvariantCulture, false)]
        [InlineData(StringComparison.InvariantCultureIgnoreCase, true)]
        [InlineData(StringComparison.Ordinal, false)]
        [InlineData(StringComparison.OrdinalIgnoreCase, true)]
        public async Task ShouldFilterWithStringComparison(StringComparison comparison, bool ignoreCase)
        {
            await SavePersonsByAgeAsync("Bill", "BILL", "Elon");

            await using var session = _store.CreateSession();

            Assert.Equal(ignoreCase ? 2 : 1, await CountAsync(x => x.Name.Contains("il", comparison)));
            Assert.Equal(ignoreCase ? 2 : 0, await CountAsync(x => x.Name.Contains('b', comparison)));
            Assert.Equal(ignoreCase ? 2 : 0, await CountAsync(x => x.Name.StartsWith("bi", comparison)));
            Assert.Equal(ignoreCase ? 2 : 1, await CountAsync(x => x.Name.EndsWith("LL", comparison)));
            Assert.Equal(ignoreCase ? 1 : 3, await CountAsync(x => x.Name.NotContains("bill", comparison)));
            Assert.Equal(ignoreCase ? 2 : 1, await CountAsync(x => x.Name.IsLike("B_l%", comparison)));
            Assert.Equal(ignoreCase ? 1 : 2, await CountAsync(x => x.Name.IsNotLike("B_l%", comparison)));

#if NET11_0_OR_GREATER
            Assert.Equal(ignoreCase ? 2 : 0, await CountAsync(x => x.Name.StartsWith('b', comparison)));
            Assert.Equal(ignoreCase ? 2 : 1, await CountAsync(x => x.Name.EndsWith('L', comparison)));
#endif

            // The text is matched at the expected position.
            Assert.Equal(0, await CountAsync(x => x.Name.StartsWith("ill", comparison)));
            Assert.Equal(0, await CountAsync(x => x.Name.EndsWith("Bil", comparison)));

            Task<int> CountAsync(Expression<Func<PersonByAge, bool>> predicate)
                => session.Query<Person, PersonByAge>().Where(predicate).CountAsync();
        }

        [Theory]
        [InlineData(StringComparison.Ordinal)]
        [InlineData(StringComparison.OrdinalIgnoreCase)]
        public async Task ShouldMatchWildcardsLiterallyWithStringComparison(StringComparison comparison)
        {
            // Wildcards and escape characters of the different databases
            string[] specials = ["%", "_", "*", "?", "[", "]", "[x]", "!", "\\", "'", "^", "-"];

            await SavePersonsByAgeAsync([.. specials.Select(x => "a" + x + "b"), "ab", "axb", "axxb"]);

            await using var session = _store.CreateSession();

            foreach (var special in specials)
            {
                // "[" and "]" are also in "[x]"
                string[] expected = [.. specials.Where(x => x.Contains(special)).Select(x => "a" + x + "b").Order()];

                Assert.Equal(expected, await GetNamesAsync(x => x.Name.Contains(special, comparison)));
                Assert.Equal(["a" + special + "b"], await GetNamesAsync(x => x.Name.StartsWith("a" + special + "b", comparison)));
                Assert.Equal(["a" + special + "b"], await GetNamesAsync(x => x.Name.EndsWith("a" + special + "b", comparison)));
                Assert.Equal(specials.Length + 3 - expected.Length, (await GetNamesAsync(x => x.Name.NotContains(special, comparison))).Length);
            }

            async Task<string[]> GetNamesAsync(Expression<Func<PersonByAge, bool>> predicate)
                => [.. (await session.QueryIndex(predicate).ListAsync()).Select(x => x.Name).Order()];
        }

        /// <summary>
        /// The collations, case-sensitive or not, of the columns used by <see cref="ShouldMatchWhateverTheCollation"/>.
        /// </summary>
        protected virtual string[] Collations => [""];

        [Fact]
        public async Task ShouldMatchWhateverTheCollation()
        {
            var sqlDialect = _store.Configuration.SqlDialect;
            var dialect = (IStringComparisonDialect)sqlDialect;
            var table = sqlDialect.QuoteForTableName(TablePrefix + "Collations", _store.Configuration.Schema);
            var column = sqlDialect.QuoteForColumnName("Name");

            await using var connection = _store.Configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            foreach (var collation in Collations)
            {
                await connection.ExecuteAsync($"drop table if exists {table}");
                await connection.ExecuteAsync($"create table {table} ({column} varchar(255){collation})");

                try
                {
                    await connection.ExecuteAsync($"insert into {table} ({column}) values ('Bill'), ('BILL'), ('Elon')");

                    Assert.Equal(2, await CountAsync("bi", StringMatch.StartsWith, ignoreCase: true));
                    Assert.Equal(2, await CountAsync("ll", StringMatch.EndsWith, ignoreCase: true));
                    Assert.Equal(2, await CountAsync("B_l%", StringMatch.Like, ignoreCase: true));
                    Assert.Equal(1, await CountAsync("il", StringMatch.Contains, ignoreCase: true, negate: true));

                    Assert.Equal(0, await CountAsync("bi", StringMatch.StartsWith, ignoreCase: false));
                    Assert.Equal(1, await CountAsync("ll", StringMatch.EndsWith, ignoreCase: false));
                    Assert.Equal(1, await CountAsync("B_l%", StringMatch.Like, ignoreCase: false));
                    Assert.Equal(2, await CountAsync("il", StringMatch.Contains, ignoreCase: false, negate: true));
                }
                finally
                {
                    await connection.ExecuteAsync($"drop table {table}");
                }
            }

            Task<int> CountAsync(string text, StringMatch match, bool ignoreCase, bool negate = false)
                => connection.ExecuteScalarAsync<int>(
                    $"select count(*) from {table} where {dialect.GetMatchCondition(column, "@p0", match, ignoreCase, negate)}",
                    new { p0 = dialect.GetMatchPattern(text, match, ignoreCase) });
        }

        [Fact]
        public async Task ShouldIgnoreCaseOfNonAsciiCharacters()
        {
            await SavePersonsByAgeAsync("\u0418\u0432\u0430\u043D"); // Cyrillic "Ivan"

            await using var session = _store.CreateSession();

            var lower = "\u0438\u0432\u0430\u043D";
            var upper = "\u0418\u0432\u0430\u043D";

            // SQLite only knows about the case of ASCII characters.
            var expected = _store.Configuration.SqlDialect.Name == "Sqlite" ? 0 : 1;

            Assert.Equal(expected, await session.QueryIndex<PersonByAge>(x => x.Name.Contains(lower, StringComparison.OrdinalIgnoreCase)).CountAsync());
            Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Name.Contains(upper, StringComparison.OrdinalIgnoreCase)).CountAsync());
            Assert.Equal(0, await session.QueryIndex<PersonByAge>(x => x.Name.Contains(lower, StringComparison.Ordinal)).CountAsync());
            Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Name.Contains(upper, StringComparison.Ordinal)).CountAsync());
        }

        [Theory]
        [InlineData(StringComparison.Ordinal)]
        [InlineData(StringComparison.OrdinalIgnoreCase)]
        public async Task ShouldMatchEmojisWithStringComparison(StringComparison comparison)
        {
            // Some collations ignore the characters outside of the basic multilingual plane, or consider that they are equal.
            var sushi = "\U0001F363";
            var beer = "\U0001F37A";

            await SavePersonsByAgeAsync("a" + sushi + "b", "a" + beer + "b", "Bill");

            await using var session = _store.CreateSession();

            Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Name.Contains(sushi, comparison)).CountAsync());
            Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Name.StartsWith("a" + sushi, comparison)).CountAsync());
            Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Name.NotContains(sushi, comparison)).CountAsync());
        }

        [Fact]
        public async Task ShouldCombineFiltersWithStringComparison()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await SavePersonsByAgeAsync("Bill", "BILL", "Elon");

            await using var session = _store.CreateSession();

            // The parameters of the other filters are not changed.
            Assert.Equal(3, await session.Query<Person, PersonByAge>(x => (x.Name == "Elon" || x.Name.StartsWith("bi", StringComparison.OrdinalIgnoreCase)) && x.Name != "Steve").CountAsync());

            // Not a direct column
            Assert.Equal(2, await session.Query<Person, PersonByAge>(x => (x.Name + "-" + x.Name).Contains("l-b", StringComparison.OrdinalIgnoreCase)).CountAsync());
            Assert.Equal(0, await session.Query<Person, PersonByAge>(x => (x.Name + "-" + x.Name).Contains("l-b", StringComparison.Ordinal)).CountAsync());

            // In a sub query
            Assert.Equal(2, await session.Query<Person, PersonByAge>(x => x.Name.IsIn<PersonByName>(y => y.SomeName, y => y.SomeName.StartsWith("b", StringComparison.OrdinalIgnoreCase))).CountAsync());
        }

        [Fact]
        public async Task ShouldReuseCompiledQueryWithStringComparison()
        {
            await SavePersonsByAgeAsync("Bill", "BILL", "Elon", "50%", "500");

            await using var session = _store.CreateSession();

            foreach (var (text, ignoreCase, matchCase) in new[] { ("il", 2, 1), ("LO", 1, 0), ("0%", 1, 1), ("IL", 2, 1) })
            {
                Assert.Equal(ignoreCase, await session.ExecuteQuery(new PersonContainsIgnoreCaseQuery(text)).CountAsync());
                Assert.Equal(ignoreCase, (await session.ExecuteQuery(new PersonContainsIgnoreCaseQuery(text)).ListAsync()).Count());
                Assert.Equal(matchCase, await session.ExecuteQuery(new PersonContainsQuery(text)).CountAsync());
            }

            // The SQL and values that would not be evaluated again
            Assert.Throws<NotSupportedException>(() => session.ExecuteQuery(new PersonContainsComparisonQuery("il", StringComparison.Ordinal)));
            Assert.Throws<NotSupportedException>(() => session.ExecuteQuery(new PersonContainsTrimQuery("il")));
        }

        [Fact]
        public async Task ShouldRejectInvalidFiltersWithStringComparison()
        {
            await using var session = _store.CreateSession();

            string text = null;

            Assert.Throws<ArgumentNullException>(() => session.QueryIndex<PersonByAge>(x => x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)));
            Assert.Throws<NotSupportedException>(() => session.QueryIndex<PersonByAge>(x => x.Name.Contains(x.Name, StringComparison.OrdinalIgnoreCase)));
            Assert.Throws<NotSupportedException>(() => session.QueryIndex<PersonByAge>(x => x.Name.Contains("a", (StringComparison)42)));
        }

        /// <summary>
        /// Counts the persons whose name starts with a text, using a specific dialect.
        /// </summary>
        protected async Task<int> CountNamesStartingWithAsync(ISqlDialect dialect, string text, StringComparison comparison)
        {
            var configuration = CreateConfiguration();
            configuration.SqlDialect = dialect;

            using var store = await StoreFactory.CreateAndInitializeAsync(configuration);
            store.RegisterIndexes<PersonAgeIndexProvider>();

            await using var session = store.CreateSession();

            return await session.QueryIndex<PersonByAge>(x => x.Name.StartsWith(text, comparison)).CountAsync();
        }

        protected async Task SavePersonsByAgeAsync(params string[] names)
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using var session = _store.CreateSession();

            foreach (var name in names)
            {
                await session.SaveAsync(new Person { Firstname = name });
            }

            await session.SaveChangesAsync();
        }

        [Fact]
        public virtual async Task ShouldAppendIndexOnUpdate()
        {
            // When an object is updated, its map indexes
            // should be created a new records (to support append only scenarios)

            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                var p1 = await session.QueryIndex<PersonByName>().FirstOrDefaultAsync();

                var firstId = p1.Id;

                bill.Firstname = "Bill2";
                await session.SaveAsync(bill);

                var p2 = await session.QueryIndex<PersonByName>().FirstOrDefaultAsync();

                Assert.Equal(firstId + 1, p2.Id);

                bill.Firstname = "Bill3";
                await session.SaveAsync(bill);

                var p3 = await session.QueryIndex<PersonByName>().FirstOrDefaultAsync();

                Assert.Equal(firstId + 2, p3.Id);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>().Where(x => x.SomeName == "Bill3").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCreateSeveralMapIndexPerDocument()
        {
            // When an index returns multiple map indexes, they should all be stored
            // and queryable.

            // This test also ensure we can use a SQL keyword as the column name (Identity)

            _store.RegisterIndexes<PersonIdentitiesIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var hanselman = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Hanselman"
                };

                var guthrie = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Guthrie"
                };

                await session.SaveAsync(hanselman);
                await session.SaveAsync(guthrie);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(4, await session.QueryIndex<PersonIdentity>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonIdentity>().Where(x => x.Identity == "Hanselman").CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonIdentity>().Where(x => x.Identity == "Guthrie").CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonIdentity>().Where(x => x.Identity == "Scott").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryMultipleIndexes()
        {
            // We should be able to query documents on multiple rows in an index
            // This mean the same Index table needs to be JOINed

            _store.RegisterIndexes<PersonIdentitiesIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var hanselman = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Hanselman"
                };

                var guthrie = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Guthrie"
                };

                await session.SaveAsync(hanselman);
                await session.SaveAsync(guthrie);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person>()
                    .Any(
                        x => x.With<PersonIdentity>(x => x.Identity == "Hanselman"),
                        x => x.With<PersonIdentity>(x => x.Identity == "Guthrie"))
                    .CountAsync()
                    );
            }
        }

        [Fact]
        public async Task ShouldScopeMultipleIndexQueries()
        {
            // When querying multiple indexes the root predicate should be scoped.

            _store.RegisterIndexes<PersonIdentitiesIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var hanselman = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Hanselman"
                };

                var guthrie = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Guthrie"
                };

                var mads = new Person
                {
                    Firstname = "Mads",
                    Lastname = "Kristensen"
                };

                await session.SaveAsync(hanselman);
                await session.SaveAsync(guthrie);
                await session.SaveAsync(mads);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person>()
                    .Any(
                        x => x.With<PersonIdentity>(x => x.Identity == "Hanselman"),
                        x => x.With<PersonIdentity>(x => x.Identity == "Guthrie")
                    )
                    .All(
                        x => x.With<PersonIdentity>(x => x.Identity.IsNotIn<PersonIdentity>(s => s.Identity, s => s.Identity == "Kristensen"))
                    )
                    .CountAsync()
                    );
            }
        }

        [Fact]
        public async Task ShouldScopeNestedMultipleIndexQueries()
        {
            // When querying multiple indexes the current predicate should be scoped.

            _store.RegisterIndexes<PersonIdentitiesIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var hanselman = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Hanselman"
                };

                var guthrie = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Guthrie"
                };

                var mads = new Person
                {
                    Firstname = "Mads",
                    Lastname = "Kristensen"
                };

                await session.SaveAsync(hanselman);
                await session.SaveAsync(guthrie);
                await session.SaveAsync(mads);
                await session.SaveChangesAsync();

            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person>()
                    .All(
                        x => x.Any(
                            x => x.With<PersonIdentity>(x => x.Identity == "Hanselman"),
                            x => x.With<PersonIdentity>(x => x.Identity == "Guthrie")
                        ),
                        x => x.All(
                            x => x.With<PersonIdentity>(x => x.Identity.IsNotIn<PersonIdentity>(s => s.Identity, s => s.Identity == "Kristensen"))
                        )
                    )
                    .CountAsync()
                    );
            }
        }

        [Fact]
        public async Task ShouldDeletePreviousIndexes()
        {
            // When an index returns multiple map indexes, changing these results should remove the previous ones.

            _store.RegisterIndexes<PersonIdentitiesIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var guthrie = new Person
                {
                    Firstname = "Scott",
                    Lastname = "Guthrie"
                };

                await session.SaveAsync(guthrie);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.QueryIndex<PersonIdentity>().CountAsync());
            }

            await using (var session = _store.CreateSession())
            {
                var guthrie = await session.Query<Person, PersonIdentity>(x => x.Identity == "Scott").FirstOrDefaultAsync();
                guthrie.Lastname = "Gu";

                await session.SaveAsync(guthrie);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.QueryIndex<PersonIdentity>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonIdentity>().Where(x => x.Identity == "Scott").CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonIdentity>().Where(x => x.Identity == "Gu").CountAsync());
            }

            await using (var session = _store.CreateSession())
            {
                var guthrie = await session.Query<Person, PersonIdentity>(x => x.Identity == "Scott").FirstOrDefaultAsync();
                guthrie.Anonymous = true;

                await session.SaveAsync(guthrie);

                Assert.Equal(0, await session.QueryIndex<PersonIdentity>().CountAsync());

                await session.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task ShouldDeduplicateDocuments()
        {
            _store.RegisterIndexes<PersonIdentitiesIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 1; i <= 1; i++)
                {
                    var scott = new Person
                    {
                        Firstname = "Scott",
                        Lastname = "Scott",
                        Age = i
                    };

                    var scotty = new Person
                    {
                        Firstname = "Bill",
                        Lastname = "Scott",
                        Age = 10000 + i
                    };

                    await session.SaveAsync(scott);
                    await session.SaveAsync(scotty);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, (await session.Query<Person>().With<PersonIdentity>(x => x.Identity == "Scott").With<PersonByAge>().OrderBy(x => x.Age).ListAsync()).Count());
                Assert.Equal(2, await session.Query<Person>().With<PersonIdentity>(x => x.Identity == "Scott").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCreateIndexAndLinkToDocument()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName == "Bill").CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName == "Steve").CountAsync());
                Assert.Equal(0, await session.QueryIndex<PersonByName>(x => x.SomeName == "Joe").CountAsync());

                var person = await session
                    .Query<Person, PersonByName>()
                    .Where(x => x.SomeName == "Bill")
                    .FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", person.Firstname);
            }
        }

        [Fact]
        public async Task ShouldJoinMapIndexes()
        {
            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Age = 1
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Age = 2
                };

                var paul = new Person
                {
                    Firstname = "Paul",
                    Age = 2
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);
                await session.SaveAsync(paul);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(3, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Age == 2).CountAsync());
                Assert.Equal(1, await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName == "Steve")
                    .With<PersonByAge>(x => x.Age == 2)
                    .CountAsync());
            }
        }

        [Fact]
        public async Task ShouldReturnImplicitlyFilteredType()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article());
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });
                await session.SaveAsync(new Person { Firstname = "Paul" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(3, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(3, await session.Query().For<Person>().CountAsync());
                Assert.Equal(3, await session.Query().For<Person>(false).With<PersonByName>().CountAsync());
                Assert.Equal(4, await session.Query().For<Person>(false).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldOrderJoinedMapIndexes()
        {
            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Age = 1
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Age = 2
                };

                var paul = new Person
                {
                    Firstname = "Scott",
                    Age = 2
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);
                await session.SaveAsync(paul);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.StartsWith('S'))
                    .With<PersonByAge>(x => x.Age == 2)
                    .CountAsync());

                Assert.Equal("Scott", (await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.StartsWith('S'))
                    .OrderBy(x => x.SomeName)
                    .With<PersonByAge>(x => x.Age == 2)
                    .FirstOrDefaultAsync())
                    .Firstname);

                Assert.Equal("Steve", (await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.StartsWith('S'))
                    .OrderByDescending(x => x.SomeName)
                    .With<PersonByAge>(x => x.Age == 2)
                    .FirstOrDefaultAsync())
                    .Firstname);
            }
        }

        [Fact]
        public async Task ShouldClearOrders()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var query = session.Query<Person, PersonByName>().OrderByDescending(x => x.SomeName);
                query.OrderByDescending(x => x.SomeName);

                Assert.Equal("Steve", (await query.FirstOrDefaultAsync()).Firstname);
            }
        }

        [Fact]
        public async Task ShouldJoinReduceIndex()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();
            _store.RegisterIndexes<PublishedArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1), // published
                    new DateTime(2011, 11, 2), // not published
                    new DateTime(2011, 11, 3), // published
                    new DateTime(2011, 11, 4), // not published
                    new DateTime(2011, 11, 1), // published
                    new DateTime(2011, 11, 2), // not published
                    new DateTime(2011, 11, 3), // published
                    new DateTime(2011, 11, 1), // not published
                    new DateTime(2011, 11, 2), // published
                    new DateTime(2011, 11, 1) // not published
                };

                var articles = dates.Select((x, i) => new Article
                {
                    IsPublished = i % 2 == 0, // half are published
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(4, await session.QueryIndex<ArticlesByDay>().CountAsync());

                Assert.Equal(4, await session.Query().For<Article>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(3, await session.Query().For<Article>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(2, await session.Query().For<Article>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(1, await session.Query().For<Article>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());

                Assert.Equal(2, await session.Query().For<Article>().With<PublishedArticle>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(1, await session.Query().For<Article>().With<PublishedArticle>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(2, await session.Query().For<Article>().With<PublishedArticle>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(0, await session.Query().For<Article>().With<PublishedArticle>().With<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());
            }
        }

        [Fact]
        public async Task JoinOrderShouldNotMatter()
        {
            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Age = 1
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Age = 2
                };

                var paul = new Person
                {
                    Firstname = "Scott",
                    Age = 2
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);
                await session.SaveAsync(paul);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal("Steve", (await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.StartsWith('S'))
                    .With<PersonByAge>(x => x.Age == 2)
                    .With<PersonByName>(x => x.SomeName.EndsWith('e'))
                    .FirstOrDefaultAsync()).Firstname);
            }
        }

        [Fact]
        public async Task LoadingDocumentShouldNotDuplicateIndex()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName == "Bill").CountAsync());

                var person = await session
                    .Query<Person, PersonByName>()
                    .Where(x => x.SomeName == "Bill")
                    .FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", person.Firstname);
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>(x => x.SomeName == "Bill").CountAsync());

                var person = await session
                    .Query<Person, PersonByName>()
                    .Where(x => x.SomeName == "Bill")
                    .FirstOrDefaultAsync();

                Assert.NotNull(person);
                Assert.Equal("Bill", person.Firstname);
            }
        }
        [Fact]
        public async Task ShouldIncrementAttachmentIndex()
        {
            _store.RegisterIndexes<AttachmentByDayProvider>();
            //Create one Email with 3 attachments
            await using (var session = _store.CreateSession())
            {
                var email = new Email() { Date = new DateTime(2018, 06, 11), Attachments = new System.Collections.Generic.List<Attachment>() { new Attachment("A1"), new Attachment("A2"), new Attachment("A3") } };
                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<AttachmentByDay>().CountAsync());
                Assert.Equal(3, (await session.QueryIndex<AttachmentByDay>(x => x.Date == new DateTime(2018, 06, 11).DayOfYear).FirstOrDefaultAsync()).Count);
            }
        }

        [Fact]
        public async Task ShouldUpdateAttachmentIndex()
        {
            _store.RegisterIndexes<AttachmentByDayProvider>();
            var date = new DateTime(2018, 06, 11, 0, 0, 0, DateTimeKind.Utc);

            // Create one Email with 3 attachments
            await using (var session = _store.CreateSession())
            {
                var email = new Email()
                {
                    Date = date,
                    Attachments = new List<Attachment>()
                    {
                        new Attachment("A1"),
                        new Attachment("A2"),
                        new Attachment("A3")
                    }
                };

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<AttachmentByDay>().CountAsync());
                Assert.Equal(3, (await session.QueryIndex<AttachmentByDay>(x => x.Date == date.DayOfYear).FirstOrDefaultAsync()).Count);
            }

            // Updating existing email, adding 2 attachments
            await using (var session = _store.CreateSession())
            {
                var email = await session.Query<Email, AttachmentByDay>()
                    .Where(m => m.Date == date.DayOfYear)
                    .FirstOrDefaultAsync();

                email.Attachments.Add(new Attachment("A4"));
                email.Attachments.Add(new Attachment("A5"));

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            // Actual email should be updated, and there should still be a single AttachmentByDay
            await using (var session = _store.CreateSession())
            {
                var email = await session.Query<Email, AttachmentByDay>()
                    .Where(m => m.Date == date.DayOfYear)
                    .FirstOrDefaultAsync();

                Assert.Equal(5, email.Attachments.Count);
                Assert.Equal(1, await session.QueryIndex<AttachmentByDay>().CountAsync());
            }

            // AttachmentByDay Count should have been incremented
            await using (var session = _store.CreateSession())
            {
                var abd = await session.QueryIndex<AttachmentByDay>(x => x.Date == date.DayOfYear).FirstOrDefaultAsync();
                Assert.Equal(5, abd.Count);
            }

        }
        [Fact]
        public async Task ShouldReduce()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 3),
                    new DateTime(2011, 11, 4),
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 3),
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 1)
                };

                var articles = dates.Select(x => new Article
                {
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(4, await session.QueryIndex<ArticlesByDay>().CountAsync());

                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());

                Assert.Equal(4, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(3, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(1, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldReduceAndMergeWithDatabase()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 3),
                    new DateTime(2011, 11, 4),
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 3),
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 1)
                };

                var articles = dates.Select(x => new Article
                {
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1) });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(4, await session.QueryIndex<ArticlesByDay>().CountAsync());

                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());

                Assert.Equal(5, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(3, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(1, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());
            }
        }

        [Fact]
        public async Task MultipleIndexesShouldNotConflict()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article
                {
                    PublishedUtc = new DateTime(2011, 11, 1)
                });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article
                {
                    PublishedUtc = new DateTime(2011, 11, 1)
                });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldDeleteCustomObject()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query().For<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                session.Delete(person);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query().For<Person>().FirstOrDefaultAsync();
                Assert.Null(person);
            }
        }

        [Fact]
        public async Task ShouldDeleteInSessionObjectAndNotInvokeIndexProvider()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill, false, null, CancellationToken.None);

                session.Delete(bill);

                await session.SaveChangesAsync(CancellationToken.None);
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query().For<Person>().FirstOrDefaultAsync(CancellationToken.None);
                Assert.Null(person);
            }
        }

        [Fact]
        public async Task ShouldDeleteInSessionObjectAndAllowedToAddItAgainWhileInvokingIndexProviderOnlyOnce()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill, false, null, CancellationToken.None);

                session.Delete(bill);

                await session.SaveAsync(bill, false, null, CancellationToken.None);

                await session.SaveChangesAsync(CancellationToken.None);
            }

            await using (var session = _store.CreateSession())
            {
                var persons = await session.Query().For<Person>().ListAsync();
                Assert.Single(persons);
            }
        }

        [Fact]
        public async Task ShouldDeleteCustomObjectBatch()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < _configuration.CommandsPageSize + 50; i++)
                {
                    await session.SaveAsync(new Person
                    {
                        Firstname = "Bill",
                        Lastname = "Gates"
                    });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var persons = await session.Query().For<Person>().ListAsync();

                foreach (var person in persons)
                {
                    session.Delete(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query().For<Person>().FirstOrDefaultAsync();
                Assert.Null(person);
            }
        }

        [Fact]
        public async Task RemovingDocumentShouldDeleteMappedIndex()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var personByName = await session.QueryIndex<PersonByName>().FirstOrDefaultAsync();
                Assert.NotNull(personByName);

                var person = await session.Query().For<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                session.Delete(person);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var personByName = await session.QueryIndex<PersonByName>().FirstOrDefaultAsync();
                Assert.Null(personByName);
            }
        }

        [Fact]
        public async Task RemovingDocumentShouldDeleteReducedIndex()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 4, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc)
                };

                var articles = dates.Select(x => new Article
                {
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(10, await session.Query().For<Article>().CountAsync());
                Assert.Equal(4, await session.QueryIndex<ArticlesByDay>().CountAsync());
            }

            // delete a document
            await using (var session = _store.CreateSession())
            {
                var article = await session.Query<Article, ArticlesByDay>().Where(b => b.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).FirstOrDefaultAsync();
                Assert.NotNull(article);
                session.Delete(article);

                await session.SaveChangesAsync();
            }

            // there should be only 3 indexes left
            await using (var session = _store.CreateSession())
            {
                // document was deleted
                Assert.Equal(9, await session.Query().For<Article>().CountAsync());
                // index was deleted
                Assert.Equal(3, await session.QueryIndex<ArticlesByDay>().CountAsync());
            }
        }

        [Fact]
        public async Task UpdatingDocumentShouldUpdateReducedIndex()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),

                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),

                    new DateTime(2011, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 3, 0, 0, 0, DateTimeKind.Utc),

                    new DateTime(2011, 11, 4, 0, 0, 0, DateTimeKind.Utc)
                };

                foreach (var date in dates)
                {
                    await session.SaveAsync(new Article { PublishedUtc = date });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // 10 articles
                Assert.Equal(10, await session.Query().For<Article>().CountAsync());

                // 4 indexes as there are 4 different dates
                Assert.Equal(4, await session.QueryIndex<ArticlesByDay>().CountAsync());
            }

            // change the published date of an article
            await using (var session = _store.CreateSession())
            {
                var article = await session
                    .Query<Article, ArticlesByDay>()
                    .Where(b => b.DayOfYear == new DateTime(2011, 11, 2).DayOfYear)
                    .FirstOrDefaultAsync();

                Assert.NotNull(article);

                article.PublishedUtc = new DateTime(2011, 11, 3);

                await session.SaveAsync(article);

                await session.SaveChangesAsync();
            }

            // there should be the same number of indexes
            await using (var session = _store.CreateSession())
            {
                Assert.Equal(10, await session.Query().For<Article>().CountAsync());
                Assert.Equal(4, await session.QueryIndex<ArticlesByDay>().CountAsync());

                Assert.Equal(4, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 1).DayOfYear).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 2).DayOfYear).CountAsync());
                Assert.Equal(3, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 3).DayOfYear).CountAsync());
                Assert.Equal(1, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == new DateTime(2011, 11, 4).DayOfYear).CountAsync());
            }
        }

        [Fact]
        public virtual async Task AlteringDocumentShouldUpdateReducedIndex()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                };

                var articles = dates.Select(x => new Article
                {
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // There should be 3 articles
                Assert.Equal(3, await session.Query().For<Article>().CountAsync());

                // There should be 2 groups
                Assert.Equal(2, await session.QueryIndex<ArticlesByDay>().CountAsync());
            }

            // Deleting a document which was the only one in the reduced group
            await using (var session = _store.CreateSession())
            {
                var article = await session.Query<Article, ArticlesByDay>()
                    .Where(b => b.DayOfYear == new DateTime(2011, 11, 1).DayOfYear)
                    .FirstOrDefaultAsync();

                Assert.NotNull(article);
                session.Delete(article);

                await session.SaveChangesAsync();
            }

            // Ensure the document and its index have been deleted
            await using (var session = _store.CreateSession())
            {
                // There should be 1 article
                Assert.Equal(2, await session.Query<Article>().CountAsync());

                // There should be 1 group
                Assert.Equal(1, await session.QueryIndex<ArticlesByDay>().CountAsync());
            }
        }

        [Fact]
        public async Task IndexHasLinkToDocuments()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var d1 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };
                var d2 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };

                await session.SaveAsync(d1);
                await session.SaveAsync(d2);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var articles = session.Query().For<Article>();
                Assert.Equal(2, await articles.CountAsync());
            }
        }

        [Fact]
        public async Task ChangesAreAutoFlushed()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var d1 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };
                var d2 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };

                await session.SaveAsync(d1);
                await session.SaveAsync(d2);

                var articles = session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 305);
                Assert.Equal(2, await articles.CountAsync());
            }
        }

        [Fact]
        public async Task AutoflushCanHappenMultipleTimes()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var d1 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };
                var d2 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };

                await session.SaveAsync(d1);
                await session.SaveAsync(d2);

                var articles = await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 305).ListAsync();

                d1.PublishedUtc = new DateTime(2011, 11, 2);

                articles = await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 306).ListAsync();

                Assert.Single(articles);
            }
        }

        [Fact]
        public async Task ChangesAfterAutoFlushAreSaved()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var d1 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };
                var d2 = new Article { PublishedUtc = new DateTime(2011, 11, 1) };

                await session.SaveAsync(d1);
                await session.SaveAsync(d2);

                var articles = await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 305).ListAsync();

                d1.PublishedUtc = new DateTime(2011, 11, 2);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var articles = await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 306).ListAsync();
                Assert.Single(articles);
            }
        }

        [Fact]
        public async Task ShouldOrderOnValueType()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 100; i++)
                {
                    var person = new Person
                    {
                        Firstname = "Bill" + i,
                        Lastname = "Gates" + i,
                        Age = i
                    };

                    await session.SaveAsync(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(100, await session.QueryIndex<PersonByAge>().CountAsync());
                Assert.Equal(0, (await session.QueryIndex<PersonByAge>().OrderBy(x => x.Age).FirstOrDefaultAsync()).Age);
                Assert.Equal(99, (await session.QueryIndex<PersonByAge>().OrderByDescending(x => x.Age).FirstOrDefaultAsync()).Age);
            }
        }

        [Fact]
        public async Task CanCountThenListOrdered()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 100; i++)
                {
                    var person = new Person
                    {
                        Firstname = "Bill" + i,
                        Lastname = "Gates" + i,
                        Age = i
                    };

                    await session.SaveAsync(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var query = session.QueryIndex<PersonByAge>().OrderBy(x => x.Age);

                Assert.Equal(100, await query.CountAsync());
                Assert.Equal(100, (await query.ListAsync()).Count());
            }
        }

        [Fact]
        public async Task ShouldPageResults()
        {
            _store.RegisterIndexes<PersonIndexProvider>();
            var random = new Random();
            await using (var session = _store.CreateSession())
            {
                var indices = Enumerable.Range(0, 100).Select(x => x).ToList();

                // Randomize indices
                for (var i = 0; i < 100; i++)
                {
                    var a = random.Next(99);
                    var b = random.Next(99);

                    var tmp = indices[a];
                    indices[a] = indices[b];
                    indices[b] = tmp;
                }

                for (var i = 0; i < 100; i++)
                {
                    var person = new Person
                    {
                        Firstname = "Bill" + indices[i].ToString("D2"),
                        Lastname = "Gates" + indices[i].ToString("D2"),
                    };

                    await session.SaveAsync(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(100, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(10, (await session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).Skip(0).Take(10).ListAsync()).Count());
                Assert.Equal(10, (await session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).Skip(10).Take(10).ListAsync()).Count());
                Assert.Equal(5, (await session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).Skip(95).Take(10).ListAsync()).Count());
                Assert.Equal(90, (await session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).Skip(10).ListAsync()).Count());

                var ordered = (await session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).Skip(95).Take(10).ListAsync()).ToList();

                for (var i = 1; i < ordered.Count; i++)
                {
                    Assert.Equal(1, string.Compare(ordered[i].SomeName, ordered[i - 1].SomeName, StringComparison.Ordinal));
                }
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(100, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(10, (await session.QueryIndex<PersonByName>().OrderByDescending(x => x.SomeName).Skip(0).Take(10).ListAsync()).Count());
                Assert.Equal(10, (await session.QueryIndex<PersonByName>().OrderByDescending(x => x.SomeName).Skip(10).Take(10).ListAsync()).Count());
                Assert.Equal(5, (await session.QueryIndex<PersonByName>().OrderByDescending(x => x.SomeName).Skip(95).Take(10).ListAsync()).Count());
                Assert.Equal(90, (await session.QueryIndex<PersonByName>().OrderByDescending(x => x.SomeName).Skip(10).ListAsync()).Count());

                var ordered = (await session.QueryIndex<PersonByName>().OrderByDescending(x => x.SomeName).Skip(95).Take(10).ListAsync()).ToList();

                for (var i = 1; i < ordered.Count; i++)
                {
                    Assert.Equal(-1, string.Compare(ordered[i].SomeName, ordered[i - 1].SomeName, StringComparison.Ordinal));
                }
            }

            await using (var session = _store.CreateSession())
            {
                var query = session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).Skip(95).Take(10);

                Assert.Equal(100, await query.CountAsync());

                var ordered = (await query.ListAsync()).ToList();

                Assert.Equal(5, ordered.Count);

                for (var i = 1; i < ordered.Count; i++)
                {
                    Assert.Equal(1, string.Compare(ordered[i].SomeName, ordered[i - 1].SomeName, StringComparison.Ordinal));
                }
            }
        }

        [Fact]
        public async Task ShouldPageWithoutOrder()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 100; i++)
                {
                    var person = new Person
                    {
                        Firstname = "Bill" + i,
                        Lastname = "Gates" + i,
                    };

                    await session.SaveAsync(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // Count() should remove paging and order as it's not supported by some databases
                Assert.Equal(100, await session.Query<Person>().CountAsync());
                Assert.Equal(100, await session.Query<Person>().Skip(10).CountAsync());
                Assert.Equal(100, await session.Query<Person>().Take(10).CountAsync());
                Assert.Equal(100, await session.Query<Person>().Skip(95).Take(10).CountAsync());

                // Using ListAsync().Count() as CountAsync() remove Order
                Assert.Equal(100, (await session.Query<Person>().ListAsync()).Count());
                Assert.Equal(90, (await session.Query<Person>().Skip(10).ListAsync()).Count());
                Assert.Equal(10, (await session.Query<Person>().Take(10).ListAsync()).Count());
                Assert.Equal(5, (await session.Query<Person>().Skip(95).Take(10).ListAsync()).Count());

                Assert.Equal(10, (await session.QueryIndex<PersonByName>().Skip(0).Take(10).ListAsync()).Count());
                Assert.Equal(10, (await session.QueryIndex<PersonByName>().Skip(10).Take(10).ListAsync()).Count());
                Assert.Equal(5, (await session.QueryIndex<PersonByName>().Skip(95).Take(10).ListAsync()).Count());
                Assert.Equal(90, (await session.QueryIndex<PersonByName>().Skip(10).ListAsync()).Count());
                Assert.Equal(10, (await session.QueryIndex<PersonByName>().Take(10).ListAsync()).Count());
            }
        }

        [Fact]
        public async Task PagingShouldNotReturnMoreItemsThanResults()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 10; i++)
                {
                    var person = new Person
                    {
                        Firstname = "Bill" + i,
                        Lastname = "Gates" + i,
                    };

                    await session.SaveAsync(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var persons = await session.Query<Person, PersonByName>().Take(100).ListAsync();
                Assert.Equal(10, persons.Count());
            }
        }

        [Fact]
        public virtual async Task ShouldReturnCachedResults()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 10; i++)
                {
                    var person = new Person
                    {
                        Firstname = "Bill" + i,
                        Lastname = "Gates" + i,
                    };

                    await session.SaveAsync(person);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var persons = await session.Query<Person, PersonByName>().ListAsync();
                Assert.Equal(10, persons.Count());

                persons = await session.Query<Person, PersonByName>().ListAsync();
                Assert.Equal(10, persons.Count());
            }
        }


        [Fact]
        public async Task ShouldQueryByMappedIndex()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query().For<Person>().With<PersonByName>().CountAsync());
                Assert.Equal(1, await session.Query().For<Person>().With<PersonByName>(x => x.SomeName == "Steve").CountAsync());
                Assert.Equal(1, await session.Query().For<Person>().With<PersonByName>().Where(x => x.SomeName == "Steve").CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryByReducedIndex()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 3),
                    new DateTime(2011, 11, 4),
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 3),
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 1)
                };

                var articles = dates.Select(x => new Article
                {
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(10, await session.Query().For<Article>().With<ArticlesByDay>().CountAsync());

                Assert.Equal(4, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 305).CountAsync());
                Assert.Equal(3, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 306).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 307).CountAsync());
                Assert.Equal(1, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 308).CountAsync());

                Assert.Equal(7, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 305 || x.DayOfYear == 306).CountAsync());
                Assert.Equal(7, (await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == 305 || x.DayOfYear == 306).ListAsync()).Count());
            }
        }

        [Fact]
        public async Task ShouldQueryMultipleByReducedIndex()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1),
                    new DateTime(2011, 11, 2),
                    new DateTime(2011, 11, 1),
                };

                var articles = dates.Select(x => new Article
                {
                    PublishedUtc = x
                });

                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var query = session.Query<Article>()
                    .Any(
                        x => x.With<ArticlesByDay>(x => x.DayOfYear == 305),
                        x => x.With<ArticlesByDay>(x => x.DayOfYear == 306)
                    );

                Assert.Equal(3, await query.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldSaveBigDocuments()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = new string('x', 10000),
                };


                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task ShouldResolveTypes()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill"
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var bill = await session.Query().Any().FirstOrDefaultAsync();

                Assert.NotNull(bill);
                Assert.IsType<Person>(bill);
                Assert.Equal("Bill", ((Person)bill).Firstname);
            }
        }

        [Fact]
        public async Task ShouldSavePolymorphicProperties()
        {
            await using (var session = _store.CreateSession())
            {
                var drawing = new Drawing
                {
                    Shapes = new Shape[]
                    {
                        new Square { Size = 10 },
                        new Square { Size = 20 },
                        new Circle { Radius = 5 }
                    }
                };

                await session.SaveAsync(drawing);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var drawing = await session.Query().For<Drawing>().FirstOrDefaultAsync();

                Assert.NotNull(drawing);
                Assert.Equal(3, drawing.Shapes.Count);
                Assert.Equal(typeof(Square), drawing.Shapes[0].GetType());
                Assert.Equal(typeof(Square), drawing.Shapes[1].GetType());
                Assert.Equal(typeof(Circle), drawing.Shapes[2].GetType());
            }
        }

        [Fact]
        public async Task ShouldQuerySubClasses()
        {
            // When a base type is queried, we need to ensure the 
            // results from the query keep their original type

            _store.RegisterIndexes<ShapeIndexProvider<Circle>>();
            _store.RegisterIndexes<ShapeIndexProvider<Square>>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Square { Size = 10 });
                await session.SaveAsync(new Square { Size = 20 });
                await session.SaveAsync(new Circle { Radius = 5 });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(3, await session.QueryIndex<ShapeIndex>().CountAsync());
                Assert.Equal(1, await session.Query<Circle, ShapeIndex>(filterType: true).CountAsync());
                Assert.Equal(2, await session.Query<Square, ShapeIndex>(filterType: true).CountAsync());
                Assert.Equal(3, await session.Query<Shape, ShapeIndex>(filterType: false).CountAsync());

                // In this test, even querying on <object, ShapeIndex> would work
                var shapes = await session.Query<Shape, ShapeIndex>(filterType: false).ListAsync();

                Assert.Equal(3, shapes.Count());
                Assert.Single(shapes, x => x is Circle);
                Assert.Equal(2, shapes.Where(x => x is Square).Count());
            }
        }

        [Fact]
        public async Task ShouldIgnoreNonSerializedAttribute()
        {
            await using (var session = _store.CreateSession())
            {

                var dog = new Animal
                {
                    Name = "Doggy",
                    Color = "Pink"
                };

                await session.SaveAsync(dog);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var dog = await session.Query().For<Animal>().FirstOrDefaultAsync();

                Assert.NotNull(dog);
                Assert.Equal("Doggy", dog.Name);
                Assert.Null(dog.Color);
            }
        }

        [Fact]
        public async Task ShouldGetTypeById()
        {
            long circleId;

            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.FlushAsync();

                circleId = circle.Id;

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.GetAsync<Circle>(circleId);

                Assert.NotNull(circle);
                Assert.Equal(10, circle.Radius);
            }
        }

        [Fact]
        public async Task ShouldReturnNullWithWrongTypeById()
        {
            long circleId;

            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.FlushAsync();

                circleId = circle.Id;

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var square = await session.GetAsync<Square>(circleId);

                Assert.Null(square);
            }
        }

        [Fact]
        public virtual async Task ShouldGetDocumentById()
        {
            long circleId;

            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.FlushAsync();

                circleId = circle.Id;

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.GetAsync<Circle>(circleId);

                Assert.NotNull(circle);
            }
        }

        [Fact]
        public async Task ShouldGetObjectById()
        {
            long circleId;

            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.FlushAsync();

                circleId = circle.Id;

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.GetAsync<object>(circleId);

                Assert.NotNull(circle);
                Assert.Equal(typeof(Circle), circle.GetType());
            }
        }

        [Fact]
        public async Task ShouldGetDynamicById()
        {
            long circleId;

            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.FlushAsync();

                circleId = circle.Id;

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.GetAsync<dynamic>(circleId);

                Assert.NotNull(circle);
                Assert.Equal(10, (int)circle.Radius);
            }
        }

        [InlineData(0)]
        [InlineData(1)]
        [InlineData(5)]
        [Theory]
        public async Task ShouldReturnObjectsByIdsInCorrectOrder(int numberOfItems)
        {
            var circleIds = new List<long>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < numberOfItems; i++)
                {
                    var circle = new Circle
                    {
                        Radius = 10
                    };
                    await session.SaveAsync(circle);
                    circleIds.Add(circle.Id);
                }

                await session.FlushAsync();

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                circleIds.Reverse();

                var circles = await session.GetAsync<object>(circleIds.ToArray());

                Assert.Equal(circleIds, circles.Select(c => ((Circle)c).Id));
            }
        }

        [Fact]
        public async Task ShouldAllowMultipleCallToSave()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.SaveAsync(circle);
                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circles = await session.Query().For<Circle>().ListAsync();

                Assert.Single(circles);
            }
        }

        [Fact]
        public async Task ShouldUpdateDisconnectedObject()
        {
            Circle circle;
            await using (var session = _store.CreateSession())
            {
                circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                circle.Radius = 20;
                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circles = await session.Query().For<Circle>().ListAsync();
                Assert.Single(circles);
                Assert.Equal(20, circles.FirstOrDefault().Radius);
            }
        }

        [Fact]
        public virtual async Task CancelAsyncShouldNotCommitTransaction()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.CancelAsync();

                await session.SaveAsync(circle);
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.Query().For<Circle>().CountAsync());
            }
        }

        [Fact]
        public virtual async Task ResetAsyncShouldKeepSessionUsable()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.ResetAsync();

                circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query().For<Circle>().CountAsync());
            }
        }

        [Fact]
        public virtual async Task ShouldNotCreateDocumentInCanceledSessions()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);

                await session.CancelAsync();

                circle.Radius = 20;

                await session.Query().For<Circle>().CountAsync();

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.Query().For<Circle>().CountAsync());
            }
        }

        [Fact]
        public virtual async Task ShouldNotUpdateDocumentInCanceledSessions()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                await session.CancelAsync();

                var circle = await session.Query().For<Circle>().FirstOrDefaultAsync();

                circle.Radius = 20;

                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {

                var circle = await session.Query().For<Circle>().FirstOrDefaultAsync();

                Assert.Equal(10, circle.Radius);
            }
        }

        [Fact]
        public async Task ShouldSaveChangesExplicitly()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.Query().For<Circle>().FirstOrDefaultAsync();
                Assert.NotNull(circle);

                circle.Radius = 20;
                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(20, (await session.Query().For<Circle>().FirstOrDefaultAsync()).Radius);
            }
        }

        [Fact]
        public async Task ShouldSaveChangesWithIDisposableAsync()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.Query().For<Circle>().FirstOrDefaultAsync();
                Assert.NotNull(circle);
                circle.Radius = 20;
                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(20, (await session.Query().For<Circle>().FirstOrDefaultAsync()).Radius);
            }
        }

        [Fact]
        public async Task ShouldNotSaveChangesAutomatically()
        {
            await using (var session = _store.CreateSession())
            {
                var circle = new Circle
                {
                    Radius = 10
                };

                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.Query().For<Circle>().FirstOrDefaultAsync();
                Assert.NotNull(circle);

                circle.Radius = 20;
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(10, (await session.Query().For<Circle>().FirstOrDefaultAsync()).Radius);
            }

            await using (var session = _store.CreateSession())
            {
                var circle = await session.Query().For<Circle>().FirstOrDefaultAsync();
                Assert.NotNull(circle);

                circle.Radius = 20;
                await session.SaveAsync(circle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(20, (await session.Query().For<Circle>().FirstOrDefaultAsync()).Radius);
            }
        }

        [Fact]
        public async Task ShouldMapWithPredicate()
        {
            _store.RegisterIndexes<PublishedArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { IsPublished = true });
                await session.SaveAsync(new Article { IsPublished = true });
                await session.SaveAsync(new Article { IsPublished = true });
                await session.SaveAsync(new Article { IsPublished = true });
                await session.SaveAsync(new Article { IsPublished = false });
                await session.SaveAsync(new Article { IsPublished = false });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(6, await session.Query().For<Article>().CountAsync());
                Assert.Equal(4, await session.Query().For<Article>().With<PublishedArticle>().CountAsync());

                Assert.Equal(4, await session.Query<Article, PublishedArticle>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldQueryIsInWithValuesOfAnyType()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();
            _store.RegisterIndexes<CarIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });
                await session.SaveAsync(new Person { Firstname = "Paul", Age = 30 });
                await session.SaveAsync(new Car { Name = "Truck", Category = Categories.Truck });
                await session.SaveAsync(new Car { Name = "Van", Category = Categories.Van });
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // Strings, from an array or a list
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Name.IsIn(new[] { "Bill", "Paul", "Elon" })).CountAsync());
                Assert.Equal(2, await session.Query<Person, PersonByAge>(x => x.Name.IsIn(new List<string> { "Bill", "Steve" })).CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByAge>(x => x.Name.IsNotIn(new[] { "Bill", "Steve" })).CountAsync());

                // Numbers, including boxed values and values of a different type than the column
                Assert.Equal(2, (await session.Query<Person, PersonByAge>(x => x.Age.IsIn(new[] { 12, 30, 99 })).ListAsync()).Count());
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Age.IsIn(new[] { 12, 50 }.Cast<object>())).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Age.IsIn(new long[] { 12, 50 })).CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByAge>(x => x.Age.IsNotIn(new[] { 12, 50 })).CountAsync());

                // Values of different types, or nulls, are passed as individual parameters
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Age.IsIn(new object[] { 12, 50L })).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Name.IsIn(new[] { "Bill", null, "Paul" })).CountAsync());

                // Enums
                Assert.Equal(2, await session.QueryIndex<CarIndex>(x => x.Category.IsIn(new[] { Categories.Van, Categories.Truck })).CountAsync());
                Assert.Equal("Van", (await session.Query<Car, CarIndex>(x => x.Category.IsIn(new[] { Categories.Van, (Categories)42 })).FirstOrDefaultAsync()).Name);
                Assert.Equal("Truck", (await session.QueryIndex<CarIndex>(x => x.Category.IsNotIn(new[] { Categories.Van, (Categories)42 })).FirstOrDefaultAsync()).Name);

                // The same query with the same values, and different ones
                var names = new[] { "Bill", "Steve" };
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Name.IsIn(names)).CountAsync());
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Name.IsIn(names)).CountAsync());
                names = ["Paul", "Elon", "Bill"];
                Assert.Equal(2, await session.QueryIndex<PersonByAge>(x => x.Name.IsIn(names)).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldAcceptEmptyIsIn()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill"
                };

                var steve = new Person
                {
                    Firstname = "Steve"
                };

                var paul = new Person
                {
                    Firstname = "Scott"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);
                await session.SaveAsync(paul);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.IsIn(new[] { "Bill", "Steve" }))
                    .CountAsync());

                Assert.Equal(0, await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.IsIn(Array.Empty<string>()))
                    .CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCreateNotInQuery()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill"
                };

                var steve = new Person
                {
                    Firstname = "Steve"
                };

                var paul = new Person
                {
                    Firstname = "Scott"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);
                await session.SaveAsync(paul);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.IsNotIn(new[] { "Bill", "Steve" }))
                    .CountAsync());

                Assert.Equal(3, await session.Query().For<Person>()
                    .With<PersonByName>(x => x.SomeName.IsNotIn(Array.Empty<string>()))
                    .CountAsync());
            }
        }

        [Fact]
        public virtual async Task ShouldReadCommittedRecords()
        {
            /*
             * session1 created
             * session1 0 index found
             * session1 save and commit person
             * session1 1 index found (session1 statements flushed)
             * session1 disposed
             * session2 created
             * session2 1 index found (session1 statements isolated)
             * session2 save and commit person
             * session2 2 index found (session2 statements flushed)
             * session2 disposed (session2 transaction committed)
             * session2 2 index found
             * session1 2 index found
             */

            _store.RegisterIndexes<PersonIndexProvider>();

            var session1IsDisposed = new ManualResetEvent(false);
            var session2IsDisposed = new ManualResetEvent(false);

            var task1 = Task.Run(async () =>
            {
                // IsolationLevel.ReadCommitted is the default
                await using (var session1 = _store.CreateSession())
                {
                    Assert.Equal(0, await session1.QueryIndex<PersonByName>().CountAsync());

                    var bill = new Person
                    {
                        Firstname = "Bill",
                        Lastname = "Gates",
                    };

                    await session1.SaveAsync(bill);
                    await session1.FlushAsync();

                    Assert.Equal(1, await session1.QueryIndex<PersonByName>().CountAsync());

                    await session1.SaveChangesAsync();
                }

                session1IsDisposed.Set();

                if (!session2IsDisposed.WaitOne(5000))
                {
                    Assert.Fail("session2IsDisposed timeout");
                }

                // IsolationLevel.ReadCommitted is the default
                await using (var session1 = _store.CreateSession())
                {
                    Assert.Equal(2, await session1.QueryIndex<PersonByName>().CountAsync());
                }
            });

            var task2 = Task.Run(async () =>
            {
                if (!session1IsDisposed.WaitOne(5000))
                {
                    Assert.Fail("session1IsDisposed timeout");
                }

                // IsolationLevel.ReadCommitted is the default
                await using (var session2 = _store.CreateSession())
                {
                    Assert.Equal(1, await session2.QueryIndex<PersonByName>().CountAsync());

                    var steve = new Person
                    {
                        Firstname = "Steve",
                        Lastname = "Ballmer",
                    };

                    await session2.SaveAsync(steve);

                    await session2.FlushAsync();

                    Assert.Equal(2, await session2.QueryIndex<PersonByName>().CountAsync());

                    await session2.SaveChangesAsync();
                }

                // IsolationLevel.ReadCommitted is the default
                await using (var session2 = _store.CreateSession())
                {
                    Assert.Equal(2, await session2.QueryIndex<PersonByName>().CountAsync());
                }

                session2IsDisposed.Set();

            });

            await Task.WhenAll(task1, task2);
        }

        [Fact]
        public virtual async Task ShouldReadUncommittedRecords()
        {
            // Since the default mode is not ReadUncommitted, a specific transaction needs to be started

            /*
             * session1 created
             * session1 0 index found
             * session1 save and commit person
             * session1 1 index found (session1 statements flushed)
             * session2 created
             * session2 1 index found (session1 statements isolated)
             * session2 save and commit person
             * session2 2 index found (session2 statements flushed)
             * session2 disposed (session2 transaction committed)
             * session2 2 index found
             * session1 disposed
             * session1 2 index found
             */

            _store.RegisterIndexes<PersonIndexProvider>();

            var session1IsFlushed = new ManualResetEvent(false);
            var session2IsDisposed = new ManualResetEvent(false);

            var task1 = Task.Run(async () =>
            {
                await using (var session1 = _store.CreateSession())
                {
                    await session1.BeginTransactionAsync(IsolationLevel.ReadUncommitted);

                    Assert.Equal(0, await session1.QueryIndex<PersonByName>().CountAsync());

                    var bill = new Person
                    {
                        Firstname = "Bill",
                        Lastname = "Gates",
                    };

                    await session1.SaveAsync(bill);
                    await session1.FlushAsync();

                    Assert.Equal(1, await session1.QueryIndex<PersonByName>().CountAsync());

                    session1IsFlushed.Set();
                    if (!session2IsDisposed.WaitOne(5000))
                    {
                        Assert.Fail("session2IsDisposed timeout");
                    }

                    await session1.SaveChangesAsync();
                }

                await using (var session1 = _store.CreateSession())
                {
                    await session1.BeginTransactionAsync(IsolationLevel.ReadUncommitted);

                    Assert.Equal(2, await session1.QueryIndex<PersonByName>().CountAsync());

                    await session1.SaveChangesAsync();
                }
            });

            var task2 = Task.Run(async () =>
            {
                if (!session1IsFlushed.WaitOne(5000))
                {
                    Assert.Fail("session1IsFlushed timeout");
                }

                await using (var session2 = _store.CreateSession())
                {
                    await session2.BeginTransactionAsync(IsolationLevel.ReadUncommitted);

                    Assert.Equal(1, await session2.QueryIndex<PersonByName>().CountAsync());

                    var steve = new Person
                    {
                        Firstname = "Steve",
                        Lastname = "Ballmer",
                    };

                    await session2.SaveAsync(steve);

                    await session2.FlushAsync();

                    Assert.Equal(2, await session2.QueryIndex<PersonByName>().CountAsync());

                    await session2.SaveChangesAsync();
                }

                await using (var session2 = _store.CreateSession())
                {
                    await session2.BeginTransactionAsync(IsolationLevel.ReadUncommitted);

                    Assert.Equal(2, await session2.QueryIndex<PersonByName>().CountAsync());

                    await session2.SaveChangesAsync();
                }

                session2IsDisposed.Set();

            });

            await Task.WhenAll(task1, task2);
        }

        [Fact]
        public async Task ShouldSaveInCollections()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query().Any().CountAsync());
            }

            await using (var session = _store.CreateSession())
            {

                var steve = new
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(steve, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query("Col1").Any().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldFilterMapIndexPerCollection()
        {
            _store.RegisterIndexes<PersonIndexProviderCol>("Col1");

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill, collection: "Col1");
                await session.SaveAsync(steve, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByNameCol>("Col1").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByNameCol>(x => x.Name == "Steve", "Col1").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByNameCol>("Col1").Where(x => x.Name == "Steve").CountAsync());
            }

            // Store a Person in the default collection
            await using (var session = _store.CreateSession())
            {
                var satya = new Person
                {
                    Firstname = "Satya",
                    Lastname = "Nadella",
                };

                await session.SaveAsync(satya);

                await session.SaveChangesAsync();
            }

            // Ensure the index hasn't been altered
            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person>().CountAsync());
                Assert.Equal(0, await session.QueryIndex<PersonByNameCol>().CountAsync());
            }
        }


        [Fact]
        public async Task ShouldCreateAndDropReduceIndexWithBridgeDocumentIdIndex()
        {
            // This collection makes the index name long enough to be hashed by the dialects limiting identifiers.
            const string collection = "LongCollection";

            await _store.InitializeCollectionAsync(collection);

            var configuration = _store.Configuration;
            var dialect = configuration.SqlDialect;
            var bridgeTable = configuration.TableNameConvention.GetIndexTable(typeof(PersonsByNameCol), collection) + "_" + configuration.TableNameConvention.GetDocumentTable(collection);
            var indexName = dialect.FormatIndexName((dialect.PrefixIndex ? configuration.TablePrefix : "") + $"IDX_FK_{bridgeTable}_DocumentId");
            var indexColumnsSql = GetIndexColumnsSql(configuration.TablePrefix + bridgeTable, indexName);

            await using var connection = configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            // Twice, as anything the first drop leaves behind prevents creating the table again.
            for (var i = 0; i < 2; i++)
            {
                await using (var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel))
                {
                    var builder = new SchemaBuilder(configuration, transaction);

                    await builder.CreateReduceIndexTableAsync<PersonsByNameCol>(column => column
                        .Column<string>(nameof(PersonsByNameCol.Name))
                        .Column<int>(nameof(PersonsByNameCol.Count)),
                        collection
                    );

                    await transaction.CommitAsync();
                }

                Assert.Equal(["DocumentId"], await connection.QueryAsync<string>(indexColumnsSql));

                await using (var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel))
                {
                    var builder = new SchemaBuilder(configuration, transaction);

                    await builder.DropReduceIndexTableAsync<PersonsByNameCol>(collection);

                    await transaction.CommitAsync();
                }

                Assert.Empty(await connection.QueryAsync<string>(indexColumnsSql));
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ShouldCreateIndexesOnExistingTable(bool concurrentIndexCreationEnabled)
        {
            const string table = "ExistingTable";

            var configuration = _store.Configuration;
            var dialect = configuration.SqlDialect;
            var initialEnabled = configuration.ConcurrentIndexCreationEnabled;
            var initialLogger = configuration.Logger;

            await using var connection = configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            async Task DropTableAsync()
            {
                await using var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel);
                await new SchemaBuilder(configuration, transaction, throwOnError: false).DropTableAsync(table);
                await transaction.CommitAsync();
            }

            string IndexName(string name) => dialect.FormatIndexName((dialect.PrefixIndex ? configuration.TablePrefix : "") + name);

            // Each dialect has its own syntax, none of them is used by a regular index creation.
            bool IsConcurrent(string sql) => sql.Contains(" concurrently ") || sql.Contains("online = on") || sql.Contains("lock=none");

            try
            {
                var logger = new FakeLogger<CoreTests>();
                configuration.ConcurrentIndexCreationEnabled = concurrentIndexCreationEnabled;
                configuration.Logger = logger;

                await DropTableAsync();

                await using (var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel))
                {
                    await new SchemaBuilder(configuration, transaction).CreateTableAsync(table, column => column
                        .Column<int>("Id", c => c.PrimaryKey().NotNull())
                        .Column<string>("Name", c => c.WithLength(255)));

                    await transaction.CommitAsync();
                }

                var quotedTable = dialect.QuoteForTableName(configuration.TablePrefix + table, configuration.Schema);
                var insert = $"insert into {quotedTable} ({dialect.QuoteForColumnName("Id")}, {dialect.QuoteForColumnName("Name")}) values (@Id, @Name)";
                await connection.ExecuteAsync(insert, Enumerable.Range(1, 100).Select(i => new { Id = i, Name = "Name" + i }));

                // In a transaction, PostgreSQL can't create the index concurrently and creates it the regular way.
                logger.Collector.Clear();

                await using (var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel))
                {
                    await new SchemaBuilder(configuration, transaction).AlterTableAsync(table, t => t.CreateIndex("IDX_ExistingTable_Name", "Name"));
                    await transaction.CommitAsync();
                }

                Assert.Equal(
                    concurrentIndexCreationEnabled && dialect.SupportsConcurrentIndexCreation && dialect.SupportsConcurrentIndexCreationInTransaction,
                    IsConcurrent(logger.LatestRecord.Message));

                // Outside of a transaction every dialect that supports it creates the index concurrently.
                logger.Collector.Clear();

                await new SchemaBuilder(configuration, connection).AlterTableAsync(table, t => t.CreateIndex("IDX_ExistingTable_Name_Id", "Name", "Id"));

                Assert.Equal(concurrentIndexCreationEnabled && dialect.SupportsConcurrentIndexCreation, IsConcurrent(logger.LatestRecord.Message));

                Assert.Equal(["Name"], await connection.QueryAsync<string>(GetIndexColumnsSql(configuration.TablePrefix + table, IndexName("IDX_ExistingTable_Name"))));
                Assert.Equal(["Name", "Id"], await connection.QueryAsync<string>(GetIndexColumnsSql(configuration.TablePrefix + table, IndexName("IDX_ExistingTable_Name_Id"))));
            }
            finally
            {
                configuration.ConcurrentIndexCreationEnabled = initialEnabled;
                configuration.Logger = initialLogger;

                await DropTableAsync();
            }
        }

        [Fact]
        public async Task ShouldNotCreateIndexWhenOneWithTheSameNameExists()
        {
            var configuration = _store.Configuration;
            var dialect = configuration.SqlDialect;
            var indexName = dialect.FormatIndexName((dialect.PrefixIndex ? configuration.TablePrefix : "") + "IDX_Property_Existing");
            var indexColumnsSql = GetIndexColumnsSql(configuration.TablePrefix + nameof(PropertyIndex), indexName);

            await using var connection = configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            await using (var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(configuration, transaction);

                await builder.DropMapIndexTableAsync<PropertyIndex>();

                await builder.CreateMapIndexTableAsync<PropertyIndex>(column => column
                    .Column<string>(nameof(PropertyIndex.Name), col => col.WithLength(255))
                    .Column<bool>(nameof(PropertyIndex.ForRent))
                    .Column<bool>(nameof(PropertyIndex.IsOccupied))
                );

                // Stands for an index that was created ahead of the migration, for instance online.
                await builder.AlterTableAsync(nameof(PropertyIndex), table => table
                    .CreateIndex("IDX_Property_Existing", nameof(PropertyIndex.ForRent), nameof(PropertyIndex.Name))
                );

                await transaction.CommitAsync();
            }

            Assert.Equal([nameof(PropertyIndex.ForRent), nameof(PropertyIndex.Name)], await connection.QueryAsync<string>(indexColumnsSql));

            // Twice, as running the same migration again must not fail either.
            for (var i = 0; i < 2; i++)
            {
                await using var transaction = await connection.BeginTransactionAsync(configuration.IsolationLevel);
                var builder = new SchemaBuilder(configuration, transaction);

                await builder.AlterTableAsync(nameof(PropertyIndex), table => table
                    .CreateIndex("IDX_Property_Existing", nameof(PropertyIndex.IsOccupied))
                );

                await transaction.CommitAsync();
            }

            // The existing index is left as is.
            Assert.Equal([nameof(PropertyIndex.ForRent), nameof(PropertyIndex.Name)], await connection.QueryAsync<string>(indexColumnsSql));
        }

        [Fact]
        public async Task ShouldSaveReduceIndexInCollection()
        {
            _store.RegisterIndexes<PersonsByNameIndexProviderCol>("Col1");

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill"
                };

                var bill2 = new Person
                {
                    Firstname = "Bill"
                };

                await session.SaveAsync(bill, collection: "Col1");
                await session.SaveAsync(bill2, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, (await session.QueryIndex<PersonsByNameCol>(x => x.Name == "Bill", "Col1").FirstOrDefaultAsync()).Count);
            }
        }

        [Fact]
        public async Task ShouldQueryInnerSelectWithCollection()
        {
            _store.RegisterIndexes<PersonIndexProviderCol>("Col1");
            _store.RegisterIndexes<PersonIndexBothNamesProviderCol>("Col1");

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                await session.SaveAsync(bill, collection: "Col1");
                await session.SaveAsync(elon, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person, PersonByNameCol>(x => x.Name == "Bill", "Col1").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByBothNamesCol>(x => x.Lastname == "Gates", "Col1").CountAsync());

                Assert.Equal(1, await session.Query<Person, PersonByNameCol>(collection: "Col1").Where(x => x.Name.IsIn<PersonByBothNamesCol>(y => y.Firstname, y => y.Lastname.StartsWith('G'))).CountAsync());

                Assert.Equal(0, await session.Query<Person, PersonByNameCol>(collection: "Col1").Where(x => x.Name.IsNotIn<PersonByBothNamesCol>(y => y.Firstname, y => y.Lastname.StartsWith('G') || y.Lastname.StartsWith('M'))).CountAsync());

                Assert.Equal(2, await session.Query<Person, PersonByNameCol>(collection: "Col1").Where(x => x.Name.IsInAny<PersonByBothNamesCol>(y => y.Firstname)).CountAsync());
                Assert.Equal(0, await session.Query<Person, PersonByNameCol>(collection: "Col1").Where(x => x.Name.IsNotInAny<PersonByBothNamesCol>(y => y.Firstname)).CountAsync());

                Assert.Equal(2, await session.Query("Col1").For<Person>().With<PersonByNameCol>().Where(x => x.Name.IsInAny<PersonByBothNamesCol>(y => y.Firstname)).CountAsync());

            }
        }

        [Fact]
        public async Task ShouldGetAndDeletePerCollection()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                await session.SaveAsync(bill, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>("Col1").FirstOrDefaultAsync();
                Assert.NotNull(person);

                person = await session.GetAsync<Person>(person.Id, "Col1");
                Assert.NotNull(person);

                session.Delete(person, "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>("Col1").FirstOrDefaultAsync();
                Assert.Null(person);
            }
        }

        [Fact]
        public virtual async Task ShouldIndexWithDateTime()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var dates = new[]
                {
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 4, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc)
                };

                var articles = dates.Select((x, i) => new Article
                {
                    PublishedUtc = x
                });


                foreach (var article in articles)
                {
                    await session.SaveAsync(article);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(10, await session.QueryIndex<ArticleByPublishedDate>().CountAsync());
                Assert.Equal(10, (await session.QueryIndex<ArticleByPublishedDate>().ListAsync()).Count());
                Assert.Equal(4, await session.QueryIndex<ArticleByPublishedDate>(x => x.PublishedDateTime == new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc)).CountAsync());

                var list = await session.QueryIndex<ArticleByPublishedDate>(x => x.PublishedDateTime < new DateTime(2011, 11, 2, 0, 0, 0, DateTimeKind.Utc)).ListAsync();
                Assert.Equal(4, list.Count());
            }
        }

        [Fact]
        public virtual async Task ShouldUpdateEntitiesFromSeparateSessions()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill);
                Assert.Equal(1, await session.Query<Person, PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>().Where(x => x.SomeName == "Bill").CountAsync());

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                bill.Firstname = "Bill2";
                await session.SaveAsync(bill);
                await session.FlushAsync();

                Assert.Equal(1, await session.Query<Person, PersonByName>().CountAsync());
                Assert.Equal(0, await session.QueryIndex<PersonByName>().Where(x => x.SomeName == "Bill").CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>().Where(x => x.SomeName == "Bill2").CountAsync());

                await session.SaveChangesAsync();
            }
        }

        [Fact]
        public async Task TrackDocumentQuery()
        {
            Person person1, person2;

            await using (var session = _store.CreateSession())
            {
                person1 = new Person { Firstname = "Bill" };
                await session.SaveAsync(person1);
                person2 = await session.Query<Person>().FirstOrDefaultAsync();

                await session.SaveChangesAsync();
            }

            Assert.Equal(person1, person2);
        }

        [Theory]
        [InlineData("second", 4)]
        [InlineData("minute", 5)]
        [InlineData("hour", 2)]
        [InlineData("day", 1)]
        [InlineData("month", 11)]
        [InlineData("year", 2011)]
        public async Task SqlDateFunctions(string method, int expected)
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var article = new Article
                {
                    PublishedUtc = new DateTime(2011, 11, 1, 2, 5, 4, DateTimeKind.Utc)
                };

                await session.SaveAsync(article);

                await session.SaveChangesAsync();
            }

            int result;

            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                var dialect = _store.Configuration.SqlDialect;
                var sql = "SELECT " + dialect.RenderMethod(method, dialect.QuoteForColumnName(nameof(ArticleByPublishedDate.PublishedDateTime))) + " FROM " + dialect.QuoteForTableName(TablePrefix + nameof(ArticleByPublishedDate), _store.Configuration.Schema);
                result = await connection.QueryFirstOrDefaultAsync<int>(sql);
            }

            Assert.Equal(expected, result);
        }

        [Fact]
        public async Task SqlNowFunction()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            var now = DateTime.UtcNow;

            await using (var session = _store.CreateSession())
            {
                for (var i = 1; i < 11; i++)
                {
                    await session.SaveAsync(new Article
                    {
                        PublishedUtc = now.AddDays(i)
                    });
                    await session.SaveAsync(new Article
                    {
                        PublishedUtc = now.AddDays(-i)
                    });
                }

                await session.SaveChangesAsync();
            }

            int publishedInTheFutureResult, publishedInThePastResult;

            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                var dialect = _store.Configuration.SqlDialect;

                var publishedInTheFutureSql = "SELECT count(1) FROM " + dialect.QuoteForTableName(TablePrefix + nameof(ArticleByPublishedDate), _store.Configuration.Schema) + " WHERE " + dialect.QuoteForColumnName(nameof(ArticleByPublishedDate.PublishedDateTime)) + " > " + dialect.RenderMethod("now");
                publishedInTheFutureResult = await connection.QueryFirstOrDefaultAsync<int>(publishedInTheFutureSql);

                var publishedInThePastSql = "SELECT count(1) FROM " + dialect.QuoteForTableName(TablePrefix + nameof(ArticleByPublishedDate), _store.Configuration.Schema) + " WHERE " + dialect.QuoteForColumnName(nameof(ArticleByPublishedDate.PublishedDateTime)) + " < " + dialect.RenderMethod("now");
                publishedInThePastResult = await connection.QueryFirstOrDefaultAsync<int>(publishedInThePastSql);
            }

            Assert.Equal(10, publishedInTheFutureResult);
            Assert.Equal(10, publishedInThePastResult);
        }

        [Fact]
        public virtual async Task CanUseStaticMethodsInLinqQueries()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var bill = new Person
            {
                Firstname = "BILL",
                Lastname = "GATES"
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<PersonByName>().Where(x => x.SomeName == PersonByName.Normalize(bill.Firstname)).CountAsync());
            }
        }

        [Fact]
        public virtual async Task ShouldRemoveGroupKey()
        {
            _store.RegisterIndexes<UserByRoleNameIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var user = new User
                {
                    UserName = "admin",
                    NormalizedUserName = "ADMIN",
                    RoleNames = { "administrator", "editor" }
                };

                await session.SaveAsync(user);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var user = await session.Query<User>().FirstOrDefaultAsync();
                user.RoleNames.Remove("editor");
                await session.SaveAsync(user);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.QueryIndex<UserByRoleNameIndex>().CountAsync());
                Assert.Equal(1, await session.Query<User, UserByRoleNameIndex>(x => x.RoleName == "administrator").CountAsync());
                Assert.Equal(0, await session.Query<User, UserByRoleNameIndex>(x => x.RoleName == "editor").CountAsync());
            }
        }

        [Fact]
        public virtual async Task ShouldAddGroupKey()
        {
            _store.RegisterIndexes<UserByRoleNameIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var user = new User
                {
                    UserName = "admin",
                    NormalizedUserName = "ADMIN",
                    RoleNames = { "administrator" }
                };

                await session.SaveAsync(user);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var user = await session.Query<User>().FirstOrDefaultAsync();
                user.RoleNames.Add("editor");
                await session.SaveAsync(user);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.QueryIndex<UserByRoleNameIndex>().CountAsync());
                Assert.Equal(1, await session.Query<User, UserByRoleNameIndex>(x => x.RoleName == "administrator").CountAsync());
                Assert.Equal(1, await session.Query<User, UserByRoleNameIndex>(x => x.RoleName == "editor").CountAsync());
            }
        }

        [Fact]
        public virtual void ShouldAlterColumn()
        {
            var table = "Table1";
            var column1 = "Column1";

            using var connection = _store.Configuration.ConnectionFactory.CreateConnection();
            connection.Open();

            try
            {
                using var transaction = connection.BeginTransaction(_store.Configuration.IsolationLevel);

                var builder = new SchemaBuilder(_store.Configuration, transaction);

                builder.DropTable(table);

                transaction.Commit();
            }
            catch
            {
                // Do nothing if the table can't be dropped
            }

            using (var transaction = connection.BeginTransaction(_store.Configuration.IsolationLevel))
            {

                var builder = new SchemaBuilder(_store.Configuration, transaction);

                builder.CreateTable(table, table => table.Column<string>(column1));

                transaction.Commit();
            }

            using (var transaction = connection.BeginTransaction(_store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(_store.Configuration, transaction);

                builder.AlterTable(table, table => table
                        .AlterColumn(column1, column => column
                        .WithType(typeof(string), 250)
                        .WithLength(250)));

                transaction.Commit();
            }
        }

        [Fact]
        public virtual async Task ShouldGateQuery()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                for (var i = 0; i < 20; i++)
                {
                    await session.SaveAsync(new Person { Firstname = $"Foo {i}" });
                }

                await session.SaveChangesAsync();
            }

            var swGated = new Stopwatch();
            var swNonGated = new Stopwatch();
            var gatedCounter = 0;
            var nonGatedCounter = 0;

            var concurrency = 16;
            var MaxTransactions = 50000;

            var counter = 0;
            var stopping = false;

            // Warmup

            var tasks = Enumerable.Range(1, concurrency).Select(i => Task.Run(async () =>
            {
                while (!stopping && Interlocked.Add(ref counter, 1) < MaxTransactions)
                {
                    await using var session = _store.CreateSession();
                    await session.Query().For<Person>().With<PersonByName>().ListAsync();
                    await session.Query().For<Person>().With<PersonByName>(x => x.SomeName == "Steve").ListAsync();
                    await session.Query().For<Person>().With<PersonByName>().Where(x => x.SomeName == "Steve").ListAsync();
                }
            })).ToList();

            await Task.Delay(TimeSpan.FromSeconds(3));

            // Flushing tasks
            stopping = true;

            await Task.WhenAll(tasks);

            stopping = false;
            counter = 0;

            // Gated queries

            swGated.Restart();

            tasks = Enumerable.Range(1, concurrency).Select(i => Task.Run(async () =>
            {
                while (!stopping && Interlocked.Add(ref counter, 1) < MaxTransactions)
                {
                    await using var session = _store.CreateSession();
                    await session.Query().For<Person>().With<PersonByName>().ListAsync();
                    await session.Query().For<Person>().With<PersonByName>(x => x.SomeName == "Steve").ListAsync();
                    await session.Query().For<Person>().With<PersonByName>().Where(x => x.SomeName == "Steve").ListAsync();
                }

                gatedCounter = counter;
                swGated.Stop();
            })).ToList();

            await Task.Delay(TimeSpan.FromSeconds(3));

            // Flushing tasks
            stopping = true;

            await Task.WhenAll(tasks);

            stopping = false;
            counter = 0;

            // Non-gated queries

            _store.Configuration.DisableQueryGating();

            swNonGated.Restart();

            tasks = Enumerable.Range(1, concurrency).Select(i => Task.Run(async () =>
            {
                while (!stopping && Interlocked.Add(ref counter, 1) < MaxTransactions)
                {
                    await using var session = _store.CreateSession();
                    await session.Query().For<Person>().With<PersonByName>().ListAsync();
                    await session.Query().For<Person>().With<PersonByName>(x => x.SomeName == "Steve").ListAsync();
                    await session.Query().For<Person>().With<PersonByName>().Where(x => x.SomeName == "Steve").ListAsync();
                }

                nonGatedCounter = counter;
                swNonGated.Stop();
            })).ToList();

            await Task.Delay(TimeSpan.FromSeconds(3));

            // Flushing tasks
            stopping = true;

            await Task.WhenAll(tasks);

            var previousColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"{gatedCounter} gated queries in {swGated.Elapsed}");
            Console.WriteLine($"{nonGatedCounter} non-gated in {swNonGated.Elapsed}");
            Console.WriteLine($"Gated: {gatedCounter * 1000 / swGated.ElapsedMilliseconds:n0} tps; NonGated: {nonGatedCounter * 1000 / swNonGated.ElapsedMilliseconds:n0} tps");
            Console.ForegroundColor = previousColor;
        }

        [Fact]
        public virtual async Task ShouldPopulateIdFieldWithPrivateSetter()
        {
            Tree oak;

            await using (var session = _store.CreateSession())
            {
                oak = new Tree
                {
                    Type = "Oak",
                    HeightInInches = 375
                };

                await session.SaveAsync(oak);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(oak.Id, (await session.Query<Tree>().FirstOrDefaultAsync()).Id);
            }
        }

        [Fact]
        public virtual async Task ShouldConvertDateTimeToUtc()
        {
            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2013, 1, 21, 0, 0, 0, DateTimeKind.Local) });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var article = await session.Query<Article>().FirstOrDefaultAsync();

                Assert.NotNull(article);
                Assert.Equal(DateTimeKind.Utc, article.PublishedUtc.Kind);
                Assert.Equal(new DateTime(2013, 1, 21, 0, 0, 0, DateTimeKind.Local).ToUniversalTime(), article.PublishedUtc.ToUniversalTime());
            }
        }

        [Fact]
        public async Task ShouldOrderCaseInsensitively()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "D" });
                await session.SaveAsync(new Person { Firstname = "b" });
                await session.SaveAsync(new Person { Firstname = "G" });
                await session.SaveAsync(new Person { Firstname = "F" });
                await session.SaveAsync(new Person { Firstname = "c" });
                await session.SaveAsync(new Person { Firstname = "e" });
                await session.SaveAsync(new Person { Firstname = "A" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync();

                Assert.Equal("A", results.ElementAt(0).Firstname);
                Assert.Equal("b", results.ElementAt(1).Firstname);
                Assert.Equal("c", results.ElementAt(2).Firstname);
                Assert.Equal("D", results.ElementAt(3).Firstname);
                Assert.Equal("e", results.ElementAt(4).Firstname);
                Assert.Equal("F", results.ElementAt(5).Firstname);
                Assert.Equal("G", results.ElementAt(6).Firstname);
            }
        }

        [Fact]
        public async Task ShouldOrderWithoutDuplicates()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "D" });
                await session.SaveAsync(new Person { Firstname = "G" });
                await session.SaveAsync(new Person { Firstname = "F" });
                await session.SaveAsync(new Person { Firstname = "A" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).SkipDeduplication().ListAsync();

                Assert.Equal("A", results.ElementAt(0).Firstname);
                Assert.Equal("D", results.ElementAt(1).Firstname);
                Assert.Equal("F", results.ElementAt(2).Firstname);
                Assert.Equal("G", results.ElementAt(3).Firstname);
            }
        }

        [Fact]
        public async Task ShouldQueryOrderByRandom()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 100; i++)
                {
                    await session.SaveAsync(new Person { Firstname = i < 50 ? "D" : "E" });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.Query<Person, PersonByName>().OrderByRandom().ListAsync();

                var idArray = Enumerable.Range(1, 100).ToArray();
                Assert.NotEqual(idArray, results.Select(x => x.Id));
            }
        }

        [Fact]
        public async Task ShouldQueryThenByRandom()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 100; i++)
                {
                    await session.SaveAsync(new Person { Firstname = i < 50 ? "D" : "E" });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ThenByRandom().ListAsync();

                var first50Persons = results.Take(50);
                Assert.All(first50Persons, person => Assert.Equal("D", person.Firstname));
                var idArray = Enumerable.Range(1, 50).ToArray();
                Assert.NotEqual(idArray, first50Persons.Select(x => x.Id));
            }
        }

        [Fact]
        public async Task ShouldImportDetachedObject()
        {
            var bill = new Person
            {
                Firstname = "Bill",
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill);

                Assert.Single(await session.Query<Person>().ListAsync());
                Assert.True(bill.Id > 0);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                bill = new Person
                {
                    Id = bill.Id,
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                session.Import(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var all = await session.Query<Person>().ListAsync();
                Assert.Single(all);
                Assert.Equal("Gates", all.First().Lastname);
            }
        }

        [Fact]
        public async Task ShouldHandleNullableFields()
        {
            _store.RegisterIndexes<PersonByNullableAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                var elon = new Person
                {
                    Firstname = "Elon",
                    Lastname = "Musk",
                    Age = 12
                };

                var isaac = new Person
                {
                    Firstname = "Isaac",
                    Lastname = "Newton",
                    Age = 376
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(elon);
                await session.SaveAsync(isaac);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(3, await session.Query<Person, PersonByNullableAge>().CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByNullableAge>(x => x.Age == null).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldHandleBooleanConstants()
        {
            await using (var session = _store.CreateSession())
            {
                var user = new User
                {
                    UserName = "admin",
                    NormalizedUserName = "ADMIN",
                    RoleNames = { "administrator", "editor" }
                };

                await session.SaveAsync(user);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                string roleName = null;
                var result1 = await session
                    .QueryIndex<UserByRoleNameIndex>(x => roleName == null || roleName == x.RoleName)
                    .FirstOrDefaultAsync();

                var result2 = await session
                    .QueryIndex<UserByRoleNameIndex>(x => null == roleName || roleName == x.RoleName)
                    .FirstOrDefaultAsync();

                var result3 = await session
                    .QueryIndex<UserByRoleNameIndex>(x => null == null || roleName == x.RoleName)
                    .FirstOrDefaultAsync();

                Assert.Null(result1);
                Assert.Null(result2);
                Assert.Null(result3);
            }
        }

        [Fact]
        public async Task ShouldLogSql()
        {
            var logger = new FakeLogger<CoreTests>();

            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                    Age = 50
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            Assert.NotNull(logger.LatestRecord);
        }

        [Fact]
        public async Task ShouldNotGenerateDeleteStatementsForFilteredIndexProviders()
        {
            var logger = new FakeLogger<CoreTests>();

            _store.Configuration.Logger = logger;

            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexFilterProvider1>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "A" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.Query<Person, PersonByName>().ListAsync();
                Assert.Equal("A", results.ElementAt(0).Firstname);
                session.Delete(results.First());

                await session.SaveChangesAsync();
            }

            var logs = string.Join(Environment.NewLine, logger.Collector.GetSnapshot().Select(record => record.Message));
            Assert.NotEmpty(logs);
            Assert.DoesNotContain("PersonByAge", logs);
        }

        [Fact]
        public async Task ShouldNotReloadDocumentWhenDeletingLoadedEntity()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            var previousLogger = _store.Configuration.Logger;
            _store.Configuration.Logger = logger;

            try
            {
                await using (var session = _store.CreateSession())
                {
                    var bill = await session.Query<Person, PersonByName>(x => x.SomeName == "Bill").FirstOrDefaultAsync();
                    Assert.NotNull(bill);

                    // Only record the statements executed when the entity is deleted
                    logger.Collector.Clear();

                    session.Delete(bill);

                    await session.SaveChangesAsync();
                }
            }
            finally
            {
                _store.Configuration.Logger = previousLogger;
            }

            // The document was already loaded, it should not be queried again to be deleted.
            var logs = string.Join(Environment.NewLine, logger.Collector.GetSnapshot().Select(record => record.Message));
            Assert.Contains("delete from", logs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("select", logs, StringComparison.OrdinalIgnoreCase);

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal("Steve", (await session.Query<Person, PersonByName>().FirstOrDefaultAsync()).Firstname);
            }
        }

        [Fact]
        public async Task ShouldNotDeserializePreviousVersionWhenUpdatingMapIndexes()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();
            }

            var serializer = _store.Configuration.ContentSerializer;
            var countingSerializer = new CountingContentSerializer(serializer);

            try
            {
                _store.Configuration.ContentSerializer = countingSerializer;

                await using (var session = _store.CreateSession())
                {
                    var bill = await session.Query<Person, PersonByName>(x => x.SomeName == "Bill").FirstOrDefaultAsync();
                    Assert.Equal(1, countingSerializer.Deserializations);

                    bill.Firstname = "William";
                    await session.SaveAsync(bill);

                    await session.SaveChangesAsync();
                }

                // Only the load deserialized the document, updating a map index doesn't need the previous version.
                Assert.Equal(1, countingSerializer.Deserializations);
            }
            finally
            {
                _store.Configuration.ContentSerializer = serializer;
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Null(await session.Query<Person, PersonByName>(x => x.SomeName == "Bill").FirstOrDefaultAsync());
                Assert.Equal("William", (await session.Query<Person, PersonByName>(x => x.SomeName == "William").FirstOrDefaultAsync()).Firstname);
                Assert.Equal(1, await session.QueryIndex<PersonByName>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldNotDeduplicateQueriesWithoutJoinsOrPaging()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });
                await session.SaveAsync(new Person { Firstname = "Paul" });

                await session.SaveChangesAsync();
            }

            var previousLogger = _store.Configuration.Logger;

            try
            {
                await using (var session = _store.CreateSession())
                {
                    var firstQueryLogger = new FakeLogger<CoreTests>();
                    _store.Configuration.Logger = firstQueryLogger;

                    // Without a join, a document can't be returned more than once
                    Assert.Equal(3, (await session.Query<Person>().ListAsync()).Count);
                    Assert.DoesNotContain("IndexQuery", string.Join(Environment.NewLine, firstQueryLogger.Collector.GetSnapshot().Select(record => record.Message)));

                    var secondQueryLogger = new FakeLogger<CoreTests>();
                    _store.Configuration.Logger = secondQueryLogger;

                    // Paged queries are applied on the document ids, without grouping them
                    Assert.Equal(new[] { "Steve" }, (await session.Query<Person>().Skip(1).Take(1).ListAsync()).Select(x => x.Firstname));
                    var secondLogs = string.Join(Environment.NewLine, secondQueryLogger.Collector.GetSnapshot().Select(record => record.Message));
                    Assert.Contains("IndexQuery", secondLogs);
                    Assert.DoesNotContain("GROUP BY", secondLogs);

                    var thirdQueryLogger = new FakeLogger<CoreTests>();
                    _store.Configuration.Logger = thirdQueryLogger;

                    // Including when de-duplication is disabled
                    Assert.Equal(new[] { "Steve" }, (await session.Query<Person>().NoDuplicates().Skip(1).Take(1).ListAsync()).Select(x => x.Firstname));
                    Assert.Contains("IndexQuery", string.Join(Environment.NewLine, thirdQueryLogger.Collector.GetSnapshot().Select(record => record.Message)));

                    var fourthQueryLogger = new FakeLogger<CoreTests>();
                    _store.Configuration.Logger = fourthQueryLogger;

                    // With a join, the results are de-duplicated
                    Assert.Equal(new[] { "Bill", "Paul", "Steve" }, (await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync()).Select(x => x.Firstname));
                    Assert.Contains("IndexQuery", string.Join(Environment.NewLine, fourthQueryLogger.Collector.GetSnapshot().Select(record => record.Message)));
                }
            }
            finally
            {
                _store.Configuration.Logger = previousLogger;
            }
        }

        [Fact]
        public async Task ShouldNotUpdateReduceIndexWhenDocumentWasDeletedByAnotherSession()
        {
            _store.RegisterIndexes<ArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc) });
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1, 0, 0, 0, DateTimeKind.Utc) });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var article = await session.Query().For<Article>().FirstOrDefaultAsync();

                await using (var otherSession = _store.CreateSession())
                {
                    otherSession.Delete(await otherSession.Query().For<Article>().FirstOrDefaultAsync());

                    await otherSession.SaveChangesAsync();
                }

                session.Delete(article);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query().For<Article>().CountAsync());
                Assert.Equal(1, (await session.QueryIndex<ArticlesByDay>().FirstOrDefaultAsync())?.Count);
            }
        }

        [Fact]
        public async Task ShouldFlushAgainAfterDeletingEntity()
        {
            await using (var session = _store.CreateSession())
            {
                // The entity is tracked after it was saved and flushed
                var bill = new Person { Firstname = "Bill" };
                await session.SaveAsync(bill);
                await session.FlushAsync();

                session.Delete(bill);
                await session.FlushAsync();

                await session.SaveAsync(new Person { Firstname = "Steve" });
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // The entity is updated and deleted in the same flush
                var steve = await session.Query<Person>().FirstOrDefaultAsync();
                await session.SaveAsync(steve);

                session.Delete(steve);
                await session.FlushAsync();

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.Query<Person>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldRejectIsInValuesThatCanChangeInCompiledQueries()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });
                await session.SaveAsync(new Person { Firstname = "Paul" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Throws<NotSupportedException>(() => session.ExecuteQuery(new PersonByNamesQuery("Bill")));

                // Literal values are the same for each execution
                Assert.Equal(2, await session.ExecuteQuery(new PersonByLiteralNamesQuery()).CountAsync());
            }
        }

        private sealed class CountingContentSerializer : IContentSerializer
        {
            private readonly IContentSerializer _serializer;

            public CountingContentSerializer(IContentSerializer serializer)
            {
                _serializer = serializer;
            }

            public int Deserializations { get; private set; }

            public object Deserialize(string content, Type type)
            {
                Deserializations++;
                return _serializer.Deserialize(content, type);
            }

            public string Serialize(object item)
            {
                return _serializer.Serialize(item);
            }
        }

        [Fact]
        public async Task ShouldGenerateDeleteStatementsForFilteredIndexProviders()
        {
            var logger = new FakeLogger<CoreTests>();

            _store.Configuration.Logger = logger;

            _store.RegisterIndexes<PersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexFilterProvider2>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "A" });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var results = await session.Query<Person, PersonByName>().ListAsync();
                Assert.Equal("A", results.ElementAt(0).Firstname);
                session.Delete(results.First());

                await session.SaveChangesAsync();
            }

            var logs = string.Join(Environment.NewLine, logger.Collector.GetSnapshot().Select(record => record.Message));
            Assert.NotEmpty(logs);
            Assert.Contains("PersonByAge", logs);
        }

        [Fact]
        public async Task ShouldCreateMoreObjectThanIdBlock()
        {
            long lastId = 0;
            long firstId = 0;

            await using (var session = _store.CreateSession())
            {
                for (var k = 0; k < 1000; k++)
                {
                    var person = new Person { Firstname = "Bill" };
                    await session.SaveAsync(person);
                    lastId = person.Id;

                    if (firstId == 0)
                    {
                        firstId = person.Id;
                    }
                }

                await session.SaveChangesAsync();
            }

            Assert.Equal(firstId + 1000 - 1, lastId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Col1")]
        public async Task ShouldGenerateIdsConcurrently(string collection)
        {
            var cts = new CancellationTokenSource(10000);
            var concurrency = 5;
            var man = new ManualResetEventSlim();
            var MaxTransactions = 1000;
            long lastId = 0;
            var results = new bool[MaxTransactions + concurrency];

            var tasks = Enumerable.Range(1, concurrency).Select(i => Task.Run(async () =>
            {
                long taskId;
                man.Wait();

                while (!cts.IsCancellationRequested)
                {
                    lastId = taskId = await _store.Configuration.IdGenerator.GetNextIdAsync(collection);

                    if (taskId > MaxTransactions)
                    {
                        break;
                    }

                    Assert.False(results[taskId], $"Found duplicate identifier: '{taskId}'");
                    results[taskId] = true;

                    Debug.WriteLine($"{i}:{taskId}");
                }
            })).ToList();

            await Task.Delay(1000);
            man.Set();
            await Task.WhenAll(tasks);

            Assert.True(lastId >= MaxTransactions, $"lastId: {lastId}");
        }

        [Fact]
        public async Task ShouldNotDuplicateCommandsWhenCommitFails()
        {
            await using var session = (Session)_store.CreateSession();
            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await session.SaveAsync(bill);

            // Create a command that will throw an exception
            // Use an order of 4 so it will be at the end of the list
            session._commands = new List<IIndexCommand>
                {
                    new FailingCommand(new Document())
                };

            await Assert.ThrowsAnyAsync<Exception>(async () => await session.SaveChangesAsync());

            Assert.Null(session._commands);
        }

        [Fact]
        public async Task ShouldEmitTelemetryForCommands()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            var dialect = _store.Configuration.SqlDialect;
            var systemName = dialect.Name switch
            {
                "Sqlite" => "sqlite",
                "SqlServer" => "microsoft.sql_server",
                "PostgreSql" => "postgresql",
                "MySql" => "mysql",
                _ => throw new InvalidOperationException(dialect.Name),
            };

            var documentTable = TablePrefix + "Document";

            if (!string.IsNullOrEmpty(_store.Configuration.Schema))
            {
                documentTable = _store.Configuration.Schema + "." + documentTable;
            }

            using var telemetry = new TelemetryCollector();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });

                await session.FlushAsync();

                // No wrapper: the commands are given the transaction of the provider, on its connection.
                var connection = await session.CreateConnectionAsync();

                Assert.Same(connection, session.CurrentTransaction.Connection);
                Assert.Same(connection.GetType().Assembly, session.CurrentTransaction.GetType().Assembly);

                await session.SaveChangesAsync();

                Assert.True(session.Statistics.Commands > 0);
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByName>().CountAsync());
                Assert.Equal(2, (await session.Query<Person>().ListAsync()).Count());
                Assert.Equal(2, session.Statistics.Commands);
                Assert.Equal(2, session.Statistics.DocumentsRead);
            }

            var spans = telemetry.DbSpans;

            Assert.All(spans, span =>
            {
                Assert.Equal(systemName, span.GetTagItem("db.system.name"));
                Assert.False(string.IsNullOrEmpty((string)span.GetTagItem("db.namespace")));
                Assert.Equal(ActivityStatusCode.Unset, span.Status);
                Assert.Null(span.GetTagItem("db.query.text"));
            });

            Assert.Contains(spans, x => x.DisplayName == "SELECT " + documentTable);
            Assert.Single(spans, x => (string)x.GetTagItem("db.operation.name") == "COMMIT");

            // The inserts of both documents and of their indexes
            if (dialect.SupportsBatching)
            {
                var batch = spans.Single(x => (string)x.GetTagItem("db.operation.name") == "BATCH INSERT");

                Assert.Equal(4, batch.GetTagItem("db.operation.batch.size"));
                Assert.Null(batch.GetTagItem("db.collection.name"));
            }
            else
            {
                Assert.Equal(2, spans.Count(x => x.DisplayName == "INSERT " + documentTable));
            }

            var durations = telemetry.Measurements.Where(x => x.Instrument == "db.client.operation.duration").ToArray();

            Assert.Equal(spans.Count, durations.Length);
            Assert.All(durations, x => Assert.Equal(systemName, x.Tags["db.system.name"]));
        }

        [Fact]
        public async Task ShouldEmitTelemetryForFailedCommands()
        {
            using var telemetry = new TelemetryCollector();

            await using var session = _store.CreateSession();

            var exception = await Assert.ThrowsAnyAsync<DbException>(() => session.Query<Person, TelemetryTests.MissingTableIndex>().ListAsync());

            var span = telemetry.DbSpans.Single();

            Assert.Equal(ActivityStatusCode.Error, span.Status);
            Assert.Equal(exception.GetType().FullName, span.GetTagItem("error.type"));
            Assert.Equal(exception.GetType().FullName, telemetry.Measurements.Single(x => x.Instrument == "db.client.operation.duration").Tags["error.type"]);
        }

        [Fact]
        public async Task ShouldCollectTheTelemetryOfTheDriverWhenSubscribed()
        {
            var driver = _store.Configuration.SqlDialect.DriverTelemetryName;

            using var telemetry = new TelemetryCollector(driver is null ? [] : [driver]);

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Single(await session.Query<Person>().ListAsync());
            }

            var yesSqlSpans = telemetry.DbSpans;

            // Only the duration of Npgsql measures the same work as YesSql.
            var duplicates = telemetry.Instruments.Where(YesSqlTelemetry.IsDuplicateDriverInstrument).ToArray();

            if (driver == "Npgsql")
            {
                Assert.Equal("db.client.operation.duration", Assert.Single(duplicates).Name);
                Assert.Contains(telemetry.Measurements, x => x.Meter == driver && x.Instrument == "db.client.operation.duration");
            }
            else
            {
                Assert.Empty(duplicates);
            }

            if (driver is null)
            {
                Assert.All(telemetry.Spans, x => Assert.Equal(YesSqlTelemetry.Name, x.Source.Name));
                Assert.All(yesSqlSpans, x => Assert.Equal(ActivityKind.Client, x.Kind));

                return;
            }

            Assert.Contains(driver, YesSqlTelemetry.DriverActivitySources);
            Assert.Contains(driver, YesSqlTelemetry.DriverMeters);
            Assert.Contains(telemetry.Instruments, x => x.Meter.Name == driver);

            // A database call has one client span, the one of the driver, in the YesSql span holding the table.
            var driverSpans = telemetry.Spans.Where(x => x.Source.Name == driver && x.Kind == ActivityKind.Client).ToArray();

            Assert.NotEmpty(driverSpans);
            Assert.All(yesSqlSpans, x => Assert.Equal(ActivityKind.Internal, x.Kind));
            Assert.Contains(driverSpans, x => yesSqlSpans.Any(y => y.SpanId == x.ParentSpanId));
        }

        [Fact]
        public async Task ShouldResolveManyTypes()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                var lion = new Animal
                {
                    Name = "Lion"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(lion);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var all = await session.Query().Any().ListAsync();

                Assert.Equal(2, all.Count());
                Assert.Contains(all, x => x is Person);
                Assert.Contains(all, x => x is Animal);
            }
        }

        [Fact]
        public async Task ShouldReturnDistinctDocuments()
        {
            // The INNER JOIN with the index returns 2 records for the same document.
            // Here we ensure that a GROUP BY is issued to resolve this.
            // DISTINCT queries would require applying it on all fields that need to be read including the JSON payload

            _store.RegisterIndexes<EmailByAttachmentProvider>();

            await using (var session = _store.CreateSession())
            {
                var email = new Email()
                {
                    Date = DateTime.Now,
                    Attachments = new List<Attachment>()
                    {
                        new Attachment("resume.doc"),
                        new Attachment("letter.doc"),
                        new Attachment("photo.jpg")
                    }
                };

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var result = await session.Query<Email, EmailByAttachment>().Where(e => e.AttachmentName.EndsWith(".doc")).ListAsync();

                Assert.Single(result);
            }
        }

        [Fact]
        public async Task ShouldReturnNonUniqueResultsWithDistinctOption()
        {
            // Query a page of documents, but collisions in the results should trigger database round-trips to fill the page
            _store.RegisterIndexes<EmailByAttachmentProvider>();

            await using (var session = _store.CreateSession())
            {
                // Creates 30 emails with 3 attachments each

                for (var i = 0; i < 30; i++)
                {
                    var email = new Email()
                    {
                        Date = DateTime.Now,
                        Attachments = new List<Attachment>()
                        {
                            new Attachment("resume.doc"),
                            new Attachment("letter.doc"),
                            new Attachment("photo.jpg")
                        }
                    };

                    await session.SaveAsync(email);
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var result1 = await session.Query<Email, EmailByAttachment>().Where(e => e.AttachmentName.EndsWith(".doc")).Take(10).ListAsync();
                var count1 = await session.Query<Email, EmailByAttachment>().Where(e => e.AttachmentName.EndsWith(".doc")).CountAsync();

                Assert.Equal(10, result1.Count());
                Assert.Equal(30, count1);

                var result2 = await session.Query<Email, EmailByAttachment>().Where(e => e.AttachmentName.EndsWith(".doc")).Skip(20).Take(40).ListAsync();

                Assert.Equal(10, result2.Count());
            }
        }

        [Fact]
        public async Task ShouldCountDocumentsFromIndexes()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();
            _store.RegisterIndexes<ExclusivePersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });
                await session.SaveAsync(new Person { Firstname = "Paul", Age = 30 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(3, await session.Query<Person, PersonByName>().CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByName>(x => x.SomeName == "Bill", filterType: true).CountAsync());
                Assert.Equal(2, await session.Query<Person, PersonByAge>(x => x.Adult).With<PersonByName>(x => x.SomeName != "Steve").CountAsync());
                Assert.Equal(2, await session.Query<Person>().Any(
                    x => x.With<PersonByName>(x => x.SomeName == "Bill"),
                    x => x.With<PersonByAge>(x => x.Age < 18)).CountAsync());
                Assert.Equal(1, await session.Query<Person>().All(
                    x => x.With<PersonByName>(x => x.SomeName == "Bill"),
                    x => x.With<PersonByAge>(x => x.Adult)).CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(5, countQueries.Length);
            Assert.All(countQueries, sql => Assert.False(ReferencesDocumentTable(sql), sql));
        }

        [Fact]
        public async Task ShouldCountDocumentsWithDocumentTableByDefault()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person, PersonByName>().CountAsync());
            }

            Assert.True(ReferencesDocumentTable(Assert.Single(GetCountQueries(logger))));
        }

        [Fact]
        public async Task ShouldCountDocumentsWithDocumentTableWhenFilterIsSql()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Person { Firstname = "Steve" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                var documentId = _store.Configuration.SqlDialect.QuoteForTableName(_store.Configuration.TablePrefix + _store.Configuration.TableNameConvention.GetDocumentTable(""), _store.Configuration.Schema)
                    + "." + _store.Configuration.SqlDialect.QuoteForColumnName("Id");

                Assert.Equal(1, await session.Query<Person, PersonByName>(x => x.SomeName == "Bill")
                    .Where(documentId + " > 0")
                    .CountAsync());
            }

            Assert.True(ReferencesDocumentTable(Assert.Single(GetCountQueries(logger))));
        }

        [Fact]
        public async Task ShouldCountDocumentsOnceFromIndexesWithMultipleRows()
        {
            _store.RegisterIndexes<ExclusiveEmailByAttachmentProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 3; i++)
                {
                    await session.SaveAsync(new Email
                    {
                        Date = DateTime.UtcNow,
                        Attachments = [new Attachment("resume.doc"), new Attachment("letter.doc"), new Attachment("photo.jpg")],
                    });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(3, await session.Query<Email, EmailByAttachment>().CountAsync());
                Assert.Equal(3, await session.Query<Email, EmailByAttachment>(e => e.AttachmentName.EndsWith(".doc")).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCountDocumentsFromReduceIndexes()
        {
            _store.RegisterIndexes<ExclusiveArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 2) });

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var dayOfYear = new DateTime(2011, 11, 1).DayOfYear;

                Assert.Equal(3, await session.Query<Article, ArticlesByDay>().CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == dayOfYear).CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCountDocumentsWithDocumentTableWhenIndexIsProducedForAnotherType()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();
            _store.RegisterIndexes<AnimalNameIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Animal { Name = "Rex" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                // The index has a row for the animal, which only the type of the documents excludes.
                Assert.Equal(1, await session.Query<Person, PersonByName>(filterType: true).CountAsync());
                Assert.Equal(1, await session.Query<Animal, PersonByName>(filterType: true).CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(2, countQueries.Length);
            Assert.All(countQueries, sql => Assert.True(ReferencesDocumentTable(sql), sql));
        }

        [Fact]
        public async Task ShouldCountDocumentsWithDocumentTableWhenIndexIsProducedForAnotherTypeInSession()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                session.RegisterIndexes(new PersonAgeIndexProvider());

                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();

                Assert.Equal(1, await session.Query<Person, PersonByName>(filterType: true).CountAsync());

                // The result of the previous count doesn't apply anymore once another provider is registered.
                session.RegisterIndexes(new AnimalNameIndexProvider());

                await session.SaveAsync(new Animal { Name = "Rex" });

                await session.SaveChangesAsync();

                Assert.Equal(1, await session.Query<Person, PersonByName>(filterType: true).CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(2, countQueries.Length);
            Assert.False(ReferencesDocumentTable(countQueries[0]), countQueries[0]);
            Assert.True(ReferencesDocumentTable(countQueries[1]), countQueries[1]);
        }

        [Fact]
        public async Task ShouldCountDocumentsWithDocumentTableWhenFilterIsRawSql()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            var documentTable = _store.Configuration.TablePrefix + _store.Configuration.TableNameConvention.GetDocumentTable("");

            await using (var session = _store.CreateSession())
            {
                // A column of the document table, with and without the name of the table.
                Assert.Equal(1, await session.Query<Person, PersonByName>()
                    .Where(d => d.QuoteForTableName(documentTable, _store.Configuration.Schema) + "." + d.QuoteForColumnName("Id") + " > 0")
                    .CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByName>()
                    .Where(d => d.QuoteForColumnName("Version") + " >= 0")
                    .CountAsync());

                // The parameter of the condition on the type of the documents.
                Assert.Equal(1, await session.Query<Person, PersonByName>(filterType: true)
                    .Where(d => d.QuoteForColumnName(nameof(PersonByName.SomeName)) + " <> @Type")
                    .CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(3, countQueries.Length);
            Assert.All(countQueries, sql => Assert.True(ReferencesDocumentTable(sql), sql));
        }

        [Fact]
        public async Task ShouldCountDocumentsFromMapAndReduceIndexes()
        {
            _store.RegisterIndexes<ExclusiveArticleIndexProvider>();
            _store.RegisterIndexes<ExclusiveArticleByPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { Title = "First", PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { Title = "Second", PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { Title = "Third", PublishedUtc = new DateTime(2011, 11, 2) });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                var dayOfYear = new DateTime(2011, 11, 1).DayOfYear;

                Assert.Equal(1, await session.Query<Article, ArticleByPublishedDate>(x => x.Title == "First").With<ArticlesByDay>(x => x.DayOfYear == dayOfYear).CountAsync());
                Assert.Equal(2, await session.Query<Article, ArticlesByDay>(x => x.DayOfYear == dayOfYear, filterType: true).With<ArticleByPublishedDate>().CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(2, countQueries.Length);
            Assert.All(countQueries, sql => Assert.False(ReferencesDocumentTable(sql), sql));
        }

        [Fact]
        public async Task ShouldCountDocumentsFromIndexesInCollections()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProviderCol>("Col1");

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" }, collection: "Col1");
                await session.SaveAsync(new Person { Firstname = "Steve" }, collection: "Col1");

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByNameCol>("Col1").CountAsync());
                Assert.Equal(1, await session.Query<Person, PersonByNameCol>(x => x.Name == "Steve", "Col1").CountAsync());
                Assert.Equal(1, await session.ExecuteQuery(new PersonByNameColQuery("Steve"), "Col1").CountAsync());
            }

            var countQueries = GetCountQueries(logger);
            var indexTable = _store.Configuration.TablePrefix + _store.Configuration.TableNameConvention.GetIndexTable(typeof(PersonByNameCol), "Col1");

            Assert.Equal(3, countQueries.Length);
            Assert.All(countQueries, sql => Assert.False(ReferencesDocumentTable(sql, "Col1"), sql));
            Assert.All(countQueries, sql => Assert.Contains(indexTable, sql));
        }

        [Fact]
        public async Task ShouldCountDocumentsFromIndexesInCompiledQueries()
        {
            _store.RegisterIndexes<ExclusivePersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.ExecuteQuery(new PersonByNameOrAgeQuery(0, "Bill")).CountAsync());
                Assert.Equal(1, await session.ExecuteQuery(new PersonByNameOrAgeQuery(12, null)).CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(2, countQueries.Length);
            Assert.All(countQueries, sql => Assert.False(ReferencesDocumentTable(sql), sql));
        }

        [Fact]
        public async Task ShouldCountDocumentsFromIndexesWhenTypeIsNotFiltered()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person, PersonByName>().CountAsync());
            }

            Assert.False(ReferencesDocumentTable(Assert.Single(GetCountQueries(logger))));
        }

        [Fact]
        public async Task ShouldCountDocumentsOfAnyTypeWithDocumentTableWhenTypeIsNotFiltered()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();
            _store.RegisterIndexes<AnimalNameIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill" });
                await session.SaveAsync(new Animal { Name = "Rex" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByName>().CountAsync());
            }

            Assert.True(ReferencesDocumentTable(Assert.Single(GetCountQueries(logger))));
        }

        [Fact]
        public async Task ShouldCountDocumentsFromIndexesWhenOneIndexIsExclusive()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();
            _store.RegisterIndexes<PersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                // The index that isn't declared is joined to the exclusive one, which only has rows for this type.
                Assert.Equal(1, await session.Query<Person, PersonByAge>(x => x.Adult, filterType: true).With<PersonByName>().CountAsync());
            }

            Assert.False(ReferencesDocumentTable(Assert.Single(GetCountQueries(logger))));
        }

        [Fact]
        public async Task ShouldCountDocumentsFromIndexesDeclaredOnSession()
        {
            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                session.RegisterIndexes(new ExclusivePersonIndexProvider());

                await session.SaveAsync(new Person { Firstname = "Bill" });

                await session.SaveChangesAsync();

                Assert.Equal(1, await session.Query<Person, PersonByName>(filterType: true).CountAsync());
            }

            await using (var session = _store.CreateSession())
            {
                // Another session doesn't have the provider, so nothing declares the index for it.
                Assert.Equal(1, await session.Query<Person, PersonByName>(filterType: true).CountAsync());
            }

            var countQueries = GetCountQueries(logger);

            Assert.Equal(2, countQueries.Length);
            Assert.False(ReferencesDocumentTable(countQueries[0]), countQueries[0]);
            Assert.True(ReferencesDocumentTable(countQueries[1]), countQueries[1]);
        }

        [Fact]
        public async Task ShouldCountDocumentsWithDocumentTableWhenIndexIsDeclaredOnAnotherCollection()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProviderCol>("Col1");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.Query<Person, PersonByNameCol>(filterType: true).CountAsync());
            }

            Assert.True(ReferencesDocumentTable(Assert.Single(GetCountQueries(logger))));
        }

        [Fact]
        public async Task ShouldNotGroupQueriesOnSingleRecordIndexes()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve", "Paul", "Scott");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            // The page is applied on the document ids, and the order is kept by the outer query.
            var page = await session.Query<Person, PersonByName>().OrderByDescending(x => x.SomeName).Skip(1).Take(2).ListAsync();
            Assert.Equal(new[] { "Scott", "Paul" }, page.Select(x => x.Firstname));
            AssertNotGrouped(logger, deferred: true);

            logger.Collector.Clear();
            page = await session.Query<Person, PersonByName>(filterType: true).OrderBy(x => x.SomeName).ThenByDescending(x => x.Id).Take(2).ListAsync();
            Assert.Equal(new[] { "Bill", "Paul" }, page.Select(x => x.Firstname));
            AssertNotGrouped(logger, deferred: true);

            // A page without an order is ordered by document id.
            logger.Collector.Clear();
            page = await session.Query<Person, PersonByName>().Skip(3).Take(10).ListAsync();
            Assert.Equal("Scott", Assert.Single(page).Firstname);
            AssertNotGrouped(logger, deferred: true);

            // Without a page the order is still only applied on the document ids.
            logger.Collector.Clear();
            page = await session.Query<Person, PersonByName>(x => x.SomeName != "Bill").OrderBy(x => x.SomeName).ListAsync();
            Assert.Equal(new[] { "Paul", "Scott", "Steve" }, page.Select(x => x.Firstname));
            AssertNotGrouped(logger, deferred: true);

            // Without an order or a page there is nothing to apply on the document ids.
            logger.Collector.Clear();
            page = await session.Query<Person, PersonByName>().ListAsync();
            Assert.Equal(4, page.Count);
            AssertNotGrouped(logger, deferred: false);
        }

        [Fact]
        public async Task ShouldNotGroupQueriesJoiningSeveralSingleRecordIndexes()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();
            _store.RegisterIndexes<SingleRecordPersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });
                await session.SaveAsync(new Person { Firstname = "Paul", Age = 30 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                var persons = await session.Query<Person, PersonByAge>(x => x.Adult).With<PersonByName>(x => x.SomeName != "Steve").OrderByDescending(x => x.SomeName).ListAsync();
                Assert.Equal(new[] { "Paul", "Bill" }, persons.Select(x => x.Firstname));
                AssertNotGrouped(logger, deferred: true);

                logger.Collector.Clear();
                persons = await session.Query<Person>().Any(
                    x => x.With<PersonByName>(x => x.SomeName == "Bill"),
                    x => x.With<PersonByName>(x => x.SomeName == "Steve")).ListAsync();
                Assert.Equal(2, persons.Count);
                Assert.DoesNotContain("GROUP BY", logger.ToString());

                logger.Collector.Clear();
                Assert.Equal(2, await session.Query<Person>().Any(
                    x => x.With<PersonByName>(x => x.SomeName == "Bill"),
                    x => x.With<PersonByAge>(x => x.Age < 18)).CountAsync());
                Assert.Contains("count(*)", Assert.Single(GetCountQueries(logger)));
            }
        }

        [Fact]
        public async Task ShouldNotGroupQueriesOnSingleRecordIndexesForAnyDocumentType()
        {
            _store.RegisterIndexes<SingleRecordShapeIndexProvider<Circle>>();
            _store.RegisterIndexes<SingleRecordShapeIndexProvider<Square>>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Square { Size = 10 });
                await session.SaveAsync(new Square { Size = 20 });
                await session.SaveAsync(new Circle { Radius = 5 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                var shapes = await session.Query<Shape, ShapeIndex>(filterType: false).OrderBy(x => x.Name).ListAsync();

                Assert.Equal(3, shapes.Count);
                Assert.IsType<Circle>(shapes[0]);
                AssertNotGrouped(logger, deferred: true);

                logger.Collector.Clear();
                Assert.Equal(3, await session.Query<Shape, ShapeIndex>(filterType: false).CountAsync());
                Assert.Contains("count(*)", Assert.Single(GetCountQueries(logger)));
            }
        }

        [Fact]
        public async Task ShouldCountSingleRecordIndexesWithoutDistinct()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(1, await session.Query<Person, PersonByName>(x => x.SomeName == "Bill").CountAsync());
            }

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(*)", count);
            Assert.True(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task ShouldCountExclusiveSingleRecordIndexesFromIndexTablesWithoutDistinct()
        {
            _store.RegisterIndexes<SingleRecordExclusivePersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(2, await session.Query<Person, PersonByName>().CountAsync());
            }

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(*)", count);
            Assert.False(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task ShouldNotGroupCompiledQueriesOnSingleRecordIndexes()
        {
            _store.RegisterIndexes<SingleRecordPersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session2 = _store.CreateSession();

            Assert.Equal("Bill", Assert.Single(await session2.ExecuteQuery(new PersonByNameOrAgeQuery(0, "Bill")).ListAsync()).Firstname);
            Assert.DoesNotContain("GROUP BY", logger.ToString());
            Assert.Equal(1, await session2.ExecuteQuery(new PersonByNameOrAgeQuery(12, null)).CountAsync());
            Assert.Contains("count(*)", Assert.Single(GetCountQueries(logger)));
        }

        [Fact]
        public async Task ShouldGroupQueriesWithAnIndexNotDeclaredAsSingleRecord()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();
            _store.RegisterIndexes<MultipleRecordsPersonAgeIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Age = 50 });
                await session.SaveAsync(new Person { Firstname = "Steve", Age = 12 });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session2 = _store.CreateSession();

            var persons = await session2.Query<Person, PersonByName>().With<PersonByAge>().OrderBy(x => x.Age).ListAsync();

            Assert.Equal(new[] { "Steve", "Bill" }, persons.Select(x => x.Firstname));
            Assert.Contains("GROUP BY", logger.LatestRecord.Message);

            logger.Collector.Clear();
            Assert.Equal(2, await session2.Query<Person, PersonByName>().With<PersonByAge>().CountAsync());
            Assert.Contains("count(distinct", Assert.Single(GetCountQueries(logger)));
        }

        [Fact]
        public async Task ShouldGroupQueriesWhenSeveralProvidersProduceASingleRecordIndex()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();
            _store.RegisterIndexes<SecondSingleRecordPersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Person { Firstname = "Bill", Lastname = "Gates" });
                await session.SaveAsync(new Person { Firstname = "Steve", Lastname = "Ballmer" });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session2 = _store.CreateSession();

            Assert.Equal(2, (await session2.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync()).Count);
            Assert.Contains("GROUP BY", logger.LatestRecord.Message);
            Assert.Equal(2, await session2.Query<Person, PersonByName>().CountAsync());
        }

        [Fact]
        public async Task ShouldGroupQueriesWhenASessionProviderAlsoProducesASingleRecordIndex()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using (var session = _store.CreateSession())
            {
                await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync();
                Assert.DoesNotContain("GROUP BY", logger.LatestRecord.Message);

                session.RegisterIndexes(new SecondSingleRecordPersonIndexProvider());

                logger.Collector.Clear();
                await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync();
                Assert.Contains("GROUP BY", logger.LatestRecord.Message);
            }

            // The provider of another session doesn't apply.
            logger.Collector.Clear();

            await using (var session = _store.CreateSession())
            {
                await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync();
                Assert.DoesNotContain("GROUP BY", logger.LatestRecord.Message);
            }
        }

        [Fact]
        public async Task ShouldGroupQueriesWhenSingleRecordIsDeclaredOnAnotherCollection()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>("Col1");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).ListAsync();

            Assert.Contains("GROUP BY", logger.LatestRecord.Message);
        }

        [Fact]
        public async Task ShouldGroupQueriesOnReduceIndexesDeclaredAsSingleRecord()
        {
            _store.RegisterIndexes<SingleRecordArticleIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1) });
                await session.SaveAsync(new Article { PublishedUtc = new DateTime(2011, 11, 1) });

                await session.SaveChangesAsync();
            }

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session2 = _store.CreateSession();

            Assert.Equal(2, (await session2.Query<Article, ArticlesByDay>().OrderBy(x => x.DayOfYear).ListAsync()).Count);
            Assert.Contains("GROUP BY", logger.LatestRecord.Message);
            Assert.Equal(2, await session2.Query<Article, ArticlesByDay>().CountAsync());
            Assert.Contains("count(distinct", Assert.Single(GetCountQueries(logger)));
        }

        [Fact]
        public async Task NoIndexOptimizationsShouldIgnoreSingleRecordDeclarations()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            var persons = await session.Query<Person>().With<PersonByName>().OrderBy(x => x.SomeName).NoIndexOptimizations().ListAsync();

            Assert.Equal(new[] { "Bill", "Steve" }, persons.Select(x => x.Firstname));
            Assert.Contains("GROUP BY", logger.LatestRecord.Message);

            logger.Collector.Clear();
            Assert.Equal(2, await session.Query<Person>().With<PersonByName>().NoIndexOptimizations().CountAsync());
            Assert.Contains("count(distinct", Assert.Single(GetCountQueries(logger)));
        }

        [Fact]
        public async Task NoIndexOptimizationsShouldIgnoreExclusiveDeclarations()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            Assert.Equal(1, await session.Query<Person>().With<PersonByName>(x => x.SomeName == "Bill").NoIndexOptimizations().CountAsync());

            var count = Assert.Single(GetCountQueries(logger));

            Assert.True(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task NoIndexOptimizationsShouldIgnoreBothDeclarations()
        {
            _store.RegisterIndexes<SingleRecordExclusivePersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            Assert.Equal(2, (await session.Query<Person>().With<PersonByName>().OrderBy(x => x.SomeName).NoIndexOptimizations().ListAsync()).Count);
            Assert.Contains("GROUP BY", logger.LatestRecord.Message);

            logger.Collector.Clear();
            Assert.Equal(2, await session.Query<Person>().With<PersonByName>().NoIndexOptimizations().CountAsync());

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(distinct", count);
            Assert.True(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task NoIndexOptimizationsShouldApplyToCompiledQueries()
        {
            _store.RegisterIndexes<SingleRecordExclusivePersonIndexProvider>();

            await SavePersonsAsync("Bill");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            Assert.Equal(1, await session.ExecuteQuery(new PersonByNameNoIndexOptimizationsQuery("Bill")).CountAsync());

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(distinct", count);
            Assert.True(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task SkipDeduplicationShouldStillApplyWithNoIndexOptimizations()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            await session.Query<Person>().With<PersonByName>().NoIndexOptimizations().SkipDeduplication().ListAsync();

            Assert.DoesNotContain("GROUP BY", logger.ToString());
        }

        [Fact]
        public async Task AsNoTrackingShouldNotTrackLoadedDocuments()
        {
            await SavePersonsAsync("Bill");

            await using (var session = _store.CreateSession())
            {
                var first = await session.Query<Person>().AsNoTracking().FirstOrDefaultAsync();
                var listed = Assert.Single(await session.Query<Person>().AsNoTracking().ListAsync());
                var streamed = new List<Person>();

                await foreach (var item in session.Query<Person>().AsNoTracking().ToAsyncEnumerable())
                {
                    streamed.Add(item);
                }

                var streamedItem = Assert.Single(streamed);

                Assert.NotSame(first, listed);
                Assert.NotSame(first, streamedItem);
                Assert.NotSame(listed, streamedItem);

                var tracked = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotSame(first, tracked);

                first.Firstname = "Changed";
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal("Bill", (await session.Query<Person>().FirstOrDefaultAsync()).Firstname);
            }
        }

        [Fact]
        public async Task AsNoTrackingShouldBypassAlreadyTrackedEntities()
        {
            await SavePersonsAsync("Bill");

            await using var session = _store.CreateSession();

            var tracked = await session.Query<Person>().FirstOrDefaultAsync();
            tracked.Firstname = "Modified";

            var untracked = await session.Query<Person>().AsNoTracking().FirstOrDefaultAsync();

            Assert.NotSame(tracked, untracked);
            Assert.Equal("Bill", untracked.Firstname);
            Assert.Equal("Modified", tracked.Firstname);
            Assert.Same(tracked, await session.Query<Person>().FirstOrDefaultAsync());
        }

        [Fact]
        public async Task AsNoTrackingShouldPreserveIndexQueryChaining()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            await using var session = _store.CreateSession();

            IQuery<Person, PersonByName> query = session.Query<Person, PersonByName>()
                .AsNoTracking()
                .Where(x => x.SomeName == "Bill")
                .OrderBy(x => x.SomeName);

            var first = Assert.Single(await query.ListAsync());
            var second = await session.Query<Person, PersonByName>(x => x.SomeName == "Bill")
                .AsNoTracking()
                .FirstOrDefaultAsync();

            Assert.Equal("Bill", first.Firstname);
            Assert.NotSame(first, second);
            Assert.True(session.Import(first));
        }

        [Fact]
        public async Task AsNoTrackingShouldApplyToCompiledQueries()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await SavePersonsAsync("Bill");

            await using var session = _store.CreateSession();

            var compiledNoTracking1 = await session.ExecuteQuery(new PersonByNameNoTrackingQuery("Bill")).FirstOrDefaultAsync();
            var compiledNoTracking2 = await session.ExecuteQuery(new PersonByNameNoTrackingQuery("Bill")).FirstOrDefaultAsync();

            Assert.NotSame(compiledNoTracking1, compiledNoTracking2);

            var chainedNoTracking = await session.ExecuteQuery(new PersonByNameNoIndexOptimizationsQuery("Bill")).AsNoTracking().FirstOrDefaultAsync();
            var tracked1 = await session.ExecuteQuery(new PersonByNameNoIndexOptimizationsQuery("Bill")).FirstOrDefaultAsync();
            var tracked2 = await session.ExecuteQuery(new PersonByNameNoIndexOptimizationsQuery("Bill")).FirstOrDefaultAsync();

            Assert.NotSame(chainedNoTracking, tracked1);
            Assert.Same(tracked1, tracked2);
        }

        [Fact]
        public async Task AsNoTrackingShouldAutoFlushPendingChanges()
        {
            await using var session = _store.CreateSession();

            await session.SaveAsync(new Person { Firstname = "Bill" });

            var person = Assert.Single(await session.Query<Person>().AsNoTracking().ListAsync());

            Assert.Equal("Bill", person.Firstname);
        }

        [Fact]
        public async Task AsNoTrackingShouldKeepNoTrackingSessionUntracked()
        {
            await SavePersonsAsync("Bill");

            await using var session = _store.CreateSession(withTracking: false);

            var first = await session.Query<Person>().AsNoTracking().FirstOrDefaultAsync();
            var second = await session.Query<Person>().FirstOrDefaultAsync();

            Assert.NotSame(first, second);
            Assert.True(session.Import(first));
        }

        [Fact]
        public async Task SkipDeduplicationShouldUseADeferredJoin()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            var persons = await session.Query<Person, PersonByName>().OrderBy(x => x.SomeName).SkipDeduplication().Take(1).ListAsync();

            Assert.Equal("Bill", Assert.Single(persons).Firstname);
            AssertNotGrouped(logger, deferred: true);
        }

        [Fact]
        public async Task SkipDeduplicationShouldNotGroupAFilterKeepingOneRecordOfAMultipleRecordsIndex()
        {
            _store.RegisterIndexes<MultipleRecordsPersonAgeIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            var persons = await session.Query<Person, PersonByAge>(x => x.Age == 0).OrderBy(x => x.Name).SkipDeduplication().Skip(1).Take(1).ListAsync();

            Assert.Equal("Steve", Assert.Single(persons).Firstname);
            AssertNotGrouped(logger, deferred: true);
        }

        [Fact]
        public async Task SkipDeduplicationShouldNotUseADeferredJoinWithoutAnOrder()
        {
            _store.RegisterIndexes<SingleRecordPersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            var persons = await session.Query<Person, PersonByName>().SkipDeduplication().ListAsync();

            Assert.Equal(2, persons.Count());
            AssertNotGrouped(logger, deferred: false);
        }

        [Fact]
        public async Task SkipDeduplicationShouldCountWithoutDistinct()
        {
            _store.RegisterIndexes<MultipleRecordsPersonAgeIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            // Each person has two records, only one of them having an Age of 0.
            Assert.Equal(2, await session.Query<Person, PersonByAge>(x => x.Age == 0).SkipDeduplication().CountAsync());

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(*)", count);
            Assert.DoesNotContain("distinct", count, StringComparison.OrdinalIgnoreCase);
            Assert.True(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task SkipDeduplicationShouldCountFromIndexTablesWithoutDistinct()
        {
            _store.RegisterIndexes<ExclusivePersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            Assert.Equal(2, await session.Query<Person, PersonByName>().SkipDeduplication().CountAsync());

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(*)", count);
            Assert.False(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task SkipDeduplicationShouldCountWithoutDistinctWithNoIndexOptimizations()
        {
            _store.RegisterIndexes<SingleRecordExclusivePersonIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            Assert.Equal(2, await session.Query<Person>().With<PersonByName>().NoIndexOptimizations().SkipDeduplication().CountAsync());

            var count = Assert.Single(GetCountQueries(logger));

            Assert.Contains("count(*)", count);
            Assert.True(ReferencesDocumentTable(count), count);
        }

        [Fact]
        public async Task SkipDeduplicationShouldCountCompiledQueriesWithoutDistinct()
        {
            _store.RegisterIndexes<MultipleRecordsPersonAgeIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

            // The second execution uses the cached state of the compiled query.
            Assert.Equal(2, await session.ExecuteQuery(new PersonByAgeSkipDeduplicationQuery(0)).CountAsync());
            Assert.Equal(2, await session.ExecuteQuery(new PersonByAgeSkipDeduplicationQuery(1)).CountAsync());

            var counts = GetCountQueries(logger);

            Assert.Equal(2, counts.Length);
            Assert.All(counts, count => Assert.Contains("count(*)", count));
        }

        [Fact]
        public async Task NoDuplicatesShouldStillSkipDeduplication()
        {
            _store.RegisterIndexes<MultipleRecordsPersonAgeIndexProvider>();

            await SavePersonsAsync("Bill", "Steve");

            var logger = new FakeLogger<CoreTests>();
            _store.Configuration.Logger = logger;

            await using var session = _store.CreateSession();

#pragma warning disable CS0618 // Type or member is obsolete
            var persons = await session.Query<Person, PersonByAge>(x => x.Age == 0).OrderBy(x => x.Name).NoDuplicates().ListAsync();
            Assert.Equal(new[] { "Bill", "Steve" }, persons.Select(x => x.Firstname));
            AssertNotGrouped(logger, deferred: true);

            logger.Collector.Clear();
            Assert.Equal(2, await session.Query<Person, PersonByAge>(x => x.Age == 0).NoDuplicates().CountAsync());
#pragma warning restore CS0618 // Type or member is obsolete

            Assert.Contains("count(*)", Assert.Single(GetCountQueries(logger)));
        }

        [Fact]
        public async Task ShouldThrowWhenASingleRecordIndexMapsSeveralRecords()
        {
            _store.RegisterIndexes<SingleRecordInvalidEmailIndexProvider>();

            await using var session = _store.CreateSession();

            await session.SaveAsync(new Email { Date = new DateTime(2018, 06, 11), Attachments = new List<Attachment> { new Attachment("A1") } });

            await session.SaveChangesAsync();

            await session.SaveAsync(new Email { Date = new DateTime(2018, 06, 11), Attachments = new List<Attachment> { new Attachment("A1"), new Attachment("A2") } });

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveChangesAsync());

            Assert.Contains(nameof(EmailByAttachment), exception.Message);

            await session.CancelAsync();
        }

        private async Task SavePersonsAsync(params string[] names)
        {
            await using var session = _store.CreateSession();

            foreach (var name in names)
            {
                await session.SaveAsync(new Person { Firstname = name });
            }

            await session.SaveChangesAsync();
        }

        private static void AssertNotGrouped(FakeLogger<CoreTests> logger, bool deferred)
        {
            var log = logger.LatestRecord.Message;

            Assert.DoesNotContain("GROUP BY", log);
            Assert.DoesNotContain("MAX(", log);

            if (deferred)
            {
                Assert.Contains("IndexQuery", log);
            }
            else
            {
                Assert.DoesNotContain("IndexQuery", log);
            }
        }

        private static string[] GetCountQueries(FakeLogger<CoreTests> logger)
        {
            return logger.Collector.GetSnapshot()
                .Select(record => record.Message)
                .Where(message => message.Contains("count(", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        private bool ReferencesDocumentTable(string sql, string collection = "")
        {
            var documentTable = _store.Configuration.TablePrefix + _store.Configuration.TableNameConvention.GetDocumentTable(collection);

            return Regex.IsMatch(sql, $@"(?<!\w){Regex.Escape(documentTable)}(?!\w)", RegexOptions.IgnoreCase);
        }

        [Fact]
        public async Task ShouldCountSingleDocument()
        {
            _store.RegisterIndexes<EmailByAttachmentProvider>();

            await using (var session = _store.CreateSession())
            {
                var email = new Email()
                {
                    Date = DateTime.Now,
                    Attachments = new List<Attachment>()
                    {
                        new Attachment("resume.doc"),
                        new Attachment("letter.doc"),
                        new Attachment("photo.jpg")
                    }
                };

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // Get all emails that have '.doc' attachments
                var count = await session.Query<Email, EmailByAttachment>().Where(e => e.AttachmentName.EndsWith(".doc")).CountAsync();

                Assert.Equal(1, count);
            }
        }

        [Fact]
        public virtual async Task ShouldRenameColumn()
        {
            var table = "Table1";
            var prefixedTable = TablePrefix + table;
            var column1 = "Column1";
            var column2 = "Column2";
            var value = "Value";

            await using var connection = _store.Configuration.ConnectionFactory.CreateConnection();
            await connection.OpenAsync();

            try
            {
                await using var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel);

                var builder = new SchemaBuilder(_store.Configuration, transaction);

                await builder.DropTableAsync(table);

                await transaction.CommitAsync();
            }
            catch
            {
                // Do nothing if the table can't be dropped
            }

            await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(_store.Configuration, transaction);

                await builder.CreateTableAsync(table, column => column
                    .Column<string>(column1)
                );

                var sqlInsert = string.Format("INSERT INTO {0} ({1}) VALUES({2})",
                    _store.Configuration.SqlDialect.QuoteForTableName(prefixedTable, _store.Configuration.Schema),
                    _store.Configuration.SqlDialect.QuoteForColumnName(column1),
                    _store.Configuration.SqlDialect.GetSqlValue(value)
                    );

                await connection.ExecuteAsync(sqlInsert, transaction: transaction);

                await transaction.CommitAsync();
            }

            await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
            {
                var sqlSelect = string.Format("SELECT {0} FROM {1}",
                    _store.Configuration.SqlDialect.QuoteForColumnName(column1),
                    _store.Configuration.SqlDialect.QuoteForTableName(prefixedTable, _store.Configuration.Schema)
                    );

                var result = (await connection.QueryAsync(sqlSelect, transaction: transaction)).FirstOrDefault();

                Assert.Equal(value, result.Column1);

                await transaction.CommitAsync();
            }

            await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
            {
                var builder = new SchemaBuilder(_store.Configuration, transaction);

                await builder.AlterTableAsync(table, column => column
                        .RenameColumn(column1, column2)
                    );

                await transaction.CommitAsync();
            }

            await using (var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel))
            {
                var sqlSelect = string.Format("SELECT {0} FROM {1}",
                    _store.Configuration.SqlDialect.QuoteForColumnName(column2),
                    _store.Configuration.SqlDialect.QuoteForTableName(prefixedTable, _store.Configuration.Schema)
                    );

                var result = (await connection.QueryAsync(sqlSelect, transaction: transaction)).FirstOrDefault();

                Assert.Equal(value, result.Column2);

                await transaction.CommitAsync();
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public virtual async Task ShouldHandleConcurrency(bool checkThreadSafety)
        {

            _store.Configuration.EnableThreadSafetyChecks = checkThreadSafety;

            try
            {
                await using (var session = _store.CreateSession())
                {
                    var email = new Person { Firstname = "Bill" };

                    await session.SaveAsync(email);

                    await session.SaveChangesAsync();
                }

                var task1Saved = new ManualResetEvent(false);
                var task2Loaded = new ManualResetEvent(false);
                var task1Loaded = new ManualResetEvent(false);

                var task1 = Task.Run(async () =>
                {
                    await using (var session = _store.CreateSession())
                    {
                        var person = await session.Query<Person>().FirstOrDefaultAsync();
                        Assert.NotNull(person);

                        task1Loaded.Set();

                        // Wait for the other thread to load the person before updating it
                        if (!task2Loaded.WaitOne(5000))
                        {
                            Assert.Fail("task2Loaded timeout");
                            await session.CancelAsync();
                        }

                        person.Lastname = "Gates";

                        await session.SaveAsync(person, true);
                        Assert.NotNull(person);

                        await session.SaveChangesAsync();
                    }

                    // Notify the other thread to save
                    task1Saved.Set();
                });

                var task2 = Task.Run(async () =>
                {
                    task1Loaded.WaitOne(5000);

                    await Assert.ThrowsAsync<ConcurrencyException>(async () =>
                    {
                        await using var session = _store.CreateSession();
                        var person = await session.Query<Person>().FirstOrDefaultAsync();
                        Assert.NotNull(person);

                        task2Loaded.Set();

                        // Wait for the other thread to save the person before updating it
                        if (!task1Saved.WaitOne(5000))
                        {
                            Assert.Fail("task1Saved timeout");
                            await session.CancelAsync();
                        }

                        person.Lastname = "Doors";
                        await session.SaveAsync(person, true);
                        Assert.NotNull(person);

                        await session.SaveChangesAsync();
                    });
                });

                await Task.WhenAll(task1, task2);
            }
            finally
            {
                _store.Configuration.EnableThreadSafetyChecks = false;
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);
                Assert.Equal("Gates", person.Lastname);
            }
        }

        [Fact]
        public virtual async Task ShouldNotThrowConcurrencyException()
        {
            _store.Configuration.CheckConcurrentUpdates<Person>();

            await using (var session = _store.CreateSession())
            {
                var email = new Person { Firstname = "Bill" };

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                person.Lastname = "Gates";

                await session.SaveAsync(person);
                Assert.NotNull(person);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                person.Lastname = "Doors";
                await session.SaveAsync(person);
                Assert.NotNull(person);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);
                Assert.Equal("Doors", person.Lastname);
            }
        }

        [Fact]
        public async Task ShouldReloadDetachedObject()
        {
            var bill = new Person
            {
                Firstname = "Bill",
            };

            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(bill);

                Assert.Single(await session.Query<Person>().ListAsync());
                Assert.True(bill.Id > 0);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                bill = new Person
                {
                    Id = bill.Id,
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var all = await session.Query<Person>().ListAsync();
                Assert.Single(all);
                Assert.Equal("Gates", all.First().Lastname);
            }
        }

        [Fact]
        public async Task ShouldDetachEntity()
        {
            await using var session = _store.CreateSession();
            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            await session.SaveAsync(bill);

            var newBill = await session.GetAsync<Person>(bill.Id);

            Assert.Equal(bill, newBill);

            session.Detach(bill);

            newBill = await session.GetAsync<Person>(bill.Id);

            Assert.NotEqual(bill, newBill);

            await session.SaveChangesAsync();
        }

        [Fact]
        public async Task ShouldMultipleDetachEntity()
        {
            await using var session = _store.CreateSession();
            var bill = new Person
            {
                Firstname = "Bill",
                Lastname = "Gates"
            };

            var john = new Person
            {
                Firstname = "John",
                Lastname = "Smith"
            };

            await session.SaveAsync(bill);
            await session.SaveAsync(john);

            var newBill = await session.GetAsync<Person>(bill.Id);

            Assert.Equal(bill, newBill);

            var newJohn = await session.GetAsync<Person>(john.Id);

            Assert.Equal(john, newJohn);

            session.Detach([bill, john]);

            newBill = await session.GetAsync<Person>(bill.Id);

            Assert.NotEqual(bill, newBill);

            newJohn = await session.GetAsync<Person>(john.Id);

            Assert.NotEqual(john, newJohn);

            await session.SaveChangesAsync();
        }

        [Fact]
        public async Task ShouldStoreBinaryInIndex()
        {
            _store.RegisterIndexes<BinaryIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person { Firstname = "Bill" };
                await session.SaveAsync(bill);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var binary = await session.QueryIndex<Binary>().FirstOrDefaultAsync();

                Assert.NotNull(binary);
                Assert.Equal(255, binary.Content1.Length);
                Assert.Equal(8000, binary.Content2.Length);
                Assert.Equal(65535, binary.Content3.Length);
                Assert.Null(binary.Content4);
            }
        }

        [Fact]
        public async Task ShouldCreateAndIndexPropertyWithMaximumKeyLengths()
        {
            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                await using var transaction = await connection.BeginTransactionAsync(_store.Configuration.IsolationLevel);
                var builder = new SchemaBuilder(_store.Configuration, transaction);

                await builder.DropMapIndexTableAsync<PropertyIndex>();

                await builder.CreateMapIndexTableAsync<PropertyIndex>(column => column
                    .Column<string>(nameof(PropertyIndex.Name), col => col.WithLength(767))
                    .Column<bool>(nameof(PropertyIndex.ForRent))
                    .Column<bool>(nameof(PropertyIndex.IsOccupied))
                    .Column<string>(nameof(PropertyIndex.Location))
                );

                await builder.AlterTableAsync(nameof(PropertyIndex), table => table
                    .CreateIndex("IDX_Property", "Name", "ForRent", "IsOccupied")
                );

                await transaction.CommitAsync();
            }

            _store.RegisterIndexes<PropertyIndexProvider>();

            await using var session = _store.CreateSession();
            var property = new Property
            {
                Name = new string('*', 767),
                IsOccupied = true,
                ForRent = true
            };

            await session.SaveAsync(property);
        }

        [Fact]
        public async Task ShouldCommitInMultipleCollections()
        {
            await using (var session = _store.CreateSession())
            {
                var steve = new
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(steve);

                var bill = new
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };


                await session.SaveAsync(bill, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var count = await session.Query("Col1").Any().CountAsync();
                Assert.Equal(1, count);

                count = await session.Query().Any().CountAsync();
                Assert.Equal(1, count);
            }
        }

        [Fact]
        public async Task ShouldStoreCollectionIndexesInDistinctTables()
        {
            _store.RegisterIndexes<PersonIndexProvider>("Col1");

            await using (var session = _store.CreateSession())
            {
                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(steve);

                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill, collection: "Col1");

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                Assert.Equal(0, await session.QueryIndex<PersonByName>().CountAsync());
                Assert.Equal(1, await session.QueryIndex<PersonByName>("Col1").CountAsync());
            }
        }

        [Fact]
        public virtual async Task ShouldSetVersionProperty()
        {
            _store.Configuration.CheckConcurrentUpdates<Person>();

            await using (var session = _store.CreateSession())
            {
                var doc1 = new Person { Firstname = "Bill", Version = 11 };

                await session.SaveAsync(doc1);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var doc1 = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(doc1);

                Assert.Equal(11, doc1.Version);
            }
        }

        [Fact]
        public virtual async Task ShouldIncrementVersionProperty()
        {
            _store.Configuration.CheckConcurrentUpdates<Person>();

            await using (var session = _store.CreateSession())
            {
                var doc1 = new Person { Firstname = "Bill" };

                await session.SaveAsync(doc1);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var doc1 = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(doc1);

                Assert.Equal(1, doc1.Version);
            }
        }

        [Fact]
        public virtual async Task ShouldCheckVersionHasChanged()
        {
            // Simulates a long running workflow where a web page
            // wants to update a document, and check that the state it
            // stored was not updated in the meantime.
            // The difference with other concurrency checks is that 
            // the Controller would reload a Document and apply changes,
            // but the Version would not detect the concurrent conflict
            // as the controller has reloaded the document with the new version.

            // In this test the version is checked against the view model 
            // to ensure we are modifying the correct version

            _store.Configuration.CheckConcurrentUpdates<Person>();

            // Create initial document
            await using (var session = _store.CreateSession())
            {
                var email = new Person { Firstname = "Bill" };

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            var viewModel = new Person
            {
                Firstname = "",
                Version = 0
            };

            // User A loads the document, stores in a view model
            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                // The object is new, its version should be 1
                Assert.Equal(1, person.Version);

                viewModel.Firstname = person.Firstname;
                viewModel.Version = person.Version;

                await session.SaveChangesAsync();
            }

            // User B loads the document, updates it
            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                person.Firstname = "William";

                await session.SaveAsync(person);

                // The object is new, its version should be 1
                Assert.Equal(1, person.Version);

                await session.SaveChangesAsync();
            }

            // User A submits the changes, and should detect the version has changed
            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                Assert.NotEqual(person.Version, viewModel.Version);
            }
        }

        [Fact]
        public virtual async Task ShouldDetectVersionHasChanged()
        {
            // Simulates a long running workflow where a web page
            // wants to update a document, and check that the state it
            // stored was not updated in the meantime.
            // The difference with other concurrency checks is that 
            // the Controller would reload a Document and apply changes,
            // but the Version would not detect the concurrent conflict
            // as the controller has reloaded the document with the new version.

            // In this test the stored version is assigned to the loaded object
            // and a ConcurrencyException is thrown

            _store.Configuration.CheckConcurrentUpdates<Person>();

            // Create initial document
            await using (var session = _store.CreateSession())
            {
                var email = new Person { Firstname = "Bill" };

                await session.SaveAsync(email);

                await session.SaveChangesAsync();
            }

            var viewModel = new Person
            {
                Firstname = "",
                Version = 0
            };

            // User A loads the document, stores in a view model
            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                // The object is new, its version should be 1
                Assert.Equal(1, person.Version);

                viewModel.Firstname = person.Firstname;
                viewModel.Version = person.Version;

                await session.SaveChangesAsync();
            }

            // User B loads the document, updates it
            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                person.Firstname = "William";

                await session.SaveAsync(person);

                // The object is new, its version should be 1
                Assert.Equal(1, person.Version);

                await session.SaveChangesAsync();
            }

            // User A submits the changes
            await Assert.ThrowsAsync<ConcurrencyException>(async () =>
            {
                await using var session = _store.CreateSession();
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                person.Version = viewModel.Version;
                person.Firstname = viewModel.Firstname;

                await session.SaveAsync(person);

                await session.SaveChangesAsync();
            });

            // Changes should not have been persisted
            await using (var session = _store.CreateSession())
            {
                var person = await session.Query<Person>().FirstOrDefaultAsync();
                Assert.NotNull(person);

                Assert.Equal("William", person.Firstname);
            }
        }

        [Theory]
        [ClassData(typeof(DecimalPrecisionAndScaleDataGenerator))]
        public void SqlDecimalPrecisionAndScale(byte? precision, byte? scale)
        {
            var expected = string.Format(DecimalColumnDefinitionFormatString, precision ?? _store.Configuration.SqlDialect.DefaultDecimalPrecision, scale ?? _store.Configuration.SqlDialect.DefaultDecimalScale);

            var result = _store.Configuration.SqlDialect.GetTypeName(DbType.Decimal, null, precision, scale);

            Assert.Equal(expected, result);
        }

        [Fact]
        public async Task ShouldUpdateVersions()
        {
            // c.f. https://github.com/sebastienros/yessql/pull/287

            _store.Configuration.CheckConcurrentUpdates<Car>();

            await using (var session = _store.CreateSession())
            {
                var c = new Car { Name = "Clio" };

                await session.SaveAsync(c);

                await session.SaveChangesAsync();
            }

            // Create initial document
            await using (var session = _store.CreateSession())
            {
                // Load the existing car
                var c = await session.Query<Car>().FirstOrDefaultAsync();

                await session.SaveAsync(c);

                await session.Query<Person>().FirstOrDefaultAsync();

                await session.Query<Person>().FirstOrDefaultAsync();

                c.Name = "Clio 2";
            }
        }

        [Fact]
        public async Task AllDataTypesShouldBeStored()
        {
            var dummy = new Person();

            var valueTimeSpan = new TimeSpan(1, 2, 3, 4, 5);
            var valueDateTime = new DateTime(2021, 1, 20);
            var valueGuid = Guid.Parse("cf0ef7ac-b6fe-4e24-aeda-a2b45bb5654e");
            var valueBool = false;
            var valueDateTimeOffset = new DateTimeOffset(valueDateTime, new TimeSpan(1, 2, 0));

            // Create fake document to associate to index
            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(dummy);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = new TypesIndex
                {
                    ValueDateTime = valueDateTime,
                    ValueGuid = valueGuid,
                    ValueBool = valueBool,
                    ValueDateTimeOffset = valueDateTimeOffset,
                    ValueTimeSpan = valueTimeSpan
                };

                ((IIndex)index).AddDocument(new Document { Id = dummy.Id });

                var connection = await session.CreateConnectionAsync();
                var transaction = await session.BeginTransactionAsync();

                await new CreateIndexCommand(index, new long[] { dummy.Id }, session.Store, "").ExecuteAsync(connection, transaction, session.Store.Configuration.SqlDialect, session.Store.Configuration.Logger);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = await session.QueryIndex<TypesIndex>().FirstOrDefaultAsync();

                Assert.Equal(valueDateTime, index.ValueDateTime);
                Assert.Equal(valueGuid, index.ValueGuid);
                Assert.Equal(valueBool, index.ValueBool);
                Assert.Equal(valueDateTimeOffset, index.ValueDateTimeOffset);
                Assert.Equal(valueTimeSpan, index.ValueTimeSpan);

                Assert.Equal(0, index.ValueDecimal);
                Assert.Equal(0, index.ValueDouble);
                Assert.Equal(0, index.ValueFloat);
                Assert.Equal(0, index.ValueInt);
                Assert.Equal(0, index.ValueLong);
                Assert.Equal(0, index.ValueShort);
            }
        }

        [Fact]
        public async Task AllDataTypesShouldBeQueryableWithProperties()
        {
            var dummy = new Person();

            var valueTimeSpan = new TimeSpan(1, 2, 3, 4, 5);
            var valueDateTime = new DateTime(2021, 1, 20);
            var valueGuid = Guid.Parse("cf0ef7ac-b6fe-4e24-aeda-a2b45bb5654e");
            var valueBool = false;
            var valueDateTimeOffset = new DateTimeOffset(valueDateTime, new TimeSpan(1, 2, 0));

            // Create fake document to associate to index
            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(dummy);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = new TypesIndex
                {
                    ValueDateTime = valueDateTime,
                    ValueGuid = valueGuid,
                    ValueBool = valueBool,
                    ValueDateTimeOffset = valueDateTimeOffset,
                    ValueTimeSpan = valueTimeSpan
                };

                ((IIndex)index).AddDocument(new Document { Id = dummy.Id });

                var connection = await session.CreateConnectionAsync();
                var transaction = await session.BeginTransactionAsync();

                await new CreateIndexCommand(index, new long[] { dummy.Id }, session.Store, "").ExecuteAsync(connection, transaction, session.Store.Configuration.SqlDialect, session.Store.Configuration.Logger);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // Ensure that query building is also converting the values
                var index = await session.QueryIndex<TypesIndex>(x =>
                x.ValueBool == valueBool
                && x.ValueDateTime == valueDateTime
                && x.ValueDateTimeOffset == valueDateTimeOffset
                && x.ValueTimeSpan == valueTimeSpan
                && x.ValueGuid == valueGuid).FirstOrDefaultAsync();

                Assert.Equal(valueDateTime, index.ValueDateTime);
                Assert.Equal(valueGuid, index.ValueGuid);
                Assert.Equal(valueBool, index.ValueBool);
                Assert.Equal(valueDateTimeOffset, index.ValueDateTimeOffset);
                Assert.Equal(valueTimeSpan, index.ValueTimeSpan);

                Assert.Equal(0, index.ValueDecimal);
                Assert.Equal(0, index.ValueDouble);
                Assert.Equal(0, index.ValueFloat);
                Assert.Equal(0, index.ValueInt);
                Assert.Equal(0, index.ValueLong);
                Assert.Equal(0, index.ValueShort);
            }
        }

        [Fact]
        public async Task AllDataTypesShouldBeQueryableWithConstants()
        {
            var dummy = new Person();

            var valueTimeSpan = new TimeSpan(1, 2, 3, 4, 5);
            var valueDateTime = new DateTime(2021, 1, 20);
            var valueGuid = Guid.Parse("cf0ef7ac-b6fe-4e24-aeda-a2b45bb5654e");
            var valueBool = false;
            var valueDateTimeOffset = new DateTimeOffset(valueDateTime, new TimeSpan(1, 2, 0));

            // Create fake document to associate to index
            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(dummy);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = new TypesIndex
                {
                    ValueDateTime = valueDateTime,
                    ValueGuid = valueGuid,
                    ValueBool = valueBool,
                    ValueDateTimeOffset = valueDateTimeOffset,
                    ValueTimeSpan = valueTimeSpan
                };

                ((IIndex)index).AddDocument(new Document { Id = dummy.Id });

                var connection = await session.CreateConnectionAsync();
                var transaction = await session.BeginTransactionAsync();

                await new CreateIndexCommand(index, new long[] { dummy.Id }, session.Store, "").ExecuteAsync(connection, transaction, session.Store.Configuration.SqlDialect, session.Store.Configuration.Logger);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // Ensure that query building is also converting constants
                var index = await session.QueryIndex<TypesIndex>(x =>
                    x.ValueBool == false
                    && x.ValueDateTime == new DateTime(2021, 1, 20)
                    && x.ValueDateTimeOffset == new DateTimeOffset(new DateTime(2021, 1, 20), new TimeSpan(1, 2, 0))
                    && x.ValueTimeSpan == new TimeSpan(1, 2, 3, 4, 5)
                    && x.ValueGuid == Guid.Parse("cf0ef7ac-b6fe-4e24-aeda-a2b45bb5654e")
                ).FirstOrDefaultAsync();

                Assert.Equal(valueDateTime, index.ValueDateTime);
                Assert.Equal(valueGuid, index.ValueGuid);
                Assert.Equal(valueBool, index.ValueBool);
                Assert.Equal(valueDateTimeOffset, index.ValueDateTimeOffset);
                Assert.Equal(valueTimeSpan, index.ValueTimeSpan);

                Assert.Equal(0, index.ValueDecimal);
                Assert.Equal(0, index.ValueDouble);
                Assert.Equal(0, index.ValueFloat);
                Assert.Equal(0, index.ValueInt);
                Assert.Equal(0, index.ValueLong);
                Assert.Equal(0, index.ValueShort);
            }
        }

        [Fact]
        public async Task NullValuesShouldBeStoredInNullableFields()
        {
            var dummy = new Person();

            // Create fake document to associate to index
            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(dummy);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = new TypesIndex
                {
                    ValueTimeSpan = new TimeSpan(1, 2, 3, 4, 5),
                    ValueDateTime = new DateTime(2021, 1, 20),
                    ValueGuid = Guid.Parse("cf0ef7ac-b6fe-4e24-aeda-a2b45bb5654e"),
                    ValueDateTimeOffset = new DateTimeOffset(new DateTime(2021, 1, 20), new TimeSpan(1, 2, 0))
                };

                ((IIndex)index).AddDocument(new Document { Id = dummy.Id });

                var connection = await session.CreateConnectionAsync();
                var transaction = await session.BeginTransactionAsync();

                await new CreateIndexCommand(index, new long[] { dummy.Id }, session.Store, "").ExecuteAsync(connection, transaction, session.Store.Configuration.SqlDialect, session.Store.Configuration.Logger);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = await session.QueryIndex<TypesIndex>().FirstOrDefaultAsync();

                Assert.Null(index.NullableBool);
                Assert.Null(index.NullableDateTime);
                Assert.Null(index.NullableDecimal);
                Assert.Null(index.NullableDouble);
                Assert.Null(index.NullableFloat);
                Assert.Null(index.NullableGuid);
                Assert.Null(index.NullableInt);
                Assert.Null(index.NullableLong);
                Assert.Null(index.NullableShort);
                Assert.Null(index.NullableDateTimeOffset);
                Assert.Null(index.NullableTimeSpan);
            }
        }

        [Fact]
        public async Task ShouldSplitBatchCommandsByMaxParameters()
        {
            _store.RegisterIndexes<PersonAgeIndexProvider>();
            _store.Configuration.CommandsPageSize = int.MaxValue;

            await using (var session = _store.CreateSession())
            {
                // This will produce 2000 queries (1 doc + 1 index) and 8000 parameters (4/doc and 4/index)
                for (var i = 0; i < 1000; i++)
                {
                    await session.SaveAsync(new Person { Age = i, Firstname = i.ToString(), Lastname = i.ToString() });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var persons = (await session.Query<Person>().ListAsync());
                Assert.Equal(1000, persons.Count());
                // This will produce a query that batches at 2099 parameters which will fail.
                // When reduced to a maximum to 2098, i.e. stopping the batch before 2099, it will pass.
                foreach (var person in persons)
                {
                    await session.SaveAsync(person);
                }
            }
        }

        [Fact]
        public async Task SameQueryShouldBeReusable()
        {
            // ListAsync() and FirstDefaultAsync() can be called after CountAsync()
            // ListAsync() and FirstDefaultAsync() can't be called one after the other

            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates",
                };

                var steve = new Person
                {
                    Firstname = "Steve",
                    Lastname = "Balmer"
                };

                await session.SaveAsync(bill);
                await session.SaveAsync(steve);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var queryIndex = session.QueryIndex<PersonByName>(x => x.SomeName == "Bill");

                Assert.Equal(1, await queryIndex.CountAsync());
                Assert.Single(await queryIndex.ListAsync());

                Assert.Equal(1, await queryIndex.CountAsync());
                Assert.NotNull(await queryIndex.FirstOrDefaultAsync());
            }
        }

        [Fact]
        public async Task CanRunLeftJoin()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            var now = DateTime.UtcNow;

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 10; i++)
                {
                    await session.SaveAsync(new Article
                    {
                        PublishedUtc = now.AddDays(i)
                    });
                }

                await session.SaveChangesAsync();
            }

            int result;

            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                var dialect = _store.Configuration.SqlDialect;

                var sqlBuilder = new SqlBuilder(TablePrefix, dialect);
                var documentTable = _store.Configuration.TableNameConvention.GetDocumentTable("");

                sqlBuilder.AddSelector("count(1)");
                sqlBuilder.Table(documentTable, "d", _store.Configuration.Schema);
                sqlBuilder.LeftJoin(nameof(ArticleByPublishedDate), "a", "DocumentId", documentTable, "Id", _store.Configuration.Schema, "a", "d");

                var query = sqlBuilder.ToSqlString();

                result = await connection.QueryFirstOrDefaultAsync<int>(query);
            }

            Assert.Equal(10, result);
        }

        [Fact]
        public async Task CanRunRightJoin()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            var now = DateTime.UtcNow;

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 10; i++)
                {
                    await session.SaveAsync(new Article
                    {
                        PublishedUtc = now.AddDays(i)
                    });
                }

                await session.SaveChangesAsync();
            }

            int result;

            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                var dialect = _store.Configuration.SqlDialect;

                var sqlBuilder = new SqlBuilder(TablePrefix, dialect);
                var documentTable = _store.Configuration.TableNameConvention.GetDocumentTable("");
                sqlBuilder.AddSelector("count(1)");
                sqlBuilder.Table(documentTable, "d", _store.Configuration.Schema);
                sqlBuilder.RightJoin(nameof(ArticleByPublishedDate), "a", "DocumentId", documentTable, "Id", _store.Configuration.Schema, "a", "d");

                var query = sqlBuilder.ToSqlString();

                result = await connection.QueryFirstOrDefaultAsync<int>(query);
            }

            Assert.Equal(10, result);
        }


        [Fact]
        public async Task CanRunInnerJoin()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            var now = DateTime.UtcNow;

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 10; i++)
                {
                    await session.SaveAsync(new Article
                    {
                        PublishedUtc = now.AddDays(i)
                    });
                }

                await session.SaveChangesAsync();
            }

            int result;

            await using (var connection = _store.Configuration.ConnectionFactory.CreateConnection())
            {
                await connection.OpenAsync();

                var dialect = _store.Configuration.SqlDialect;

                var sqlBuilder = new SqlBuilder(TablePrefix, dialect);
                var documentTable = _store.Configuration.TableNameConvention.GetDocumentTable("");

                sqlBuilder.AddSelector("count(1)");
                sqlBuilder.Table(documentTable, "d", _store.Configuration.Schema);
                sqlBuilder.InnerJoin(nameof(ArticleByPublishedDate), "a", "DocumentId", documentTable, "Id", _store.Configuration.Schema, "a", "d");

                var query = sqlBuilder.ToSqlString();

                result = await connection.QueryFirstOrDefaultAsync<int>(query);
            }

            Assert.Equal(10, result);
        }

        #region FilterTests

        [Fact]
        public async Task ShouldParseNamedTermQuery()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "post by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var filter = "title:steve";

                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .OneCondition((val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)))
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                // Normal YesSql query
                Assert.Equal("post by steve about cats", (await session.Query().For<Article>().With<ArticleByPublishedDate>(x => x.Title.Contains("steve")).FirstOrDefaultAsync()).Title);
                Assert.Equal(1, await session.Query().For<Article>().With<ArticleByPublishedDate>(x => x.Title.Contains("steve")).CountAsync());

                // Parsed query
                Assert.Equal("post by steve about cats", (await filterQuery.FirstOrDefaultAsync()).Title);
                Assert.Equal(1, await filterQuery.CountAsync());
            }
        }

        [Theory]
        [InlineData("steve")]
        [InlineData("title:steve")]
        public async Task ShouldParseDefaultTermQuery(string search)
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "post by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithDefaultTerm("title", b => b
                        .OneCondition((val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val))))
                    .Build();

                var parsed = parser.Parse(search);

                await parsed.ExecuteAsync(filterQuery);

                var assert1 = (await session.Query().For<Article>().With<ArticleByPublishedDate>(x => x.Title.Contains("steve")).FirstOrDefaultAsync()).Title;
                var assert2 = await session.Query().For<Article>().With<ArticleByPublishedDate>(x => x.Title.Contains("steve")).CountAsync();

                // Normal YesSql query
                Assert.Equal("post by steve about cats", assert1);
                Assert.Equal(1, assert2);

                var assert3 = (await filterQuery.FirstOrDefaultAsync()).Title;
                var assert4 = await filterQuery.CountAsync();

                // Parsed query
                Assert.Equal("post by steve about cats", assert3);
                Assert.Equal(1, assert4);
            }
        }

        [Fact]
        public async Task ShouldParseOrQuery()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "post by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // boolean OR "title:(bill OR post)"
                var filter = "title:bill post";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .ManyCondition(
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)),
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains(val)))
                        )
                    )
                    .Build();

                var parsed = parser.Parse(filter);
                await parsed.ExecuteAsync(filterQuery);

                var yesqlQuery = session.Query().For<Article>()
                    .Any(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("bill")),
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("post"))
                    );

                // Normal YesSql query
                Assert.Equal(2, await yesqlQuery.CountAsync());

                // Parsed query
                Assert.Equal(2, await filterQuery.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldParseAndQuery()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "post by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // boolean AND "title:(bill AND rabbits)"
                var filter = "title:bill AND rabbits";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .ManyCondition(
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)),
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains(val)))
                        )
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                var yesSqlQuery = session.Query().For<Article>()
                    .All(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("bill")),
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("rabbits"))
                    );

                // Normal YesSql query
                Assert.Equal(1, await yesSqlQuery.CountAsync());

                // Parsed query
                Assert.Equal(1, await filterQuery.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldParseTwoNamedTermQuerys()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "article by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var filter = "title:article title:article";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .OneCondition((val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)))
                        .AllowMultiple()
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                var yesSqlQuery = session.Query().For<Article>()
                    .All(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("article"))
                    )
                    .All(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("article"))
                    );

                // Normal YesSql query
                Assert.Equal(2, await yesSqlQuery.CountAsync());

                // Parsed query
                Assert.Equal(2, await filterQuery.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldParseComplexQuery()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var beachLizardsArticle = new Article
                {
                    Title = "On the beach in the sand we found lizards",
                    PublishedUtc = DateTime.UtcNow
                };

                var mountainArticle = new Article
                {
                    Title = "On the mountain it snowed at the lake",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(beachLizardsArticle);
                await session.SaveAsync(mountainArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var filter = "title:(beach AND sand) OR (mountain AND lake)";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .ManyCondition(
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)),
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains(val)))
                        )
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                var yesSqlQuery = session.Query().For<Article>()
                    .Any(
                        x => x.All(
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("beach")),
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("sand"))
                        ),
                        x => x.All(
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("mountain")),
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("lake"))
                        )
                    );

                // Normal YesSql query
                Assert.Equal(2, await yesSqlQuery.CountAsync());

                // Parsed query
                Assert.Equal(2, await filterQuery.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldParseNotComplexQuery()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var beachLizardsArticle = new Article
                {
                    Title = "On the beach in the sand we found lizards",
                    PublishedUtc = DateTime.UtcNow
                };

                var sandcastlesArticle = new Article
                {
                    Title = "On the beach in the sand we built sandcastles",
                    PublishedUtc = DateTime.UtcNow
                };

                var mountainArticle = new Article
                {
                    Title = "On the mountain it snowed at the lake",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(beachLizardsArticle);
                await session.SaveAsync(sandcastlesArticle);
                await session.SaveAsync(mountainArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // boolean : ((beach AND sand) OR (mountain AND lake)) NOT lizards 
                var filter = "title:((beach AND sand) OR (mountain AND lake)) NOT lizards";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .ManyCondition(
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)),
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains(val)))
                        )
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                var yesSqlQuery = session.Query().For<Article>()
                    .Any(
                        x => x.All(
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("beach")),
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("sand"))
                        ),
                        x => x.All(
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("mountain")),
                            x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("lake"))
                        )
                    )
                    .All(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains("lizards")))
                    );

                // Normal YesSql query
                Assert.Equal(2, await yesSqlQuery.CountAsync());

                // Parsed query
                Assert.Equal(2, await filterQuery.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldParseNotBooleanQuery()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "Article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "Post by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                var paulsArticle = new Article
                {
                    Title = "Blog by paul about chickens",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);
                await session.SaveAsync(paulsArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var filter = "title:NOT steve";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .ManyCondition(
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)),
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains(val)))
                        )
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                var yesSqlQuery = session.Query().For<Article>()
                    .All(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains("steve")))
                    )
                    ;

                // Normal YesSql query
                Assert.Equal(2, await yesSqlQuery.CountAsync());

                // Parsed query
                Assert.Equal(2, await filterQuery.CountAsync());
            }
        }

        [Fact]
        public async Task ShouldParseNotQueryWithOrder()
        {
            _store.RegisterIndexes<ArticleBydPublishedDateProvider>();

            await using (var session = _store.CreateSession())
            {
                var billsArticle = new Article
                {
                    Title = "Article by bill about rabbits",
                    PublishedUtc = DateTime.UtcNow
                };

                var stevesArticle = new Article
                {
                    Title = "Post by steve about cats",
                    PublishedUtc = DateTime.UtcNow
                };

                var paulsArticle = new Article
                {
                    Title = "Blog by paul about chickens",
                    PublishedUtc = DateTime.UtcNow
                };

                await session.SaveAsync(billsArticle);
                await session.SaveAsync(stevesArticle);
                await session.SaveAsync(paulsArticle);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var filter = "title:about NOT steve";
                var filterQuery = session.Query<Article>();

                var parser = new QueryEngineBuilder<Article>()
                    .WithNamedTerm("title", b => b
                        .ManyCondition(
                            (val, query) => query.With<ArticleByPublishedDate>(x => x.Title.Contains(val)),
                            (val, query) => query
                                .With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains(val)))
                                .OrderByDescending(x => x.Title)
                        )
                    )
                    .Build();

                var parsed = parser.Parse(filter);

                await parsed.ExecuteAsync(filterQuery);

                // Order queries can be placed anywhere inside the boolean and they still get processed fine.  
                var yesSqlQuery = session.Query().For<Article>()
                    .All(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.IsNotIn<ArticleByPublishedDate>(s => s.Title, w => w.Title.Contains("steve"))).OrderByDescending(x => x.Title)
                    )
                    .Any(
                        x => x.With<ArticleByPublishedDate>(x => x.Title.Contains("about"))
                    )
                    ;

                // Normal YesSql query
                Assert.Equal(2, await yesSqlQuery.CountAsync());
                Assert.Equal("Blog by paul about chickens", (await yesSqlQuery.FirstOrDefaultAsync()).Title);

                // Parsed query
                Assert.Equal(2, await filterQuery.CountAsync());
                Assert.Equal("Blog by paul about chickens", (await filterQuery.FirstOrDefaultAsync()).Title);
            }
        }
        #endregion

        [Fact]
        public virtual async Task ShouldNotTriggerThreadSafetyOnCancel()
        {
            // https://github.com/sebastienros/yessql/issues/618

            await using (var session = _store.CreateSession())
            {
                var index = new PropertyIndex { Name = "Home" };

                await session.SaveAsync(index);

                await Assert.ThrowsAsync<ArgumentException>(async () =>
                {
                    // Try saving an index directly to force an exception which should trigger cancel.
                    await session.FlushAsync();
                });
            }
        }

        [Fact]
        public async Task ShouldThrowWhenCanceledOnSaveChangesAsync()
        {
            var cancellationTokenSource = new CancellationTokenSource();
            var cancellationToken = cancellationTokenSource.Token;
            cancellationTokenSource.Cancel();

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                // Postgres uses OperationCanceled, other providers use TaskCanceled
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await session.SaveChangesAsync(cancellationToken);
                });
            }
        }


        [Fact]
        public async Task ShouldThrowWhenCanceledOnListAsync()
        {

            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();

                var cancellationTokenSource = new CancellationTokenSource();
                var cancellationToken = cancellationTokenSource.Token;
                cancellationTokenSource.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await session.Query<Person>().ListAsync(cancellationToken);
                });
            }
        }

        [Fact]
        public async Task ShouldThrowWhenCancelledOnFirstOrDefaultAsync()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();

                var cancellationTokenSource = new CancellationTokenSource();
                var cancellationToken = cancellationTokenSource.Token;
                cancellationTokenSource.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await session.Query<Person>().FirstOrDefaultAsync(cancellationToken);
                });
            }
        }

        [Fact]
        public async Task ShouldThrowWhenCanceledOnCountAsync()
        {
            await using (var session = _store.CreateSession())
            {
                var bill = new Person
                {
                    Firstname = "Bill",
                    Lastname = "Gates"
                };

                await session.SaveAsync(bill);

                await session.SaveChangesAsync();

                var cancellationTokenSource = new CancellationTokenSource();
                var cancellationToken = cancellationTokenSource.Token;
                cancellationTokenSource.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await session.Query<Person>().CountAsync(cancellationToken);
                });
            }
        }

        [Fact]
        public virtual async Task ShouldReleaseTransactionWhenDocumentListQueryFails()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using var session = _store.CreateSession();

            await session.SaveAsync(new Person { Firstname = "Bill", Lastname = "Gates" });

            // Force a transaction to be opened.
            await session.FlushAsync();

            Assert.NotNull(session.CurrentTransaction);

            // Inject invalid SQL so the database rejects the query while it executes.
            await Assert.ThrowsAnyAsync<DbException>(async () =>
            {
                await session.Query<Person>().With<PersonByName>().Where("ThisColumnDoesNotExist = 1").ListAsync();
            });

            // The failing query should have canceled the session and released the transaction.
            Assert.Null(session.CurrentTransaction);
        }

        [Fact]
        public virtual async Task ShouldReleaseTransactionWhenIndexListQueryFails()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using var session = _store.CreateSession();

            await session.SaveAsync(new Person { Firstname = "Bill", Lastname = "Gates" });

            // Force a transaction to be opened.
            await session.FlushAsync();

            Assert.NotNull(session.CurrentTransaction);

            // Inject invalid SQL so the database rejects the query while it executes.
            await Assert.ThrowsAnyAsync<DbException>(async () =>
            {
                await session.QueryIndex<PersonByName>().Where("ThisColumnDoesNotExist = 1").ListAsync();
            });

            // The failing query should have canceled the session and released the transaction.
            Assert.Null(session.CurrentTransaction);
        }

        [Fact]
        public virtual async Task ShouldReleaseTransactionWhenStreamingQueryFails()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using var session = _store.CreateSession();

            await session.SaveAsync(new Person { Firstname = "Bill", Lastname = "Gates" });

            // Force a transaction to be opened.
            await session.FlushAsync();

            Assert.NotNull(session.CurrentTransaction);

            // Inject invalid SQL so the database rejects the query while it is being streamed.
            await Assert.ThrowsAnyAsync<DbException>(async () =>
            {
                await foreach (var _ in session.QueryIndex<PersonByName>().Where("ThisColumnDoesNotExist = 1").ToAsyncEnumerable())
                {
                }
            });

            // The failing query should have canceled the session and released the transaction.
            Assert.Null(session.CurrentTransaction);
        }

        [Fact]
        public async Task ShouldReuseConnectionAfterStoppingStreamedQuery()
        {
            _store.RegisterIndexes<PersonIndexProvider>();

            await using (var session = _store.CreateSession())
            {
                for (var i = 0; i < 20; i++)
                {
                    await session.SaveAsync(new Person { Firstname = "Bill" + i });
                }

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var count = 0;

                // Stop reading before the end of the results.
                await foreach (var _ in session.QueryIndex<PersonByName>().OrderBy(x => x.SomeName).ToAsyncEnumerable())
                {
                    if (++count == 3)
                    {
                        break;
                    }
                }

                Assert.Equal(3, count);

                // The reader is released so the connection can run other queries.
                Assert.Equal(20, (await session.QueryIndex<PersonByName>().ListAsync()).Count());
                Assert.Equal(20, await session.Query<Person, PersonByName>().CountAsync());
            }
        }

        [Fact]
        public async Task ShouldCompareDateTimeOffsetWithDateTime()
        {
            var testDateTime = new DateTime(2021, 6, 15, 14, 30, 0, DateTimeKind.Utc);
            var testDateTimeOffset = new DateTimeOffset(testDateTime, TimeSpan.Zero);
            var dummy = new Person();

            // Create fake document to associate to index
            await using (var session = _store.CreateSession())
            {
                await session.SaveAsync(dummy);
                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                var index = new TypesIndex
                {
                    ValueDateTime = testDateTime,
                    ValueDateTimeOffset = testDateTimeOffset,
                };

                ((IIndex)index).AddDocument(new Document { Id = dummy.Id });

                var connection = await session.CreateConnectionAsync();
                var transaction = await session.BeginTransactionAsync();

                await new CreateIndexCommand(index, new long[] { dummy.Id }, session.Store, "").ExecuteAsync(connection, transaction, session.Store.Configuration.SqlDialect, session.Store.Configuration.Logger);

                await session.SaveChangesAsync();
            }

            await using (var session = _store.CreateSession())
            {
                // First verify same-type comparisons work
                var sameType1 = await session.QueryIndex<TypesIndex>(x => x.ValueDateTimeOffset == testDateTimeOffset).FirstOrDefaultAsync();
                Assert.NotNull(sameType1);

                var sameType2 = await session.QueryIndex<TypesIndex>(x => x.ValueDateTime == testDateTime).FirstOrDefaultAsync();
                Assert.NotNull(sameType2);

                // Test DateTimeOffset field compared with DateTime value
                var index1 = await session.QueryIndex<TypesIndex>(x => x.ValueDateTimeOffset == testDateTime).FirstOrDefaultAsync();
                Assert.NotNull(index1);

                // Test DateTime field compared with DateTimeOffset value  
                var index2 = await session.QueryIndex<TypesIndex>(x => x.ValueDateTime == testDateTimeOffset).FirstOrDefaultAsync();
                Assert.NotNull(index2);

                // Test DateTimeOffset field compared with DateTimeOffset.UtcDateTime 
                var index3 = await session.QueryIndex<TypesIndex>(x => x.ValueDateTimeOffset == testDateTimeOffset.UtcDateTime).FirstOrDefaultAsync();
                Assert.NotNull(index3);

                // Test DateTime field compared with DateTimeOffset.UtcDateTime  
                var index4 = await session.QueryIndex<TypesIndex>(x => x.ValueDateTime == testDateTimeOffset.UtcDateTime).FirstOrDefaultAsync();
                Assert.NotNull(index4);
            }
        }
    }
}
