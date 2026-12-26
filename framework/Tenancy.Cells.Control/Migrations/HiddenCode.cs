using Google.Protobuf;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Accepts only expressions of built-in parts where PostgreSQL can run them during the migrations.
/// It runs some of them although the new table has no rows: a default or check that <c>alter table</c> adds, an index, a generated column and a partition.
/// An insert also runs the defaults, checks, types and policies of all new tables.
/// </summary>
internal static class HiddenCode
{
    private const string NoInsert =
        "Leave it out, or use a built-in form that the documentation of the control tool lists. When only an insert needs it, insert the rows in the code of the new version instead of in a migration.";

    private static readonly FrozenSet<string> Functions = BuiltInNames.List(
        "now clock_timestamp statement_timestamp transaction_timestamp timezone date_trunc date_part date_bin extract age make_date make_interval to_char to_date to_timestamp " +
        "gen_random_uuid uuidv4 uuidv7 random nextval current_setting md5 sha256 encode decode hashtext hashtextextended " +
        "lower upper btrim ltrim rtrim length char_length octet_length concat concat_ws format initcap left right lpad rpad reverse replace regexp_replace " +
        "translate substring substr split_part position strpos starts_with like_escape similar_to_escape string_to_array to_tsvector setweight " +
        "abs ceil ceiling floor round trunc mod power sign num_nulls num_nonnulls cardinality array_length array_position array_remove array_to_string " +
        "to_jsonb json_build_object json_build_array json_typeof jsonb_build_object jsonb_build_array jsonb_typeof jsonb_array_length jsonb_extract_path jsonb_extract_path_text " +
        "int4range int8range numrange daterange tsrange tstzrange isempty lower_inf upper_inf point");

    private static readonly FrozenSet<string> Operators = BuiltInNames.List(
        "= <> < <= > >= + - * / % ^ & | # << >> <<= >>= || -> ->> #> #>> @> <@ ? ?| ?& && -|- @@ ^@ ~ ~* !~ !~* ~~ ~~* !~~ !~~*");

    /// <summary>The parts of a statement that run no code, or whose names are checked on their own.</summary>
    private static readonly FrozenSet<Type> Parts = new[]
    {
        typeof(Node), typeof(List), typeof(PgSqlParser.String), typeof(Integer), typeof(Float), typeof(PgSqlParser.Boolean), typeof(BitString), typeof(A_Const), typeof(A_Star),
        typeof(CreateStmt), typeof(AlterTableStmt), typeof(AlterTableCmd), typeof(IndexStmt), typeof(InsertStmt), typeof(SelectStmt), typeof(CreatePolicyStmt),
        typeof(ColumnDef), typeof(Constraint), typeof(TableLikeClause), typeof(PartitionSpec), typeof(PartitionElem), typeof(PartitionBoundSpec), typeof(PartitionCmd), typeof(IndexElem),
        typeof(ResTarget), typeof(OnConflictClause), typeof(InferClause), typeof(ReturningClause), typeof(RangeVar), typeof(RoleSpec), typeof(DefElem), typeof(TypeName),
        typeof(ColumnRef), typeof(A_Indirection), typeof(A_Indices), typeof(TypeCast), typeof(CollateClause), typeof(A_ArrayExpr), typeof(RowExpr), typeof(SetToDefault),
        typeof(SQLValueFunction), typeof(FuncCall), typeof(A_Expr), typeof(BoolExpr), typeof(NullTest), typeof(BooleanTest), typeof(CaseExpr), typeof(CaseWhen),
        typeof(CoalesceExpr), typeof(MinMaxExpr),
    }.ToFrozenSet();

    /// <summary>Checks a statement that belongs to a new table.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="created">What the pending migrations created so far.</param>
    /// <param name="inserts">Whether any pending migration inserts rows.</param>
    internal static IEnumerable<Refusal> FindRefusals(IMessage statement, CreatedNames created, bool inserts) => inserts
        ? [.. FindCopies(statement, created), .. FindUnknown(statement, created), .. FindTypes(statement, created), .. FindClasses(statement, created)]
        : FindWhatAlwaysRuns(statement).SelectMany(part => FindUnknown(part, created).Concat(FindTypes(part, created, created.IsFromExtension)));

    /// <summary>Without an insert, <c>create table</c> only stores its defaults and checks.</summary>
    private static IEnumerable<IMessage> FindWhatAlwaysRuns(IMessage statement) => statement is not CreateStmt table
        ? [statement]
        : table.Descendants<Constraint>().Where(static rule => rule.Contype is ConstrType.ConstrGenerated or ConstrType.ConstrExclusion)
            .Concat<IMessage?>([table.Partspec, table.Partbound]).OfType<IMessage>();

