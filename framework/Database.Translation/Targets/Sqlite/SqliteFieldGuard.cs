using Google.Protobuf;
using Google.Protobuf.Reflection;
using PgSqlParser;
using System.Collections;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Central fail-closed AST field guard covering every handled PostgreSQL protobuf node type.</summary>
internal static class SqliteFieldGuard
{
    private static readonly FrozenDictionary<Type, int[]> HandledFields =
        new Dictionary<Type, int[]>
        {
            [typeof(CreateStmt)] = [CreateStmt.RelationFieldNumber, CreateStmt.TableEltsFieldNumber, CreateStmt.InhRelationsFieldNumber, CreateStmt.PartboundFieldNumber, CreateStmt.PartspecFieldNumber, CreateStmt.OfTypenameFieldNumber, CreateStmt.OptionsFieldNumber, CreateStmt.OncommitFieldNumber, CreateStmt.TablespacenameFieldNumber, CreateStmt.AccessMethodFieldNumber, CreateStmt.IfNotExistsFieldNumber],
            [typeof(ColumnDef)] = [ColumnDef.ColnameFieldNumber, ColumnDef.TypeNameFieldNumber, ColumnDef.CompressionFieldNumber, ColumnDef.IsNotNullFieldNumber, ColumnDef.IsFromTypeFieldNumber, ColumnDef.StorageFieldNumber, ColumnDef.CollClauseFieldNumber, ColumnDef.ConstraintsFieldNumber, ColumnDef.FdwoptionsFieldNumber],
            [typeof(Constraint)] = [Constraint.ContypeFieldNumber, Constraint.ConnameFieldNumber, Constraint.DeferrableFieldNumber, Constraint.InitdeferredFieldNumber, Constraint.InitiallyValidFieldNumber, Constraint.IsEnforcedFieldNumber, Constraint.IsNoInheritFieldNumber, Constraint.RawExprFieldNumber, Constraint.GeneratedWhenFieldNumber, Constraint.GeneratedKindFieldNumber, Constraint.NullsNotDistinctFieldNumber, Constraint.KeysFieldNumber, Constraint.PktableFieldNumber, Constraint.FkAttrsFieldNumber, Constraint.PkAttrsFieldNumber, Constraint.FkMatchtypeFieldNumber, Constraint.FkUpdActionFieldNumber, Constraint.FkDelActionFieldNumber, Constraint.SkipValidationFieldNumber],
            [typeof(AlterTableStmt)] = [AlterTableStmt.RelationFieldNumber, AlterTableStmt.CmdsFieldNumber, AlterTableStmt.ObjtypeFieldNumber, AlterTableStmt.MissingOkFieldNumber],
            [typeof(AlterTableCmd)] = [AlterTableCmd.SubtypeFieldNumber, AlterTableCmd.NameFieldNumber, AlterTableCmd.DefFieldNumber, AlterTableCmd.BehaviorFieldNumber, AlterTableCmd.MissingOkFieldNumber],
            [typeof(IndexStmt)] = [IndexStmt.IdxnameFieldNumber, IndexStmt.RelationFieldNumber, IndexStmt.AccessMethodFieldNumber, IndexStmt.TableSpaceFieldNumber, IndexStmt.IndexParamsFieldNumber, IndexStmt.IndexIncludingParamsFieldNumber, IndexStmt.OptionsFieldNumber, IndexStmt.WhereClauseFieldNumber, IndexStmt.UniqueFieldNumber, IndexStmt.NullsNotDistinctFieldNumber, IndexStmt.ConcurrentFieldNumber, IndexStmt.IfNotExistsFieldNumber],
            [typeof(IndexElem)] = [IndexElem.NameFieldNumber, IndexElem.ExprFieldNumber, IndexElem.OpclassFieldNumber, IndexElem.OrderingFieldNumber, IndexElem.NullsOrderingFieldNumber],
            [typeof(ViewStmt)] = [ViewStmt.ViewFieldNumber, ViewStmt.QueryFieldNumber, ViewStmt.ReplaceFieldNumber, ViewStmt.OptionsFieldNumber, ViewStmt.WithCheckOptionFieldNumber],
            [typeof(DropStmt)] = [DropStmt.ObjectsFieldNumber, DropStmt.RemoveTypeFieldNumber, DropStmt.BehaviorFieldNumber, DropStmt.MissingOkFieldNumber, DropStmt.ConcurrentFieldNumber],
            [typeof(RenameStmt)] = [RenameStmt.RenameTypeFieldNumber, RenameStmt.RelationTypeFieldNumber, RenameStmt.RelationFieldNumber, RenameStmt.SubnameFieldNumber, RenameStmt.NewnameFieldNumber, RenameStmt.BehaviorFieldNumber, RenameStmt.MissingOkFieldNumber],
            [typeof(CreateSchemaStmt)] = [CreateSchemaStmt.SchemanameFieldNumber, CreateSchemaStmt.SchemaEltsFieldNumber, CreateSchemaStmt.IfNotExistsFieldNumber],
            [typeof(CommentStmt)] = [CommentStmt.ObjtypeFieldNumber, CommentStmt.ObjectFieldNumber, CommentStmt.CommentFieldNumber],
            [typeof(SelectStmt)] = [SelectStmt.DistinctClauseFieldNumber, SelectStmt.IntoClauseFieldNumber, SelectStmt.TargetListFieldNumber, SelectStmt.FromClauseFieldNumber, SelectStmt.WhereClauseFieldNumber, SelectStmt.GroupClauseFieldNumber, SelectStmt.GroupDistinctFieldNumber, SelectStmt.HavingClauseFieldNumber, SelectStmt.WindowClauseFieldNumber, SelectStmt.ValuesListsFieldNumber, SelectStmt.SortClauseFieldNumber, SelectStmt.LimitOffsetFieldNumber, SelectStmt.LimitCountFieldNumber, SelectStmt.LimitOptionFieldNumber, SelectStmt.LockingClauseFieldNumber, SelectStmt.WithClauseFieldNumber, SelectStmt.OpFieldNumber, SelectStmt.AllFieldNumber, SelectStmt.LargFieldNumber, SelectStmt.RargFieldNumber],
            [typeof(InsertStmt)] = [InsertStmt.RelationFieldNumber, InsertStmt.ColsFieldNumber, InsertStmt.SelectStmtFieldNumber, InsertStmt.OnConflictClauseFieldNumber, InsertStmt.ReturningClauseFieldNumber, InsertStmt.WithClauseFieldNumber, InsertStmt.OverrideFieldNumber],
            [typeof(UpdateStmt)] = [UpdateStmt.RelationFieldNumber, UpdateStmt.TargetListFieldNumber, UpdateStmt.WhereClauseFieldNumber, UpdateStmt.FromClauseFieldNumber, UpdateStmt.ReturningClauseFieldNumber, UpdateStmt.WithClauseFieldNumber],
            [typeof(DeleteStmt)] = [DeleteStmt.RelationFieldNumber, DeleteStmt.UsingClauseFieldNumber, DeleteStmt.WhereClauseFieldNumber, DeleteStmt.ReturningClauseFieldNumber, DeleteStmt.WithClauseFieldNumber],
            [typeof(WithClause)] = [WithClause.CtesFieldNumber, WithClause.RecursiveFieldNumber],
            [typeof(CommonTableExpr)] = [CommonTableExpr.CtenameFieldNumber, CommonTableExpr.AliascolnamesFieldNumber, CommonTableExpr.CtematerializedFieldNumber, CommonTableExpr.CtequeryFieldNumber, CommonTableExpr.SearchClauseFieldNumber, CommonTableExpr.CycleClauseFieldNumber],
            [typeof(OnConflictClause)] = [OnConflictClause.ActionFieldNumber, OnConflictClause.InferFieldNumber, OnConflictClause.TargetListFieldNumber, OnConflictClause.WhereClauseFieldNumber],
            [typeof(InferClause)] = [InferClause.IndexElemsFieldNumber, InferClause.WhereClauseFieldNumber, InferClause.ConnameFieldNumber],
            [typeof(ReturningClause)] = [ReturningClause.OptionsFieldNumber, ReturningClause.ExprsFieldNumber],
            [typeof(RangeVar)] = [RangeVar.CatalognameFieldNumber, RangeVar.SchemanameFieldNumber, RangeVar.RelnameFieldNumber, RangeVar.InhFieldNumber, RangeVar.RelpersistenceFieldNumber, RangeVar.AliasFieldNumber],
            [typeof(RangeSubselect)] = [RangeSubselect.LateralFieldNumber, RangeSubselect.SubqueryFieldNumber, RangeSubselect.AliasFieldNumber],
            [typeof(JoinExpr)] = [JoinExpr.JointypeFieldNumber, JoinExpr.IsNaturalFieldNumber, JoinExpr.LargFieldNumber, JoinExpr.RargFieldNumber, JoinExpr.UsingClauseFieldNumber, JoinExpr.QualsFieldNumber, JoinExpr.AliasFieldNumber],
            [typeof(Alias)] = [Alias.AliasnameFieldNumber, Alias.ColnamesFieldNumber],
            [typeof(ResTarget)] = [ResTarget.NameFieldNumber, ResTarget.IndirectionFieldNumber, ResTarget.ValFieldNumber],
            [typeof(SortBy)] = [SortBy.NodeFieldNumber, SortBy.SortbyDirFieldNumber, SortBy.SortbyNullsFieldNumber, SortBy.UseOpFieldNumber],
            [typeof(WindowDef)] = [WindowDef.NameFieldNumber, WindowDef.RefnameFieldNumber, WindowDef.PartitionClauseFieldNumber, WindowDef.OrderClauseFieldNumber, WindowDef.FrameOptionsFieldNumber, WindowDef.StartOffsetFieldNumber, WindowDef.EndOffsetFieldNumber],
            [typeof(FuncCall)] = [FuncCall.FuncnameFieldNumber, FuncCall.ArgsFieldNumber, FuncCall.AggOrderFieldNumber, FuncCall.AggFilterFieldNumber, FuncCall.OverFieldNumber, FuncCall.AggWithinGroupFieldNumber, FuncCall.AggStarFieldNumber, FuncCall.AggDistinctFieldNumber, FuncCall.FuncVariadicFieldNumber, FuncCall.FuncformatFieldNumber],
            [typeof(A_Expr)] = [A_Expr.KindFieldNumber, A_Expr.NameFieldNumber, A_Expr.LexprFieldNumber, A_Expr.RexprFieldNumber],
            [typeof(BoolExpr)] = [BoolExpr.BoolopFieldNumber, BoolExpr.ArgsFieldNumber],
            [typeof(NullTest)] = [NullTest.ArgFieldNumber, NullTest.NulltesttypeFieldNumber, NullTest.ArgisrowFieldNumber],
            [typeof(BooleanTest)] = [BooleanTest.ArgFieldNumber, BooleanTest.BooltesttypeFieldNumber],
            [typeof(CaseExpr)] = [CaseExpr.ArgFieldNumber, CaseExpr.ArgsFieldNumber, CaseExpr.DefresultFieldNumber],
            [typeof(CaseWhen)] = [CaseWhen.ExprFieldNumber, CaseWhen.ResultFieldNumber],
            [typeof(CoalesceExpr)] = [CoalesceExpr.ArgsFieldNumber],
            [typeof(MinMaxExpr)] = [MinMaxExpr.OpFieldNumber, MinMaxExpr.ArgsFieldNumber],
            [typeof(SubLink)] = [SubLink.SubLinkTypeFieldNumber, SubLink.TestexprFieldNumber, SubLink.OperNameFieldNumber, SubLink.SubselectFieldNumber],
            [typeof(TypeCast)] = [TypeCast.ArgFieldNumber, TypeCast.TypeNameFieldNumber],
            [typeof(TypeName)] = [TypeName.NamesFieldNumber, TypeName.SetofFieldNumber, TypeName.PctTypeFieldNumber, TypeName.TypmodsFieldNumber, TypeName.TypemodFieldNumber, TypeName.ArrayBoundsFieldNumber],
            [typeof(CollateClause)] = [CollateClause.ArgFieldNumber, CollateClause.CollnameFieldNumber],
            [typeof(ColumnRef)] = [ColumnRef.FieldsFieldNumber],
            [typeof(ParamRef)] = [ParamRef.NumberFieldNumber],
            [typeof(SQLValueFunction)] = [SQLValueFunction.OpFieldNumber, SQLValueFunction.TypmodFieldNumber],
            [typeof(RowExpr)] = [RowExpr.ArgsFieldNumber, RowExpr.RowFormatFieldNumber],
            [typeof(MultiAssignRef)] = [MultiAssignRef.SourceFieldNumber, MultiAssignRef.ColnoFieldNumber, MultiAssignRef.NcolumnsFieldNumber],
            [typeof(A_Const)] = [A_Const.IvalFieldNumber, A_Const.FvalFieldNumber, A_Const.BoolvalFieldNumber, A_Const.SvalFieldNumber, A_Const.BsvalFieldNumber, A_Const.IsnullFieldNumber],
        }.ToFrozenDictionary();

