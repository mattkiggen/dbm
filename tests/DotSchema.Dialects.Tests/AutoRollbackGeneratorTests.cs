using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using Xunit;

namespace DotSchema.Dialects.Tests;

public sealed class AutoRollbackGeneratorTests
{
    private readonly Core.Abstractions.IAutoRollbackGenerator _generator = DotSchemaDialectsFactory.Create().AutoRollbackGenerator;

    [Fact]
    public void ReversibleChanges_GenerateExpectedInverse()
    {
        var createTable = new CreateTableChange { SchemaName = "app", TableName = "users", Columns = [] };
        Assert.True(_generator.SupportsAutoRollback(createTable));
        var dropTable = Assert.IsType<DropTableChange>(Assert.Single(_generator.GenerateRollbackChanges(createTable)!));
        Assert.Equal("app", dropTable.SchemaName);
        Assert.Equal("users", dropTable.TableName);

        var renameTable = new RenameTableChange { OldTableName = "a", NewTableName = "b" };
        var invRename = Assert.IsType<RenameTableChange>(Assert.Single(_generator.GenerateRollbackChanges(renameTable)!));
        Assert.Equal("b", invRename.OldTableName);
        Assert.Equal("a", invRename.NewTableName);

        var addCols = new AddColumnChange
        {
            TableName = "users",
            Columns = [new ColumnConfig { Name = "c1" }, new ColumnConfig { Name = "c2" }]
        };
        var dropped = _generator.GenerateRollbackChanges(addCols)!;
        Assert.Equal(2, dropped.Count);
        Assert.Equal("c2", Assert.IsType<DropColumnChange>(dropped[0]).ColumnName);
        Assert.Equal("c1", Assert.IsType<DropColumnChange>(dropped[1]).ColumnName);

        var addFk = new AddForeignKeyConstraintChange
        {
            BaseTableName = "orders",
            BaseColumnNames = "user_id",
            ReferencedTableName = "users",
            ReferencedColumnNames = "id",
            ConstraintName = "fk_orders_user"
        };
        var dropFk = Assert.IsType<DropForeignKeyConstraintChange>(Assert.Single(_generator.GenerateRollbackChanges(addFk)!));
        Assert.Equal("fk_orders_user", dropFk.ConstraintName);

        var lookup = new AddLookupTableChange
        {
            ExistingTableName = "orders",
            ExistingColumnName = "status",
            NewTableName = "statuses",
            NewColumnName = "code"
        };
        var lookupRollback = _generator.GenerateRollbackChanges(lookup)!;
        Assert.Equal(2, lookupRollback.Count);
        Assert.IsType<DropForeignKeyConstraintChange>(lookupRollback[0]);
        Assert.IsType<DropTableChange>(lookupRollback[1]);

        Assert.IsType<DropIndexChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreateIndexChange { TableName = "t", IndexName = "ix" })!));
        Assert.IsType<DropViewChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreateViewChange { ViewName = "v" })!));
        Assert.IsType<DropSequenceChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreateSequenceChange { SequenceName = "s" })!));
        Assert.IsType<DropPrimaryKeyChange>(Assert.Single(_generator.GenerateRollbackChanges(new AddPrimaryKeyChange { TableName = "t", ColumnNames = "id", ConstraintName = "pk" })!));
        Assert.IsType<DropUniqueConstraintChange>(Assert.Single(_generator.GenerateRollbackChanges(new AddUniqueConstraintChange { TableName = "t", ColumnNames = "c", ConstraintName = "uq" })!));
        Assert.IsType<DropCheckConstraintChange>(Assert.Single(_generator.GenerateRollbackChanges(new AddCheckConstraintChange { TableName = "t", ConstraintName = "ck", ConstraintBody = "x > 0" })!));
        Assert.IsType<DropDefaultValueChange>(Assert.Single(_generator.GenerateRollbackChanges(new AddDefaultValueChange { TableName = "t", ColumnName = "c", DefaultValue = "x" })!));
        Assert.IsType<DropNotNullConstraintChange>(Assert.Single(_generator.GenerateRollbackChanges(new AddNotNullConstraintChange { TableName = "t", ColumnName = "c" })!));
        Assert.IsType<DropProcedureChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreateProcedureChange { ProcedureName = "p" })!));
        Assert.IsType<DropFunctionChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreateFunctionChange { FunctionName = "f" })!));
        Assert.IsType<DropTriggerChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreateTriggerChange { TriggerName = "tr" })!));
        Assert.IsType<DropPackageChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreatePackageChange { PackageName = "pkg" })!));
        Assert.IsType<DropPackageBodyChange>(Assert.Single(_generator.GenerateRollbackChanges(new CreatePackageBodyChange { PackageName = "pkg" })!));
    }

    [Fact]
    public void NonReversibleChanges_ThrowRollbackImpossibleException()
    {
        ChangeBase[] nonReversible =
        [
            new DropTableChange { TableName = "t" },
            new DropColumnChange { TableName = "t", ColumnName = "c" },
            new ModifyDataTypeChange { TableName = "t", ColumnName = "c", NewDataType = "TEXT" },
            new DropIndexChange { IndexName = "ix" },
            new DropViewChange { ViewName = "v" },
            new DropSequenceChange { SequenceName = "s" },
            new InsertChange { TableName = "t" },
            new UpdateChange { TableName = "t" },
            new DeleteChange { TableName = "t" },
            new SqlChange { Sql = "SELECT 1" },
            new SqlFileChange { Path = "a.sql" },
            new CustomChange { ClassName = "x.Y" }
        ];

        foreach (var change in nonReversible)
        {
            Assert.False(_generator.SupportsAutoRollback(change), $"Expected {change.ChangeName} to be non-reversible.");
            Assert.Throws<RollbackImpossibleException>(() => _generator.GenerateRollbackChanges(change));
        }
    }
}
