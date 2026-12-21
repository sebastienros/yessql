using Npgsql;
using System;
using System.Data;

namespace YesSql.Provider.PostgreSql
{
    /// <summary>
    /// Provides extension methods on <see cref="IConfiguration"/> to configure YesSql to use the PostgreSQL provider.
    /// </summary>
    public static class PostgreSqlDbProviderOptionsExtensions
    {
        /// <summary>
        /// Configures YesSql to use the PostgreSQL document database provider.
        /// </summary>
        /// <param name="configuration">The configuration to register the provider on.</param>
        /// <param name="connectionString">The connection string used to connect to the database.</param>
        /// <param name="schema">The optional database schema to use.</param>
        /// <param name="useCaseInsensitiveLike">
        /// Sets the value of <see cref="PostgreSqlDialect.CaseInsensitiveLike"/>. If <see langword="true"/>, then
        /// <c>ILIKE</c> statement is used instead of <c>LIKE</c> to achieve case-insensitive search.
        /// </param>
        /// <returns>The <paramref name="configuration"/> instance to allow chaining.</returns>
        public static IConfiguration UsePostgreSql(
            this IConfiguration configuration,
            string connectionString,
            string schema = null,
            bool useCaseInsensitiveLike = true)
            => UsePostgreSql(configuration, connectionString, IsolationLevel.ReadUncommitted, schema, useCaseInsensitiveLike);

        /// <summary>
        /// Configures YesSql to use the PostgreSQL document database provider.
        /// </summary>
        /// <param name="configuration">The configuration to register the provider on.</param>
        /// <param name="connectionString">The connection string used to connect to the database.</param>
        /// <param name="isolationLevel">The isolation level used for transactions.</param>
        /// <param name="schema">The optional database schema to use.</param>
        /// <param name="useCaseInsensitiveLike">
        /// Sets the value of <see cref="PostgreSqlDialect.CaseInsensitiveLike"/>. If <see langword="true"/>, then
        /// <c>ILIKE</c> statement is used instead of <c>LIKE</c> to achieve case-insensitive search.
        /// </param>
        /// <returns>The <paramref name="configuration"/> instance to allow chaining.</returns>
        public static IConfiguration UsePostgreSql(
            this IConfiguration configuration,
            string connectionString,
            IsolationLevel isolationLevel,
            string schema = null,
            bool useCaseInsensitiveLike = true)
        {
            ArgumentNullException.ThrowIfNull(configuration);

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException(nameof(connectionString));
            }

            configuration.SqlDialect = new PostgreSqlDialect { CaseInsensitiveLike = useCaseInsensitiveLike };
            configuration.Schema = schema;
            configuration.CommandInterpreter = new PostgreSqlCommandInterpreter(configuration);
            configuration.ConnectionFactory = new DbConnectionFactory<NpgsqlConnection>(connectionString);
            configuration.IsolationLevel = isolationLevel;

            return configuration;
        }
    }
}
