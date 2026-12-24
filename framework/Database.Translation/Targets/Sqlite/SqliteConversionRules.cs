using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>The SQL that each supported conversion between value types needs. A missing entry means that the conversion is refused.</summary>
internal static class SqliteConversionRules
{
    private readonly record struct ConversionKey(SqlValueType Source, SqlValueType Target, ConversionContext Context);
    private readonly record struct ParamKey(SqlValueType Target, ConversionContext Context);

    private delegate SqlFragment ConversionRenderer(SqlFragment sql);

    private static readonly FrozenDictionary<ConversionKey, ConversionRenderer> Table = BuildTable();
    private static readonly FrozenDictionary<ParamKey, ConversionRenderer> ParamTable = BuildParamTable();

    internal static SqlFragment? Render(TranslatedExpr expr, SqlValueType targetType, ConversionContext conversionContext) =>
        Table.TryGetValue(new ConversionKey(expr.Type, targetType, conversionContext), out var renderer) ? renderer(expr.Sql) : null;

    internal static SqlFragment? RenderParameter(SqlFragment sql, SqlValueType targetType, ConversionContext conversionContext) =>
        ParamTable.TryGetValue(new ParamKey(targetType, conversionContext), out var renderer) ? renderer(sql) : null;

    private static SqlFragment FormatNormTemporal(SqlFragment p) => $"(CASE WHEN length({p}) = 10 THEN {p} || 'T00:00:00.0000000' ELSE rtrim({p}, 'Z') END)";

        private static FrozenDictionary<ParamKey, ConversionRenderer> BuildParamTable()
    {
        var map = new Dictionary<ParamKey, ConversionRenderer>();
        static SqlFragment NormTs(SqlFragment p) => FormatNormTemporal(p);
        static SqlFragment NormTz(SqlFragment p) => $"({FormatNormTemporal(p)} || 'Z')";
        static SqlFragment SafeDate(SqlFragment p) => $"COALESCE(date({p}), {p})";

        foreach (var ctx in new[] { ConversionContext.Comparison, ConversionContext.Implicit, ConversionContext.Assignment }) { map[new ParamKey(SqlValueType.Timestamp, ctx)] = NormTs; map[new ParamKey(SqlValueType.Timestamptz, ctx)] = NormTz; }
        map[new ParamKey(SqlValueType.Date, ConversionContext.Assignment)] = SafeDate;
        map[new ParamKey(SqlValueType.Date, ConversionContext.ExplicitCast)] = SqliteRuntimeGuard.DateParameter;
        map[new ParamKey(SqlValueType.Text, ConversionContext.ExplicitCast)] = static p => $"CAST({p} AS TEXT)";
        map[new ParamKey(SqlValueType.BinaryText, ConversionContext.ExplicitCast)] = static p => $"CAST({p} AS TEXT)";
        map[new ParamKey(SqlValueType.Boolean, ConversionContext.ExplicitCast)] = SqliteRuntimeGuard.BooleanParameter;
        map[new ParamKey(SqlValueType.Uuid, ConversionContext.ExplicitCast)] = SqliteRuntimeGuard.UuidParameter;
        map[new ParamKey(SqlValueType.Double, ConversionContext.ExplicitCast)] = SqliteRuntimeGuard.DoubleParameter;
        map[new ParamKey(SqlValueType.Numeric, ConversionContext.ExplicitCast)] = SqliteRuntimeGuard.DoubleParameter;
        foreach (var type in new[] { SqlValueType.Timestamp, SqlValueType.Timestamptz })
            map[new ParamKey(type, ConversionContext.ExplicitCast)] = p => SqliteRuntimeGuard.TemporalParameter(p, type);
        foreach (var type in new[] { SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt })
            map[new ParamKey(type, ConversionContext.ExplicitCast)] = p => SqliteRuntimeGuard.IntegerParameter(p, type);
        foreach (var type in new[]
        {
            SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt, SqlValueType.Double, SqlValueType.Numeric,
            SqlValueType.IntegralNumeric, SqlValueType.IntegerAverage, SqlValueType.ParameterNumeric,
        })
        {
            map[new ParamKey(type, ConversionContext.Comparison)] = SqliteRuntimeGuard.NumericParameter;
            map[new ParamKey(type, ConversionContext.Implicit)] = SqliteRuntimeGuard.NumericParameter;
        }
        foreach (var type in new[] { SqlValueType.Double, SqlValueType.Numeric })
        {
            map[new ParamKey(type, ConversionContext.Implicit)] = SqliteRuntimeGuard.DoubleParameter;
            map[new ParamKey(type, ConversionContext.Assignment)] = SqliteRuntimeGuard.NumericParameter;
        }
        return map.ToFrozenDictionary();
    }

