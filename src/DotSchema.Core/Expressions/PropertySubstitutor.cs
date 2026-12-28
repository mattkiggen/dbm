using System.Text;

namespace DotSchema.Core.Expressions;

/// <summary>
/// Resolves Liquibase <c>${key}</c> changelog properties with layered precedence:
/// CLI &gt; Environment &gt; Defaults file &gt; ChangeLog properties.
/// Uses a copy-on-write parent scope chain so <see cref="CreateChildScope"/> is O(1).
/// </summary>
public sealed class PropertySubstitutor
{
    private const int MaxExpansionDepth = 16;

    private readonly PropertySubstitutor? _parent;
    private readonly Dictionary<string, string>? _cliProperties;
    private readonly Dictionary<string, string>? _envProperties;
    private readonly Dictionary<string, string>? _defaultsProperties;
    private Dictionary<string, string>? _changeLogProperties;

    public PropertySubstitutor(
        IReadOnlyDictionary<string, string>? cliProperties = null,
        IReadOnlyDictionary<string, string>? envProperties = null,
        IReadOnlyDictionary<string, string>? defaultsProperties = null,
        IReadOnlyDictionary<string, string>? changeLogProperties = null)
    {
        _cliProperties = CopyDictIfNonEmpty(cliProperties);
        _envProperties = CopyDictIfNonEmpty(envProperties);
        _defaultsProperties = CopyDictIfNonEmpty(defaultsProperties);
        _changeLogProperties = CopyDictIfNonEmpty(changeLogProperties);
    }

    private PropertySubstitutor(PropertySubstitutor parent)
    {
        _parent = parent;
        _cliProperties = parent._cliProperties;
        _envProperties = parent._envProperties;
        _defaultsProperties = parent._defaultsProperties;
    }

    public static PropertySubstitutor CreateWithEnvironment(
        IReadOnlyDictionary<string, string>? cliProperties = null,
        IReadOnlyDictionary<string, string>? defaultsProperties = null,
        IReadOnlyDictionary<string, string>? changeLogProperties = null)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                env[key] = value;
            }
        }

        return new PropertySubstitutor(cliProperties, env, defaultsProperties, changeLogProperties);
    }

    public void SetChangeLogProperty(string name, string value, bool overwriteExisting = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!overwriteExisting && HasChangeLogProperty(name))
        {
            return;
        }

        _changeLogProperties ??= new Dictionary<string, string>(StringComparer.Ordinal);
        _changeLogProperties[name] = value;
    }

    public void SetChangeLogProperties(IReadOnlyDictionary<string, string> properties, bool overwriteExisting = false)
    {
        ArgumentNullException.ThrowIfNull(properties);
        foreach (var kvp in properties)
        {
            SetChangeLogProperty(kvp.Key, kvp.Value, overwriteExisting);
        }
    }

    public bool TryGetValue(string name, out string? value)
    {
        if (_cliProperties is not null && _cliProperties.TryGetValue(name, out value))
        {
            return true;
        }

        if (_envProperties is not null && _envProperties.TryGetValue(name, out value))
        {
            return true;
        }

        if (_defaultsProperties is not null && _defaultsProperties.TryGetValue(name, out value))
        {
            return true;
        }

        for (var scope = this; scope is not null; scope = scope._parent)
        {
            if (scope._changeLogProperties is not null && scope._changeLogProperties.TryGetValue(name, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }

    private bool TryGetValue(ReadOnlySpan<char> name, out string? value)
    {
        if (_cliProperties is not null && _cliProperties.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out value))
        {
            return true;
        }

        if (_envProperties is not null && _envProperties.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out value))
        {
            return true;
        }

        if (_defaultsProperties is not null && _defaultsProperties.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out value))
        {
            return true;
        }

        for (var scope = this; scope is not null; scope = scope._parent)
        {
            if (scope._changeLogProperties is not null &&
                scope._changeLogProperties.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }

    private bool HasChangeLogProperty(string name)
    {
        for (var scope = this; scope is not null; scope = scope._parent)
        {
            if (scope._changeLogProperties is not null && scope._changeLogProperties.ContainsKey(name))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsDefined(string name, string? expectedValue = null)
    {
        if (!TryGetValue(name, out var actual))
        {
            return false;
        }

        if (expectedValue is null)
        {
            return true;
        }

        var resolvedActual = Substitute(actual);
        return string.Equals(resolvedActual, expectedValue, StringComparison.Ordinal);
    }

    public string? Substitute(string? input)
    {
        if (string.IsNullOrEmpty(input) || input.IndexOf("${", StringComparison.Ordinal) < 0)
        {
            return input;
        }

        return SubstituteInternal(input, 0);
    }

    public string SubstituteRequired(string input) => Substitute(input) ?? string.Empty;

    public PropertySubstitutor CreateChildScope() => new(this);

    private string SubstituteInternal(string input, int depth)
    {
        if (depth >= MaxExpansionDepth)
        {
            return input;
        }

        var span = input.AsSpan();
        var firstOpen = span.IndexOf("${", StringComparison.Ordinal);
        if (firstOpen < 0)
        {
            return input;
        }

        StringBuilder? sb = null;
        var pos = 0;
        var openIdx = firstOpen;
        var len = span.Length;

        while (true)
        {
            var searchFrom = openIdx + 2;
            var closeRel = searchFrom < len ? span[searchFrom..].IndexOf('}') : -1;
            if (closeRel > 0)
            {
                var key = span.Slice(searchFrom, closeRel);
                if (TryGetValue(key, out var rawValue) && rawValue is not null)
                {
                    var endIdx = searchFrom + closeRel + 1;
                    if (sb is null && openIdx == 0 && endIdx == len)
                    {
                        return rawValue.IndexOf("${", StringComparison.Ordinal) >= 0
                            ? SubstituteInternal(rawValue, depth + 1)
                            : rawValue;
                    }

                    if (sb is null)
                    {
                        sb = new StringBuilder(len + rawValue.Length);
                        if (openIdx > 0)
                        {
                            sb.Append(span[..openIdx]);
                        }
                    }
                    else if (openIdx > pos)
                    {
                        sb.Append(span.Slice(pos, openIdx - pos));
                    }

                    sb.Append(rawValue);
                    pos = endIdx;
                }
                else
                {
                    sb?.Append(span.Slice(pos, searchFrom - pos));
                    pos = searchFrom;
                }
            }
            else
            {
                sb?.Append(span.Slice(pos, searchFrom - pos));
                pos = searchFrom;
            }

            if (pos >= len)
            {
                break;
            }

            var nextRel = span[pos..].IndexOf("${", StringComparison.Ordinal);
            if (nextRel < 0)
            {
                sb?.Append(span[pos..]);
                break;
            }

            openIdx = pos + nextRel;
        }

        if (sb is null)
        {
            return input;
        }

        var result = sb.ToString();
        return result.IndexOf("${", StringComparison.Ordinal) >= 0
            ? SubstituteInternal(result, depth + 1)
            : result;
    }

    private static Dictionary<string, string>? CopyDictIfNonEmpty(IReadOnlyDictionary<string, string>? source)
    {
        if (source is null || source.Count == 0)
        {
            return null;
        }

        var dict = new Dictionary<string, string>(source.Count, StringComparer.Ordinal);
        foreach (var kvp in source)
        {
            dict[kvp.Key] = kvp.Value;
        }

        return dict;
    }
}
