using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;

namespace DotSchema.Dialects.Rollback;

/// <summary>
/// Generates inverse <see cref="ChangeBase"/> operations for reversible Liquibase changes.
/// Throws <see cref="RollbackImpossibleException"/> for non-reversible changes.
/// </summary>
public sealed class AutoRollbackGenerator : IAutoRollbackGenerator
{
    public bool SupportsAutoRollback(ChangeBase change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change switch
        {
            CreateTableChange => true,
            RenameTableChange => true,
            AddColumnChange => true,
            RenameColumnChange => true,
            AddPrimaryKeyChange => true,
            AddForeignKeyConstraintChange => true,
            AddUniqueConstraintChange => true,
            AddCheckConstraintChange => true,
            AddDefaultValueChange => true,
            AddNotNullConstraintChange => true,
            CreateIndexChange => true,
            CreateViewChange => true,
            RenameViewChange => true,
            CreateSequenceChange => true,
            RenameSequenceChange => true,
            CreateProcedureChange c => !string.IsNullOrWhiteSpace(c.ProcedureName),
            CreateTriggerChange => true,
            CreateFunctionChange => true,
            CreatePackageChange => true,
            CreatePackageBodyChange => true,
            AddLookupTableChange => true,
            EmptyChange => true,
            OutputChange => true,
            TagDatabaseChange => true,
            _ => false
        };
    }

    public IReadOnlyList<ChangeBase>? GenerateRollbackChanges(ChangeBase change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return change switch
        {
            CreateTableChange c => [new DropTableChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName
            }],

            RenameTableChange c => [new RenameTableChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                OldTableName = c.NewTableName,
                NewTableName = c.OldTableName
            }],

            AddColumnChange c => c.Columns
                .Reverse()
                .Select(col => (ChangeBase)new DropColumnChange
                {
                    CatalogName = c.CatalogName,
                    SchemaName = c.SchemaName,
                    TableName = c.TableName,
                    ColumnName = col.Name
                })
                .ToList(),

            RenameColumnChange c => [new RenameColumnChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                OldColumnName = c.NewColumnName,
                NewColumnName = c.OldColumnName,
                ColumnDataType = c.ColumnDataType
            }],

            AddPrimaryKeyChange c => [new DropPrimaryKeyChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                ConstraintName = c.ConstraintName
            }],

            AddForeignKeyConstraintChange c => [new DropForeignKeyConstraintChange
            {
                BaseTableCatalogName = c.BaseTableCatalogName,
                BaseTableSchemaName = c.BaseTableSchemaName,
                BaseTableName = c.BaseTableName,
                ConstraintName = c.ConstraintName
            }],

            AddUniqueConstraintChange c => [new DropUniqueConstraintChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                ConstraintName = c.ConstraintName ?? $"UQ_{c.TableName}",
                UniqueColumns = c.ColumnNames
            }],

            AddCheckConstraintChange c => [new DropCheckConstraintChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                ConstraintName = c.ConstraintName
            }],

            AddDefaultValueChange c => [new DropDefaultValueChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                ColumnName = c.ColumnName,
                ColumnDataType = c.ColumnDataType
            }],

            AddNotNullConstraintChange c => [new DropNotNullConstraintChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                ColumnName = c.ColumnName,
                ColumnDataType = c.ColumnDataType,
                ConstraintName = c.ConstraintName
            }],

            CreateIndexChange c => [new DropIndexChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                IndexName = c.IndexName,
                AssociatedWith = c.AssociatedWith
            }],

            CreateViewChange c => [new DropViewChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                ViewName = c.ViewName
            }],

            RenameViewChange c => [new RenameViewChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                OldViewName = c.NewViewName,
                NewViewName = c.OldViewName
            }],

            CreateSequenceChange c => [new DropSequenceChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                SequenceName = c.SequenceName
            }],

            RenameSequenceChange c => [new RenameSequenceChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                OldSequenceName = c.NewSequenceName,
                NewSequenceName = c.OldSequenceName
            }],

            CreateProcedureChange c when !string.IsNullOrWhiteSpace(c.ProcedureName) => [new DropProcedureChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                ProcedureName = c.ProcedureName
            }],

            CreateTriggerChange c => [new DropTriggerChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                TriggerName = c.TriggerName,
                TableName = c.TableName
            }],

            CreateFunctionChange c => [new DropFunctionChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                FunctionName = c.FunctionName
            }],

            CreatePackageChange c => [new DropPackageChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                PackageName = c.PackageName
            }],

            CreatePackageBodyChange c => [new DropPackageBodyChange
            {
                CatalogName = c.CatalogName,
                SchemaName = c.SchemaName,
                PackageName = c.PackageName
            }],

            AddLookupTableChange c =>
            [
                new DropForeignKeyConstraintChange
                {
                    BaseTableCatalogName = c.ExistingTableCatalogName,
                    BaseTableSchemaName = c.ExistingTableSchemaName,
                    BaseTableName = c.ExistingTableName,
                    ConstraintName = !string.IsNullOrWhiteSpace(c.ConstraintName)
                        ? c.ConstraintName
                        : $"FK_{c.ExistingTableName}_{c.NewTableName}"
                },
                new DropTableChange
                {
                    CatalogName = c.NewTableCatalogName,
                    SchemaName = c.NewTableSchemaName,
                    TableName = c.NewTableName
                }
            ],

            EmptyChange => [],
            OutputChange => [],
            TagDatabaseChange => [],

            _ => throw new RollbackImpossibleException(change.Description, $"Change type '{change.ChangeName}' does not support automatic rollback.")
        };
    }
}
