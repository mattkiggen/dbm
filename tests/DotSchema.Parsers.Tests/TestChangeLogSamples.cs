using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;

namespace DotSchema.Parsers.Tests;

internal static class TestChangeLogSamples
{
    public static IReadOnlyList<ChangeBase> All57Changes() =>
    [
        // Table changes (4)
        new CreateTableChange
        {
            CatalogName = "cat",
            SchemaName = "sch",
            TableName = "users",
            Tablespace = "ts_main",
            Remarks = "Users table",
            IfNotExists = true,
            TableType = "TABLE",
            Columns =
            [
                new ColumnConfig
                {
                    Name = "id",
                    Type = "BIGINT",
                    AutoIncrement = true,
                    StartWith = 1,
                    IncrementBy = 1,
                    Constraints = new ConstraintsConfig { PrimaryKey = true, PrimaryKeyName = "pk_users", Nullable = false }
                },
                new ColumnConfig
                {
                    Name = "email",
                    Type = "VARCHAR(255)",
                    DefaultValue = "none@example.com",
                    Constraints = new ConstraintsConfig { Nullable = false, Unique = true, UniqueConstraintName = "uq_users_email" }
                }
            ]
        },
        new DropTableChange { CatalogName = "cat", SchemaName = "sch", TableName = "old_table", CascadeConstraints = true },
        new RenameTableChange { CatalogName = "cat", SchemaName = "sch", OldTableName = "t1", NewTableName = "t2" },
        new SetTableRemarksChange { CatalogName = "cat", SchemaName = "sch", TableName = "users", Remarks = "Updated remarks" },

        // Column changes (11)
        new AddColumnChange
        {
            SchemaName = "sch",
            TableName = "users",
            Columns = [new ColumnConfig { Name = "age", Type = "INT", DefaultValueNumeric = "0" }]
        },
        new DropColumnChange { SchemaName = "sch", TableName = "users", ColumnName = "legacy_col" },
        new RenameColumnChange { SchemaName = "sch", TableName = "users", OldColumnName = "a", NewColumnName = "b", ColumnDataType = "VARCHAR(50)", Remarks = "renamed" },
        new ModifyDataTypeChange { SchemaName = "sch", TableName = "users", ColumnName = "b", NewDataType = "VARCHAR(100)" },
        new AddAutoIncrementChange { SchemaName = "sch", TableName = "users", ColumnName = "id", ColumnDataType = "BIGINT", StartWith = 10, IncrementBy = 2, GenerationType = "BY DEFAULT", DefaultOnNull = true },
        new AddDefaultValueChange { SchemaName = "sch", TableName = "users", ColumnName = "active", ColumnDataType = "BOOLEAN", DefaultValueBoolean = true, DefaultValueConstraintName = "df_active" },
        new DropDefaultValueChange { SchemaName = "sch", TableName = "users", ColumnName = "active", ColumnDataType = "BOOLEAN" },
        new AddNotNullConstraintChange { SchemaName = "sch", TableName = "users", ColumnName = "email", ColumnDataType = "VARCHAR(255)", DefaultNullValue = "x", ConstraintName = "nn_email", Validate = true },
        new DropNotNullConstraintChange { SchemaName = "sch", TableName = "users", ColumnName = "email", ColumnDataType = "VARCHAR(255)", ConstraintName = "nn_email" },
        new SetColumnRemarksChange { SchemaName = "sch", TableName = "users", ColumnName = "email", ColumnDataType = "VARCHAR(255)", Remarks = "User email" },
        new MergeColumnsChange { SchemaName = "sch", TableName = "users", Column1Name = "first", JoinString = " ", Column2Name = "last", FinalColumnName = "full_name", FinalColumnType = "VARCHAR(200)" },

        // Constraint changes (9)
        new AddPrimaryKeyChange { SchemaName = "sch", TableName = "t2", ColumnNames = "id", ConstraintName = "pk_t2", Clustered = true, Validate = true },
        new DropPrimaryKeyChange { SchemaName = "sch", TableName = "t2", ConstraintName = "pk_t2", DropIndex = true },
        new AddForeignKeyConstraintChange
        {
            BaseTableName = "orders",
            BaseColumnNames = "user_id",
            ConstraintName = "fk_orders_user",
            ReferencedTableName = "users",
            ReferencedColumnNames = "id",
            OnDelete = "CASCADE",
            OnUpdate = "RESTRICT",
            Deferrable = true,
            InitiallyDeferred = false,
            Validate = true
        },
        new DropForeignKeyConstraintChange { BaseTableName = "orders", ConstraintName = "fk_orders_user" },
        new DropAllForeignKeyConstraintsChange { BaseTableName = "orders" },
        new AddUniqueConstraintChange { TableName = "users", ColumnNames = "email", ConstraintName = "uq_email", Disabled = false, Validate = true },
        new DropUniqueConstraintChange { TableName = "users", ConstraintName = "uq_email", UniqueColumns = "email" },
        new AddCheckConstraintChange { TableName = "users", ConstraintName = "chk_age", ConstraintBody = "age >= 0", Validate = true, Disabled = false },
        new DropCheckConstraintChange { TableName = "users", ConstraintName = "chk_age" },

        // Index / View / Sequence changes (9)
        new CreateIndexChange
        {
            TableName = "users",
            IndexName = "idx_users_email",
            Unique = true,
            Clustered = false,
            AssociatedWith = "uniqueConstraint",
            Columns = [new ColumnConfig { Name = "email", Descending = true }]
        },
        new DropIndexChange { TableName = "users", IndexName = "idx_users_email", AssociatedWith = "uniqueConstraint" },
        new CreateViewChange { ViewName = "v_users", SelectQuery = "SELECT id, email FROM users", ReplaceIfExists = true, FullDefinition = false, Remarks = "Active users" },
        new DropViewChange { ViewName = "v_users", IfExists = true },
        new RenameViewChange { OldViewName = "v_users", NewViewName = "v_all_users" },
        new CreateSequenceChange { SequenceName = "seq_orders", StartValue = 100, IncrementBy = 5, MinValue = 1, MaxValue = 999999, Ordered = true, Cycle = false, CacheSize = 20, DataType = "BIGINT" },
        new DropSequenceChange { SequenceName = "seq_orders" },
        new AlterSequenceChange { SequenceName = "seq_orders", IncrementBy = 1, MinValue = 1, MaxValue = 100000, Ordered = false, Cycle = true, CacheSize = 10, RestartWith = 50 },
        new RenameSequenceChange { OldSequenceName = "seq_orders", NewSequenceName = "seq_ord" },

        // Stored logic changes (10)
        new CreateProcedureChange { ProcedureName = "sp_hello", ProcedureText = "CREATE PROCEDURE sp_hello() BEGIN SELECT 1; END", Dbms = "mysql", Comments = "test", ReplaceIfExists = true },
        new DropProcedureChange { ProcedureName = "sp_hello" },
        new CreateTriggerChange { TriggerName = "trg_audit", TableName = "users", TriggerBody = "CREATE TRIGGER trg_audit ...", Dbms = "postgresql", ReplaceIfExists = true, Disabled = false },
        new DropTriggerChange { TriggerName = "trg_audit", TableName = "users" },
        new CreateFunctionChange { FunctionName = "fn_add", FunctionBody = "CREATE FUNCTION fn_add() RETURNS INT ...", Dbms = "postgresql", ReplaceIfExists = true },
        new DropFunctionChange { FunctionName = "fn_add" },
        new CreatePackageChange { PackageName = "pkg_app", PackageText = "PACKAGE pkg_app AS END;", Dbms = "oracle", ReplaceIfExists = true },
        new CreatePackageBodyChange { PackageName = "pkg_app", PackageBodyText = "PACKAGE BODY pkg_app AS END;", Dbms = "oracle", ReplaceIfExists = true },
        new DropPackageChange { PackageName = "pkg_app" },
        new DropPackageBodyChange { PackageName = "pkg_app" },

        // Data and misc changes (14)
        new InsertChange
        {
            TableName = "users",
            Dbms = "sqlite,postgresql",
            Columns =
            [
                new ColumnConfig { Name = "id", ValueNumeric = "1" },
                new ColumnConfig { Name = "email", Value = "admin@example.com" },
                new ColumnConfig { Name = "active", ValueBoolean = true }
            ]
        },
        new UpdateChange
        {
            TableName = "users",
            Where = "id = :value",
            Columns = [new ColumnConfig { Name = "email", Value = "new@example.com" }],
            WhereParams = [new ColumnConfig { Name = "id", ValueNumeric = "1" }]
        },
        new DeleteChange
        {
            TableName = "users",
            Where = "id = ?",
            WhereParams = [new ColumnConfig { Name = "", ValueNumeric = "99" }]
        },
        new LoadDataChange
        {
            TableName = "users",
            File = "data/users.csv",
            RelativeToChangelogFile = true,
            Encoding = "UTF-8",
            Separator = ";",
            QuoteChar = "'",
            CommentLineStartsWith = "//",
            UsePreparedStatements = true,
            Columns =
            [
                new LoadDataColumnConfig { Header = "id", Name = "id", Index = 0, Type = LoadDataColumnType.Numeric, AllowUpdate = false },
                new LoadDataColumnConfig { Header = "email", Name = "email", Type = LoadDataColumnType.String, NullPlaceholder = "NULL" }
            ]
        },
        new LoadUpdateDataChange
        {
            TableName = "users",
            File = "data/users_upsert.csv",
            PrimaryKey = "id",
            OnlyUpdate = true,
            Columns = [new LoadDataColumnConfig { Name = "email", Type = LoadDataColumnType.String }]
        },
        new SqlChange { Sql = "SELECT 1;\nSELECT 2;", Dbms = "sqlite", SplitStatements = false, StripComments = true, EndDelimiter = "//", Comment = "run raw sql" },
        new SqlFileChange { Path = "scripts/init.sql", RelativeToChangelogFile = true, Encoding = "UTF-8", Dbms = "postgresql", SplitStatements = false, StripComments = true, EndDelimiter = "GO" },
        new EmptyChange(),
        new StopChange { Message = "Manual intervention needed" },
        new OutputChange { Message = "Deployment complete", Target = "STDOUT" },
        new TagDatabaseChange { Tag = "v1.0.0" },
        new ExecuteCommandChange { Executable = "echo", Os = "linux,mac", Timeout = "30s", Args = ["hello", "world"] },
        new CustomChange { ClassName = "MyApp.CustomMigration", Params = new Dictionary<string, string> { ["key1"] = "val1", ["key2"] = "val2" } },
        new AddLookupTableChange
        {
            ExistingTableName = "users",
            ExistingColumnName = "country",
            NewTableName = "countries",
            NewColumnName = "name",
            NewColumnDataType = "VARCHAR(64)",
            ConstraintName = "fk_users_country"
        }
    ];

