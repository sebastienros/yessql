using System;

namespace YesSql.Provider
{
    /// <summary>
    /// Implemented by an <see cref="ISqlDialect"/> that can match strings with or without considering their case, whatever
    /// the default of the database is, for the filters with a <see cref="StringComparison"/>.
    /// </summary>
    public interface IStringComparisonDialect
    {
        /// <summary>
        /// Returns the value of the parameter to use as the pattern in <see cref="GetMatchCondition"/>.
        /// </summary>
        /// <param name="text">
        /// The text to find, whose special characters are matched literally, or a pattern using the wildcards of the
        /// <c>LIKE</c> operator of the database for <see cref="StringMatch.Like"/>.
        /// </param>
        /// <param name="match">How the text is matched.</param>
        /// <param name="ignoreCase">Whether the case is ignored.</param>
        string GetMatchPattern(string text, StringMatch match, bool ignoreCase);

        /// <summary>
        /// Returns the SQL condition matching a value with a pattern, e.g. <c>"Name" ilike @p0</c>.
        /// </summary>
        /// <param name="value">The SQL of the value, e.g. a column.</param>
        /// <param name="parameterName">The name of the parameter containing the result of <see cref="GetMatchPattern"/>.</param>
        /// <param name="match">How the text is matched.</param>
        /// <param name="ignoreCase">Whether the case is ignored.</param>
        /// <param name="negate">Whether to return the values that don't match.</param>
        string GetMatchCondition(string value, string parameterName, StringMatch match, bool ignoreCase, bool negate);
    }

    /// <summary>
    /// Defines how a text is matched by an <see cref="IStringComparisonDialect"/>.
    /// </summary>
    public enum StringMatch
    {
        /// <summary>
        /// The value contains the text.
        /// </summary>
        Contains,

        /// <summary>
        /// The value starts with the text.
        /// </summary>
        StartsWith,

        /// <summary>
        /// The value ends with the text.
        /// </summary>
        EndsWith,

        /// <summary>
        /// The value matches a <c>LIKE</c> pattern.
        /// </summary>
        Like,
    }
}
