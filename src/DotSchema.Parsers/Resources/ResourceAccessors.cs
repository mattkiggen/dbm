using System.Text;
using DotSchema.Core.Abstractions;

namespace DotSchema.Parsers.Resources;

public sealed class FileSystemResourceAccessor : IResourceAccessor
{
    private readonly string _baseDirectory;

    public FileSystemResourceAccessor(string? baseDirectory = null)
    {
        _baseDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(baseDirectory)
            ? Directory.GetCurrentDirectory()
            : baseDirectory);
    }

    public string BaseDirectory => _baseDirectory;

    public bool Exists(string path)
    {
        var fullPath = ResolveFullPath(path);
        return File.Exists(fullPath);
    }

    public string ReadAllText(string path, Encoding? encoding = null)
    {
        var fullPath = ResolveFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Resource not found: '{path}' (resolved to '{fullPath}').", fullPath);
        }

        return encoding is null
            ? File.ReadAllText(fullPath, Encoding.UTF8)
            : File.ReadAllText(fullPath, encoding);
    }

    public Stream OpenRead(string path)
    {
        var fullPath = ResolveFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Resource not found: '{path}' (resolved to '{fullPath}').", fullPath);
        }

        return File.OpenRead(fullPath);
    }

    public IReadOnlyList<string> ListFiles(string directoryPath, bool recursive = true, int? minDepth = null, int? maxDepth = null)
    {
        var fullDir = ResolveFullPath(directoryPath);
        if (!Directory.Exists(fullDir))
        {
            return [];
        }

        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var results = new List<string>();

        foreach (var file in Directory.EnumerateFiles(fullDir, "*", option))
        {
            var relToDir = Path.GetRelativePath(fullDir, file);
            var depth = CountDepth(relToDir);

            if (minDepth.HasValue && depth < minDepth.Value)
            {
                continue;
            }

            if (maxDepth.HasValue && depth > maxDepth.Value)
            {
                continue;
            }

            var normalized = Path.IsPathRooted(directoryPath)
                ? Path.GetFullPath(file)
                : ToForwardSlashes(Path.GetRelativePath(_baseDirectory, file));

            results.Add(normalized);
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }

    public string ResolveRelativePath(string baseFilePath, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return NormalizeLogicalPath(baseFilePath);
        }

        if (Path.IsPathRooted(relativePath))
        {
            return Path.GetFullPath(relativePath);
        }

        var normalizedBase = ToForwardSlashes(baseFilePath);
        var lastSlash = normalizedBase.LastIndexOf('/');
        var baseDir = lastSlash >= 0 ? normalizedBase[..lastSlash] : string.Empty;

        var combined = string.IsNullOrEmpty(baseDir)
            ? relativePath
            : $"{baseDir}/{relativePath}";

        if (Path.IsPathRooted(baseFilePath))
        {
            return Path.GetFullPath(combined);
        }

        return NormalizeRelativeSegments(combined);
    }

    private string ResolveFullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return _baseDirectory;
        }

        var osPath = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(osPath)
            ? Path.GetFullPath(osPath)
            : Path.GetFullPath(Path.Combine(_baseDirectory, osPath));
    }

    internal static int CountDepth(string relativePath)
    {
        var normalized = ToForwardSlashes(relativePath).Trim('/');
        if (normalized.Length == 0)
        {
            return 0;
        }

        var depth = 0;
        foreach (var ch in normalized)
        {
            if (ch == '/')
            {
                depth++;
            }
        }

        return depth;
    }

    internal static string ToForwardSlashes(string path) => path.Replace('\\', '/');

    internal static string NormalizeLogicalPath(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return Path.GetFullPath(path);
        }

        return NormalizeRelativeSegments(path);
    }

    internal static string NormalizeRelativeSegments(string path)
    {
        var parts = ToForwardSlashes(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);

        foreach (var part in parts)
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (stack.Count > 0 && stack[^1] != "..")
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                else
                {
                    stack.Add("..");
                }

                continue;
            }

            stack.Add(part);
        }

        return string.Join('/', stack);
    }
}

