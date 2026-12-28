using DotSchema.Core.Abstractions;

namespace DotSchema.Engine;

/// <summary>
/// Composition entry point for the DotSchema migration engine service.
/// Replaced by the Wave 2 Engine implementation.
/// </summary>
public static class DotSchemaEngineFactory
{
    public static IDotSchemaService Create(
        ParserServices parsers,
        DialectServices dialects,
        CustomExtensionRegistry? customExtensions = null)
    {
        throw new NotImplementedException("DotSchema.Engine is pending Wave 2 implementation.");
    }
}
