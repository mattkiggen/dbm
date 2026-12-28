using DotSchema.Core.Abstractions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Yaml;

public sealed class YamlChangeLogParser : IChangeLogParser
{
    private static readonly string[] Extensions = [".yaml", ".yml"];

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".yaml", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".yml", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        var root = AotYamlParser.Parse(content, filePath);
        return ChangeModelMapper.ParseChangeLog(root, filePath, properties);
    }
}