    private static IEnumerable<Refusal> FindUnknown(IMessage part, CreatedNames created) =>
    [
        .. part.Descendants<IMessage>().Where(static found => !Parts.Contains(found.GetType())).Take(1).Select(static found => Unknown($"the expression {found.Descriptor.Name}")),
        .. part.Descendants<FuncCall>().Where(call => !BuiltInNames.IsIn(call.Funcname, Functions) || (call.Args.Count > 0 && created.HasOwnFunction(call.Funcname))).Select(Function),
        .. part.Descendants<A_Expr>()
            .Where(operation => created.HasOwnOperator(operation) || !(BuiltInNames.IsIn(operation.Name, Operators) || IsBetween(operation)))
            .Select(static operation => Unknown($"the operator {string.Join('.', operation.Name.Select(static name => name.String.Sval))}")),
        .. FindOwnCode(part, created),
    ];

    private static bool IsBetween(A_Expr operation) => operation.Kind is
        A_Expr_Kind.AexprBetween or A_Expr_Kind.AexprNotBetween or A_Expr_Kind.AexprBetweenSym or A_Expr_Kind.AexprNotBetweenSym;

    private static IEnumerable<Refusal> FindCopies(IMessage statement, CreatedNames created)
    {
        var copied = statement.Descendants<TableLikeClause>()
            .Where(copy => !created.HasTable(copy.Relation))
            .Select(static copy => CreatedNames.Show(copy.Relation));
        if (statement is CreateStmt { OfTypename: { } type })
            copied = copied.Append(CreatedNames.Show(type.Names));
        return copied.Select(static name => new Refusal(
            $"copies the columns of {name} while a pending migration inserts rows. The copy can contain defaults and checks that run unknown code.",
            $"Write the columns out. {NoInsert}"));
    }

    private static IEnumerable<Refusal> FindTypes(IMessage statement, CreatedNames created, Func<TypeName, bool>? accepts = null)
    {
        var serial = statement.Descendants<ColumnDef>().Select(static column => column.TypeName).OfType<TypeName>().Where(ColumnTypes.IsSerial).ToHashSet();
        return statement.Descendants<TypeName>()
            .Where(type => !serial.Contains(type) && !ColumnTypes.IsKnown(type, created) && accepts?.Invoke(type) != true && (statement as CreateStmt)?.OfTypename != type)
            .Select(static type => Unknown($"the type {CreatedNames.Show(type.Names)}"));
    }

    private static IEnumerable<Refusal> FindClasses(IMessage statement, CreatedNames created) => statement.Descendants<IndexElem>().Select(static element => element.Opclass)
        .Concat(statement.Descendants<PartitionElem>().Select(static element => element.Opclass))
        .Where(name => !created.IsKnownClass(name))
        .Select(static name => Unknown($"the operator class {CreatedNames.Show(name)}"))
        .Concat(statement.Descendants<Constraint>().Where(static rule => rule.Contype == ConstrType.ConstrExclusion).Select(static _ => Unknown("an exclusion constraint")));

    /// <summary>
    /// Finds code that runs without being named as a function.
    /// PostgreSQL reads <c>a.b</c> as a call of the function <c>b</c> when <c>a</c> has no such column, and <c>case</c> uses the operator <c>=</c>.
    /// </summary>
    private static IEnumerable<Refusal> FindOwnCode(IMessage statement, CreatedNames created)
    {
        var fields = statement.Descendants<ColumnRef>().SelectMany(static column => column.Fields.Skip(1).Select(field => (Field: field, HasShortForm: column.Fields[0].String?.Sval != "excluded")))
            .Concat(statement.Descendants<A_Indirection>().SelectMany(static value => value.Indirection).Select(static field => (Field: field, HasShortForm: false)));
        foreach (var (field, hasShortForm) in fields.Where(found => found.Field.String is not null && created.HasOwnFunction([found.Field])))
        {
            var name = PgIdentifier.Quote(field.String.Sval);
            yield return Unknown(
                $"the name {name} after a point, which can also be a function of your own,",
                hasShortForm ? $"Write only {name}, without the table in front of it. A name without a point is always a column." : NoInsert);
        }

        if (created.HasOwnEquality && statement.Descendants<CaseExpr>().Any(static choice => choice.Arg is not null))
            yield return Unknown("the operator = in 'case'");
        if (statement is InsertStmt && (created.HasOwnCasts || created.HasOwnClasses))
            yield return Unknown("a database with casts or default operator classes of its own");
    }

    private static Refusal Function(FuncCall call) => call.Funcname.Count == 1 && Functions.Contains(call.Funcname[0].String.Sval)
        ? new(
            $"does not write 'pg_catalog.{call.Funcname[0].String.Sval}' with its schema. The database has another function with this name, which could run instead.",
            "Write the schema 'pg_catalog' in front of the name.")
        : Unknown($"the function {CreatedNames.Show(call.Funcname)}");

    private static Refusal Unknown(string part, string wayOut = NoInsert) => new(
        $"uses {part}. PostgreSQL can run it during the migration, and the check cannot know what code this is.",
        wayOut);
}
