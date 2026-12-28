using DotSchema.Core.Abstractions;

namespace DotSchema.Dialects;

/// <summary>
/// Composition entry point for DotSchema SQL dialects, database drivers, schema introspectors, and auto-rollback generator.
/// Replaced by the Wave 2 Dialects implementation.
/// </summary>
public static class DotSchemaDialectsFactory
{
    public static DialectServices Create()
    {
        throw new NotImplementedException("DotSchema.Dialects is pending Wave 2 implementation.");
    }
}