    private static FrozenDictionary<ConversionKey, ConversionRenderer> BuildTable()
    {
        var map = new Dictionary<ConversionKey, ConversionRenderer>();
        static SqlFragment Identity(SqlFragment sql) => sql;
        static SqlFragment CastReal(SqlFragment sql) => $"CAST({sql} AS REAL)";
        static SqlFragment CastText(SqlFragment sql) => $"CAST({sql} AS TEXT)";
        static SqlFragment BoolToText(SqlFragment sql) => $"(CASE WHEN {sql} IS NULL THEN NULL WHEN {sql} <> 0 THEN 'true' ELSE 'false' END)";
        void Add(SqlValueType src, SqlValueType dst, ConversionRenderer fn, params ConversionContext[] contexts)
        {
            foreach (var ctx in contexts)
                map[new ConversionKey(src, dst, ctx)] = fn;
        }
        ConversionContext[] all = [ConversionContext.Comparison, ConversionContext.Implicit, ConversionContext.Assignment, ConversionContext.ExplicitCast];
        ConversionContext[] assignAndExplicit = [ConversionContext.Assignment, ConversionContext.ExplicitCast];
        ConversionContext[] explicitOnly = [ConversionContext.ExplicitCast];
        ConversionContext[] combine = [ConversionContext.Comparison, ConversionContext.Implicit];
        SqlValueType[] integers = [SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt];
        Add(SqlValueType.Text, SqlValueType.BinaryText, Identity, all);
        Add(SqlValueType.BinaryText, SqlValueType.Text, Identity, all);
        Add(SqlValueType.SmallInt, SqlValueType.Integer, Identity, all);
        Add(SqlValueType.SmallInt, SqlValueType.BigInt, Identity, all);
        Add(SqlValueType.Integer, SqlValueType.BigInt, Identity, all);
        Add(SqlValueType.BigInt, SqlValueType.Integer, Identity, assignAndExplicit);
        Add(SqlValueType.BigInt, SqlValueType.SmallInt, Identity, assignAndExplicit);
        Add(SqlValueType.Integer, SqlValueType.SmallInt, Identity, assignAndExplicit);
        foreach (var intType in integers)
        {
            Add(intType, SqlValueType.Double, CastReal, all);
            Add(intType, SqlValueType.Numeric, CastReal, all);
            Add(intType, SqlValueType.Text, CastText, assignAndExplicit);
            Add(intType, SqlValueType.BinaryText, CastText, assignAndExplicit);
        }
        Add(SqlValueType.Numeric, SqlValueType.Double, CastReal, all);
        AddIntegralNumeric();
        AddIntegerAverage();
        AddParameterNumeric();
        Add(SqlValueType.Double, SqlValueType.Numeric, CastReal, assignAndExplicit);
        Add(SqlValueType.Integer, SqlValueType.Boolean, static sql => $"(({sql}) <> 0)", explicitOnly);
        Add(SqlValueType.Boolean, SqlValueType.Integer, Identity, explicitOnly);
        Add(SqlValueType.Boolean, SqlValueType.Text, BoolToText, assignAndExplicit);
        Add(SqlValueType.Boolean, SqlValueType.BinaryText, BoolToText, assignAndExplicit);
        Add(SqlValueType.Uuid, SqlValueType.Text, Identity, assignAndExplicit);
        Add(SqlValueType.Uuid, SqlValueType.BinaryText, Identity, assignAndExplicit);
        Add(SqlValueType.Date, SqlValueType.Text, Identity, assignAndExplicit);
        Add(SqlValueType.Date, SqlValueType.BinaryText, Identity, assignAndExplicit);
        Add(SqlValueType.Date, SqlValueType.Timestamp, static sql => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'T00:00:00.0000000' END)", all);
        Add(SqlValueType.Date, SqlValueType.Timestamptz, static sql => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'T00:00:00.0000000Z' END)", all);
        Add(SqlValueType.Timestamp, SqlValueType.Timestamptz, static sql => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'Z' END)", all);
        Add(SqlValueType.Timestamptz, SqlValueType.Timestamp, static sql => $"rtrim({sql}, 'Z')", assignAndExplicit);
        Add(SqlValueType.Timestamp, SqlValueType.Date, static sql => $"date({sql})", assignAndExplicit);
        Add(SqlValueType.Timestamptz, SqlValueType.Date, static sql => $"date({sql})", assignAndExplicit);

        return map.ToFrozenDictionary();

        void AddIntegralNumeric()
        {
            foreach (var integer in integers)
            {
                Add(integer, SqlValueType.IntegralNumeric, Identity, combine);
                Add(SqlValueType.IntegralNumeric, integer, Identity, assignAndExplicit);
            }
            Add(SqlValueType.IntegralNumeric, SqlValueType.Double, CastReal, all);
            Add(SqlValueType.IntegralNumeric, SqlValueType.Numeric, CastReal, all);
            Add(SqlValueType.IntegralNumeric, SqlValueType.Text, CastText, assignAndExplicit);
            Add(SqlValueType.IntegralNumeric, SqlValueType.BinaryText, CastText, assignAndExplicit);
        }

        void AddIntegerAverage()
        {
            foreach (var integer in integers)
            {
                Add(integer, SqlValueType.IntegerAverage, Identity, ConversionContext.Comparison);
                Add(SqlValueType.IntegerAverage, integer, SqliteRuntimeGuard.RoundAverage, assignAndExplicit);
            }
            Add(SqlValueType.IntegralNumeric, SqlValueType.IntegerAverage, Identity, ConversionContext.Comparison);
            Add(SqlValueType.SmallInt, SqlValueType.IntegerAverage, CastReal, ConversionContext.Implicit);
            Add(SqlValueType.Integer, SqlValueType.IntegerAverage, CastReal, ConversionContext.Implicit);
            Add(SqlValueType.IntegerAverage, SqlValueType.Double, Identity, all);
            Add(SqlValueType.IntegerAverage, SqlValueType.Numeric, Identity, all);
        }

        void AddParameterNumeric()
        {
            foreach (var integer in integers)
            {
                Add(integer, SqlValueType.ParameterNumeric, Identity, combine);
                Add(SqlValueType.ParameterNumeric, integer, Identity, ConversionContext.Assignment);
            }
            Add(SqlValueType.IntegralNumeric, SqlValueType.ParameterNumeric, Identity, combine);
            Add(SqlValueType.IntegerAverage, SqlValueType.ParameterNumeric, Identity, combine);
            Add(SqlValueType.ParameterNumeric, SqlValueType.Double, CastReal, all);
            Add(SqlValueType.ParameterNumeric, SqlValueType.Numeric, CastReal, all);
        }
    }
}
