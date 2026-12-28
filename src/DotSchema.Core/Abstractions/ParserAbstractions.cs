using System.Text;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;

namespace DotSchema.Core.Abstractions;

public interface IResourceAccessor
{
    bool Exists(string path);
    string ReadAllText(string path, Encoding? encoding = null);
    Stream OpenRead(string path);
    IReadOnlyList<string> ListFiles(string directoryPath, bool recursive = true, int? minDepth = null, int? maxDepth = null);
    string ResolveRelativePath(string baseFilePath, string relativePath);
}

public interface IChangeLogParser
{
    IReadOnlyList<string> SupportedExtensions { get; }
    bool CanParse(string filePath);
    DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null);
}

public interface IChangeLogLoader
{
    DatabaseChangeLog Load(
        string rootChangeLogPath,
        IResourceAccessor resourceAccessor,
        PropertySubstitutor? properties = null,
        string? targetDbms = null,
        IEnumerable<string>? runtimeContexts = null,
        string? runtimeLabelFilter = null);
}

public interface IChangeLogSerializer
{
    string Format { get; }
    IReadOnlyList<string> SupportedExtensions { get; }
    string Serialize(DatabaseChangeLog changeLog, IDatabaseDialect? dialect = null);
}

public interface IChangeLogSerializerRegistry
{
    IChangeLogSerializer GetByFormat(string format);
    IChangeLogSerializer GetByFilePath(string filePath);
    bool TryGetByFormat(string format, out IChangeLogSerializer? serializer);
    IReadOnlyList<string> SupportedFormats { get; }
}

public sealed record CsvData(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows);

public interface ICsvReader
{
    CsvData Read(string content, char separator = ',', char quoteChar = '"', string? commentLineStartsWith = "#");
}

public interface IPropertiesFileParser
{
    IReadOnlyDictionary<string, string> Parse(string content);
}

public interface IFlowFileParser
{
    FlowFile Parse(string content, string? filePath = null);
}

public sealed record ParserServices(
    IResourceAccessor ResourceAccessor,
    IReadOnlyList<IChangeLogParser> Parsers,
    IChangeLogLoader ChangeLogLoader,
    IChangeLogSerializerRegistry SerializerRegistry,
    ICsvReader CsvReader,
    IPropertiesFileParser PropertiesFileParser,
    IFlowFileParser FlowFileParser);
