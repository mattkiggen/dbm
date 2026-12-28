using DotSchema.Core.Abstractions;
using DotSchema.Dialects.Dialects;
using DotSchema.Dialects.Drivers;
using DotSchema.Dialects.Introspection;
using DotSchema.Dialects.Rollback;

namespace DotSchema.Dialects;

/// <summary>
/// Composition entry point for DotSchema SQL dialects, database drivers, schema introspectors, and auto-rollback generator.
/// </summary>
public static class DotSchemaDialectsFactory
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
