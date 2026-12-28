using DotSchema.Core.Abstractions;

namespace DotSchema.Parsers;

/// <summary>
/// Composition entry point for DotSchema changelog parsers, loaders, serializers, CSV/properties/flow parsers.
/// Replaced by the Wave 2 Parsers implementation.
/// </summary>
public static class DotSchemaParsersFactory
{
    public static ParserServices Create(string? baseDirectory = null)
    {
        throw new NotImplementedException("DotSchema.Parsers is pending Wave 2 implementation.");
    }
}
