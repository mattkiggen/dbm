using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;

namespace DotSchema.Parsers.Loading;

public sealed class ChangeLogSerializerRegistry : IChangeLogSerializerRegistry
{
    private readonly Dictionary<string, IChangeLogSerializer> _byFormat = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IChangeLogSerializer> _byExtension = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _formats = [];

    public ChangeLogSerializerRegistry(IEnumerable<IChangeLogSerializer> serializers)
    {
        ArgumentNullException.ThrowIfNull(serializers);
        foreach (var serializer in serializers)
        {
            _byFormat[serializer.Format] = serializer;
            if (!_formats.Contains(serializer.Format, StringComparer.OrdinalIgnoreCase))
            {
                _formats.Add(serializer.Format);
            }

            foreach (var ext in serializer.SupportedExtensions)
            {
                var normalized = ext.StartsWith('.') ? ext : $".{ext}";
                _byExtension[normalized] = serializer;
            }
        }

        // Common format aliases
        if (_byFormat.TryGetValue("yaml", out var yaml))
        {
            _byFormat.TryAdd("yml", yaml);
        }

        if (_byFormat.TryGetValue("sql", out var sql))
        {
            _byFormat.TryAdd("formattedsql", sql);
            _byFormat.TryAdd("formatted-sql", sql);
        }
    }

    public IReadOnlyList<string> SupportedFormats => _formats;

    public IChangeLogSerializer GetByFormat(string format)
    {
        if (TryGetByFormat(format, out var serializer) && serializer is not null)
        {
            return serializer;
        }

        throw new ConfigurationException($"Unsupported changelog serializer format '{format}'. Supported formats: {string.Join(", ", _formats)}.");
    }

    public IChangeLogSerializer GetByFilePath(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (!string.IsNullOrEmpty(ext) && _byExtension.TryGetValue(ext, out var serializer))
        {
            return serializer;
        }

        throw new ConfigurationException($"No changelog serializer registered for file extension '{ext}' (file: '{filePath}').");
    }

    public bool TryGetByFormat(string format, out IChangeLogSerializer? serializer)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            serializer = null;
            return false;
        }

        return _byFormat.TryGetValue(format.Trim(), out serializer);
    }
}
