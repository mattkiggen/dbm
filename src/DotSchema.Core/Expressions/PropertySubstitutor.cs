using System.Text;

namespace DotSchema.Core.Expressions;

/// <summary>
/// Resolves Liquibase <c>${key}</c> changelog properties with layered precedence:
/// CLI &gt; Environment &gt; Defaults file &gt; ChangeLog properties.
/// </summary>
public sealed class PropertySubstitutor
{
    private const int MaxExpansionDepth = 16;

    private readonly Dictionary<string, string> _cliProperties;
    private readonly Dictionary<string, string> _envProperties;
    private readonly Dictionary<string, string> _defaultsProperties;
    private readonly Dictionary<string, string> _changeLogProperties;

    public PropertySubstitutor(
        IReadOnlyDictionary<string, string>? cliProperties = null,
        IReadOnlyDictionary<string, string>? envProperties = null,
        IReadOnlyDictionary<string, string>? defaultsProperties = null,
        IReadOnlyDictionary<string, string>? changeLogProperties = null)
    {
        _cliProperties = CopyDict(cliProperties);
        _envProperties = CopyDict(envProperties);
        _defaultsProperties = CopyDict(defaultsProperties);
        _changeLogProperties = CopyDict(changeLogProperties);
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
        if (overwriteExisting || !_changeLogProperties.ContainsKey(name))
        {
            _changeLogProperties[name] = value;
        }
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
        if (_cliProperties.TryGetValue(name, out value))
        {
            return true;
        }

        if (_envProperties.TryGetValue(name, out value))
        {
            return true;
        }

        if (_defaultsProperties.TryGetValue(name, out value))
        {
            return true;
        }

        if (_changeLogProperties.TryGetValue(name, out value))
        {
            return true;
        }

        value = null;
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
        if (string.IsNullOrEmpty(input) || !input.Contains("${", StringComparison.Ordinal))
        {
            return input;
        }

        return SubstituteInternal(input, 0);
    }

    public string SubstituteRequired(string input) => Substitute(input) ?? string.Empty;

    public PropertySubstitutor CreateChildScope()
    {
        return new PropertySubstitutor(
            _cliProperties,
            _envProperties,
            _defaultsProperties,
            _changeLogProperties);
    }

    private string SubstituteInternal(string input, int depth)
    {
        if (depth >= MaxExpansionDepth || !input.Contains("${", StringComparison.Ordinal))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        var i = 0;
        var changed = false;

        while (i < input.Length)
        {
            if (input[i] == '$' && i + 1 < input.Length && input[i + 1] == '{')
            {
                var closeIdx = input.IndexOf('}', i + 2);
                if (closeIdx > i + 2)
                {
                    var key = input[(i + 2)..closeIdx];
                    if (TryGetValue(key, out var rawValue) && rawValue is not null)
                    {
                        sb.Append(rawValue);
                        changed = true;
                        i = closeIdx + 1;
                        continue;
                    }
                }
            }

            sb.Append(input[i]);
            i++;
        }

        var result = sb.ToString();
        return changed && result.Contains("${", StringComparison.Ordinal)
            ? SubstituteInternal(result, depth + 1)
            : result;
    }

    private static Dictionary<string, string> CopyDict(IReadOnlyDictionary<string, string>? source)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is not null)
        {
            foreach (var kvp in source)
            {
                dict[kvp.Key] = kvp.Value;
            }
        }

        return dict;
    }
}
