using DotSchema.Core.Abstractions;
using DotSchema.Parsers.Formats;
using DotSchema.Parsers.Json;
using DotSchema.Parsers.Loading;
using DotSchema.Parsers.Resources;
using DotSchema.Parsers.Sql;
using DotSchema.Parsers.Xml;
using DotSchema.Parsers.Yaml;

namespace DotSchema.Parsers;

/// <summary>
/// Composition entry point for DotSchema changelog parsers, loaders, serializers, CSV/properties/flow parsers.
/// </summary>
public static class DotSchemaParsersFactory
{
    public static ParserServices Create(string? baseDirectory = null)
    {
        IResourceAccessor resourceAccessor = !string.IsNullOrWhiteSpace(baseDirectory) && baseDirectory.Contains(',', StringComparison.Ordinal)
            ? new SearchPathResourceAccessor(baseDirectory)
            : new FileSystemResourceAccessor(baseDirectory);
        var propertiesParser = new PropertiesFileParser();
        var csvReader = new Rfc4180CsvReader();
        var flowFileParser = new FlowFileParser();

        var parsers = new IChangeLogParser[]
        {
            new XmlChangeLogParser(),
            new YamlChangeLogParser(),
            new JsonChangeLogParser(),
            new FormattedSqlChangeLogParser()
        };

        var loader = new ChangeLogLoader(parsers, propertiesParser);

        var serializers = new IChangeLogSerializer[]
        {
            new XmlChangeLogSerializer(),
            new YamlChangeLogSerializer(),
            new JsonChangeLogSerializer(),
            new FormattedSqlChangeLogSerializer()
        };

        var serializerRegistry = new ChangeLogSerializerRegistry(serializers);

        return new ParserServices(
            ResourceAccessor: resourceAccessor,
            Parsers: parsers,
            ChangeLogLoader: loader,
            SerializerRegistry: serializerRegistry,
            CsvReader: csvReader,
            PropertiesFileParser: propertiesParser,
            FlowFileParser: flowFileParser);
    }
}
