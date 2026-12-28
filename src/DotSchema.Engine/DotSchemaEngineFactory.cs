using DotSchema.Core.Abstractions;

namespace DotSchema.Engine;

/// <summary>
/// Composition entry point for the DotSchema migration engine service.
/// </summary>
public static class DotSchemaEngineFactory
{
    public static IDotSchemaService Create(
        ParserServices parsers,
        DialectServices dialects,
        CustomExtensionRegistry? customExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(parsers);
        ArgumentNullException.ThrowIfNull(dialects);
        return new DotSchemaService(parsers, dialects, customExtensions);
    }
}