    public static PreconditionSet All20Preconditions() => new()
    {
        OnFail = PreconditionOnFail.MarkRan,
        OnError = PreconditionOnError.Warn,
        OnSqlOutput = PreconditionOnSqlOutput.Test,
        OnFailMessage = "Precondition failed",
        OnErrorMessage = "Precondition errored",
        Preconditions =
        [
            new AndPrecondition
            {
                Preconditions =
                [
                    new DbmsPrecondition { Type = "sqlite" },
                    new RunningAsPrecondition { Username = "sa" }
                ]
            },
            new OrPrecondition
            {
                Preconditions =
                [
                    new ChangeSetExecutedPrecondition { Id = "1", Author = "dev", ChangeLogFile = "base.xml" },
                    new ChangeLogPropertyDefinedPrecondition { Property = "env", Value = "dev" }
                ]
            },
            new NotPrecondition
            {
                Preconditions =
                [
                    new TableExistsPrecondition { CatalogName = "cat", SchemaName = "sch", TableName = "missing" }
                ]
            },
            new ColumnExistsPrecondition { SchemaName = "sch", TableName = "users", ColumnName = "email" },
            new IndexExistsPrecondition { SchemaName = "sch", TableName = "users", IndexName = "idx_email", ColumnNames = "email" },
            new ViewExistsPrecondition { SchemaName = "sch", ViewName = "v_users" },
            new ForeignKeyConstraintExistsPrecondition { SchemaName = "sch", ForeignKeyTableName = "orders", ForeignKeyName = "fk_user" },
            new PrimaryKeyExistsPrecondition { SchemaName = "sch", TableName = "users", PrimaryKeyName = "pk_users" },
            new UniqueConstraintExistsPrecondition { SchemaName = "sch", TableName = "users", ConstraintName = "uq_email", ColumnNames = "email" },
            new SequenceExistsPrecondition { SchemaName = "sch", SequenceName = "seq_orders" },
            new RowCountPrecondition { SchemaName = "sch", TableName = "users", ExpectedRows = 5 },
            new TableIsEmptyPrecondition { SchemaName = "sch", TableName = "audit" },
            new SqlCheckPrecondition { ExpectedResult = "1", Sql = "SELECT COUNT(*) FROM users" },
            new ExpectedQuotingStrategyPrecondition { Strategy = ObjectQuotingStrategy.QuoteAllObjects },
            new CustomPrecondition { ClassName = "MyApp.Check", Params = new Dictionary<string, string> { ["mode"] = "strict" } }
        ]
    };