    internal static void Verify(IMessage message, SqliteTranslationContext context)
    {
        if (!HandledFields.TryGetValue(message.GetType(), out var allowed))
        {
            context.Fail(
                message.Descriptor.Name,
                $"PostgreSQL AST node '{message.Descriptor.Name}' is not registered in the SQLite translator guard.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite file.");
            return;
        }

        foreach (var field in message.Descriptor.Fields.InDeclarationOrder())
        {
            if (IsMetadataField(field.Name) || Contains(allowed, field.FieldNumber))
                continue;

            var value = field.Accessor.GetValue(message);
            if (!IsSet(field, value))
                continue;

            context.Fail(
                $"{message.Descriptor.Name}.{field.Name}",
                $"PostgreSQL syntax field '{field.Name}' on '{message.Descriptor.Name}' is not supported by the SQLite translator.",
                "Rewrite without this PostgreSQL-specific clause, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file.");
        }
    }

    private static bool IsMetadataField(string name) =>
        name is "location" or "stmt_location" or "stmt_len" or "is_local" or "rexpr_list_start" or "rexpr_list_end";

    private static bool Contains(int[] fieldNumbers, int target)
    {
        foreach (var number in fieldNumbers)
        {
            if (number == target)
                return true;
        }
        return false;
    }

    private static bool IsSet(FieldDescriptor field, object? value)
    {
        if (value is null)
            return false;
        if (field.IsRepeated)
            return value is ICollection collection && collection.Count > 0;
        if (value is string s)
            return s.Length > 0;
        if (value is ByteString bs)
            return bs.Length > 0;
        if (value is IConvertible convertible)
            return convertible.ToDouble(CultureInfo.InvariantCulture) != 0;
        return true;
    }
}
