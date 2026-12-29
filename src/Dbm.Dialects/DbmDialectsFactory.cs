using Dbm.Core.Abstractions;
using Dbm.Dialects.Dialects;
using Dbm.Dialects.Drivers;
using Dbm.Dialects.Introspection;
using Dbm.Dialects.Rollback;

namespace Dbm.Dialects;

/// <summary>
/// Composition entry point for Dbm SQL dialects, database drivers, schema introspectors, and auto-rollback generator.
/// </summary>
public static class DbmDialectsFactory
{
    public static DialectServices Create()
    {
        return new DialectServices(
            DialectRegistry: new DatabaseDialectRegistry(),
            DriverRegistry: new DatabaseDriverRegistry(),
            IntrospectorRegistry: new SchemaIntrospectorRegistry(),
            AutoRollbackGenerator: new AutoRollbackGenerator());
    }
}