    public static DatabaseChangeLog FullSampleChangeLog() => new()
    {
        FilePath = "master.changelog",
        LogicalFilePath = "logical/master",
        ObjectQuotingStrategy = ObjectQuotingStrategy.QuoteOnlyReservedWords,
        Context = "dev",
        Labels = "core,v1",
        Properties =
        [
            new PropertyDefinition { Name = "schema", Value = "public", Global = true }
        ],
        Preconditions = All20Preconditions(),
        Includes =
        [
            new IncludeDirective { File = "sub.xml", RelativeToChangelogFile = true, Context = "prod", Labels = "sub", Dbms = "sqlite", LogicalFilePath = "sub-logical", ErrorIfMissing = false }
        ],
        IncludeAlls =
        [
            new IncludeAllDirective { Path = "migrations/", RelativeToChangelogFile = true, EndsWithFilter = ".sql", MinDepth = 0, MaxDepth = 2, ErrorIfMissingOrEmpty = false }
        ],
        ModifySqlRules =
        [
            new ModifySqlRule { Mode = ModifySqlMode.Append, Value = " ENGINE=InnoDB", Dbms = "mysql", ApplyToRollback = true }
        ],
        ChangeSets =
        [
            new ChangeSet
            {
                Id = "full-001",
                Author = "tester",
                LogicalFilePath = "logical/full-001",
                Context = "dev or test",
                Labels = "v1,schema",
                Dbms = "sqlite,postgresql",
                Comment = "Exercises all 57 change types",
                RunAlways = true,
                RunOnChange = true,
                FailOnError = false,
                RunInTransaction = false,
                Ignore = false,
                OnValidationFail = OnValidationFail.MarkRan,
                RunOrder = RunOrder.First,
                ObjectQuotingStrategy = ObjectQuotingStrategy.QuoteAllObjects,
                Created = "2026-01-01",
                RunWith = "sqlplus",
                ValidCheckSums = ["9:abc123", "ANY"],
                Preconditions = All20Preconditions(),
                Changes = All57Changes(),
                Rollbacks =
                [
                    new RollbackDefinition { RawSql = "DROP TABLE users;" }
                ],
                ModifySqlRules =
                [
                    new ModifySqlRule { Mode = ModifySqlMode.Replace, Replace = "FOO", With = "BAR", Context = "dev" }
                ]
            },
            new ChangeSet
            {
                Id = "rb-types",
                Author = "tester",
                Changes = [new DropTableChange { TableName = "tmp" }],
                Rollbacks =
                [
                    new RollbackDefinition { IsExplicitEmpty = true },
                    new RollbackDefinition { ChangeSetId = "full-001", ChangeSetAuthor = "tester", ChangeSetPath = "master" },
                    new RollbackDefinition { Changes = [new CreateTableChange { TableName = "tmp", Columns = [new ColumnConfig { Name = "id", Type = "INT" }] }] }
                ]
            }
        ]
    };
}
