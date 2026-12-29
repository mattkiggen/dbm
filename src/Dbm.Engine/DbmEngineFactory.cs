using Dbm.Core.Abstractions;

namespace Dbm.Engine;

/// <summary>
/// Composition entry point for the Dbm migration engine service.
/// </summary>
public static class DbmEngineFactory
{
    public static IDbmService Create(
        ParserServices parsers,
        DialectServices dialects,
        CustomExtensionRegistry? customExtensions = null)
    {
        ArgumentNullException.ThrowIfNull(parsers);
        ArgumentNullException.ThrowIfNull(dialects);
        return new DbmService(parsers, dialects, customExtensions);
    }
}