public sealed class SearchPathResourceAccessor : IResourceAccessor
{
    private readonly IReadOnlyList<FileSystemResourceAccessor> _accessors;

    public SearchPathResourceAccessor(IEnumerable<string> searchPaths)
    {
        ArgumentNullException.ThrowIfNull(searchPaths);
        var list = new List<FileSystemResourceAccessor>();
        foreach (var raw in searchPaths)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                list.Add(new FileSystemResourceAccessor(raw.Trim()));
            }
        }

        if (list.Count == 0)
        {
            list.Add(new FileSystemResourceAccessor());
        }

        _accessors = list;
    }

    public SearchPathResourceAccessor(string searchPathCsv)
        : this((searchPathCsv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
    }

    public bool Exists(string path)
    {
        foreach (var accessor in _accessors)
        {
            if (accessor.Exists(path))
            {
                return true;
            }
        }

        return false;
    }

    public string ReadAllText(string path, Encoding? encoding = null)
    {
        foreach (var accessor in _accessors)
        {
            if (accessor.Exists(path))
            {
                return accessor.ReadAllText(path, encoding);
            }
        }

        throw new FileNotFoundException($"Resource '{path}' was not found in any configured search path.", path);
    }

    public Stream OpenRead(string path)
    {
        foreach (var accessor in _accessors)
        {
            if (accessor.Exists(path))
            {
                return accessor.OpenRead(path);
            }
        }

        throw new FileNotFoundException($"Resource '{path}' was not found in any configured search path.", path);
    }

    public IReadOnlyList<string> ListFiles(string directoryPath, bool recursive = true, int? minDepth = null, int? maxDepth = null)
    {
        var unique = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var accessor in _accessors)
        {
            foreach (var file in accessor.ListFiles(directoryPath, recursive, minDepth, maxDepth))
            {
                unique.Add(file);
            }
        }

        return unique.ToList();
    }

    public string ResolveRelativePath(string baseFilePath, string relativePath)
    {
        return _accessors[0].ResolveRelativePath(baseFilePath, relativePath);
    }
}

public sealed class CompositeResourceAccessor : IResourceAccessor
{
    private readonly IReadOnlyList<IResourceAccessor> _accessors;

    public CompositeResourceAccessor(params IResourceAccessor[] accessors)
    {
        ArgumentNullException.ThrowIfNull(accessors);
        _accessors = accessors.Where(static a => a is not null).ToArray();
        if (_accessors.Count == 0)
        {
            throw new ArgumentException("At least one resource accessor is required.", nameof(accessors));
        }
    }

    public CompositeResourceAccessor(IEnumerable<IResourceAccessor> accessors)
        : this(accessors?.ToArray() ?? throw new ArgumentNullException(nameof(accessors)))
    {
    }

    public bool Exists(string path)
    {
        foreach (var accessor in _accessors)
        {
            if (accessor.Exists(path))
            {
                return true;
            }
        }

        return false;
    }

    public string ReadAllText(string path, Encoding? encoding = null)
    {
        foreach (var accessor in _accessors)
        {
            if (accessor.Exists(path))
            {
                return accessor.ReadAllText(path, encoding);
            }
        }

        throw new FileNotFoundException($"Resource '{path}' was not found in any resource accessor.", path);
    }

    public Stream OpenRead(string path)
    {
        foreach (var accessor in _accessors)
        {
            if (accessor.Exists(path))
            {
                return accessor.OpenRead(path);
            }
        }

        throw new FileNotFoundException($"Resource '{path}' was not found in any resource accessor.", path);
    }

    public IReadOnlyList<string> ListFiles(string directoryPath, bool recursive = true, int? minDepth = null, int? maxDepth = null)
    {
        var unique = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var accessor in _accessors)
        {
            foreach (var file in accessor.ListFiles(directoryPath, recursive, minDepth, maxDepth))
            {
                unique.Add(file);
            }
        }

        return unique.ToList();
    }

    public string ResolveRelativePath(string baseFilePath, string relativePath)
    {
        return _accessors[0].ResolveRelativePath(baseFilePath, relativePath);
    }
}
