using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

internal static class SqlDialectDirectory
{
    internal static IEnumerable<string> FindSqlFiles(string directory, SearchOption option) =>
        Directory.EnumerateFiles(directory, "*", option)
            .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase));

    internal static void EnsureCleanRoot(string root, string driver, string kind)
    {
        if (!Directory.Exists(root))
            return;

        var target = Path.Combine(root, driver);
        var misplaced = FindSqlFiles(root, SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (misplaced.Length > 0)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"{kind} files must not be placed directly in '{root}': {string.Join(", ", misplaced)}. Move them to '{target}'."));
        }

        var wrongCase = Directory.EnumerateDirectories(root)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => !string.Equals(name, driver, StringComparison.Ordinal)
                && string.Equals(name, driver, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (wrongCase.Length > 0)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"{kind} folder '{string.Join(", ", wrongCase)}' differs from active driver '{driver}' only by case. Rename it to '{driver}'."));
        }
    }

    internal static void EnsureNoNestedSql(string driverDir, string kind)
    {
        if (!Directory.Exists(driverDir))
            return;
        var nested = Directory.EnumerateDirectories(driverDir)
            .SelectMany(sub => FindSqlFiles(sub, SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(driverDir, file))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (nested.Length > 0)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"{kind} files must not be placed in nested folders under '{driverDir}': {string.Join(", ", nested)}. Move them directly into '{driverDir}'."));
        }
    }

    internal static void EnsureLowercaseSqlExtensions(string driverDir)
    {
        if (!Directory.Exists(driverDir))
            return;
        var wrongCase = FindSqlFiles(driverDir, SearchOption.TopDirectoryOnly)
            .Where(static path => !path.EndsWith(".sql", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (wrongCase.Length > 0)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"SQL query files in '{driverDir}' must use a lowercase '.sql' extension: {string.Join(", ", wrongCase)}."));
        }
    }

    internal static void EnsureExactQueryFileCase(string driverDir, string expectedFileName)
    {
        if (!Directory.Exists(driverDir))
            return;
        var wrongCase = Directory.EnumerateFiles(driverDir, "*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .OfType<string>()
            .FirstOrDefault(actual => !string.Equals(actual, expectedFileName, StringComparison.Ordinal)
                && string.Equals(actual, expectedFileName, StringComparison.OrdinalIgnoreCase));
        if (wrongCase is not null)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"SQL query file '{wrongCase}' in '{driverDir}' must match exact casing '{expectedFileName}'."));
        }
    }

    internal static bool HasExecutableSql(string sql)
    {
        var index = 0;
        while (index < sql.Length)
        {
            if (char.IsWhiteSpace(sql[index]) || sql[index] is '\uFEFF' or ';')
            {
                index++;
                continue;
            }
            if (TrySkipComment(sql, ref index))
                continue;
            return true;
        }
        return false;
    }

    internal static void SkipTrivia(string sql, ref int index)
    {
        while (index < sql.Length)
        {
            if (char.IsWhiteSpace(sql[index]) || sql[index] == '\uFEFF')
            {
                index++;
                continue;
            }
            if (TrySkipComment(sql, ref index))
                continue;
            return;
        }
    }

    internal static bool TrySkipComment(string sql, ref int index)
    {
        if (index + 1 >= sql.Length)
            return false;
        if (sql[index] == '-' && sql[index + 1] == '-')
        {
            var offset = sql.AsSpan(index + 2).IndexOf('\n');
            index = offset < 0 ? sql.Length : index + 2 + offset + 1;
            return true;
        }
        if (sql[index] == '/' && sql[index + 1] == '*')
        {
            SkipBlockComment(sql, ref index);
            return true;
        }
        return false;
    }

    internal static void SkipQuoted(string sql, ref int index, char quote)
    {
        index++;
        while (index < sql.Length)
        {
            if (sql[index] == quote && index + 1 < sql.Length && sql[index + 1] == quote)
            {
                index += 2;
                continue;
            }
            if (sql[index++] == quote)
                return;
        }
    }

    private static void SkipBlockComment(string sql, ref int index)
    {
        index += 2;
        var depth = 1;
        while (index + 1 < sql.Length && depth > 0)
        {
            var delta = MatchBlockDelimiter(sql, index);
            if (delta != 0)
            {
                depth += delta;
                index += 2;
            }
            else
            {
                index++;
            }
        }
        if (depth > 0)
            index = sql.Length;
    }

    private static int MatchBlockDelimiter(string sql, int index)
    {
        if (sql[index] == '/' && sql[index + 1] == '*')
            return 1;
        return sql[index] == '*' && sql[index + 1] == '/' ? -1 : 0;
    }
}
