using DotSchema.Core.Abstractions;
using DotSchema.Dialects;
using DotSchema.Engine;
using DotSchema.Parsers;

namespace DotSchema.Cli;

public static class Program
{
    public static Task<int> Main(string[] args)
    {
        try
        {
            if (TryHandleFastPath(args, out var exitCode))
            {
                return Task.FromResult(exitCode);
            }

            return RunSlowAsync(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return Task.FromResult(1);
        }
    }

    private static bool TryHandleFastPath(string[] args, out int exitCode)
    {
        if (args.Length == 0)
        {
            Console.Out.Write(CommandCatalog.RenderGlobalHelp(CliApp.Version));
            exitCode = 0;
            return true;
        }

        if (args.Length == 1)
        {
            var arg = args[0];
            if (arg is "-v" or "--version" || arg.Equals(CommandCatalog.Version, StringComparison.OrdinalIgnoreCase))
            {
                Console.Out.WriteLine($"dotschema {CliApp.Version}");
                exitCode = 0;
                return true;
            }

            if (arg is "-h" or "--help" || arg.Equals(CommandCatalog.Help, StringComparison.OrdinalIgnoreCase))
            {
                Console.Out.Write(CommandCatalog.RenderGlobalHelp(CliApp.Version));
                exitCode = 0;
                return true;
            }

            exitCode = 0;
            return false;
        }

        if (args.Length == 2)
        {
            var first = args[0];
            var second = args[1];

            if (!second.StartsWith('-')
                && (first.Equals(CommandCatalog.Help, StringComparison.OrdinalIgnoreCase)
                    || first is "-h" or "--help")
                && CommandCatalog.TryResolve(second, out var helpCmd)
                && helpCmd is not null
                && (first.Equals(CommandCatalog.Help, StringComparison.OrdinalIgnoreCase)
                    || (helpCmd.CanonicalName != CommandCatalog.Help && helpCmd.CanonicalName != CommandCatalog.Version)))
            {
                Console.Out.Write(CommandCatalog.RenderCommandHelp(helpCmd));
                exitCode = 0;
                return true;
            }

            if (!first.StartsWith('-')
                && second is "-h" or "--help"
                && CommandCatalog.TryResolve(first, out var selfCmd)
                && selfCmd is not null
                && selfCmd.CanonicalName != CommandCatalog.Help
                && selfCmd.CanonicalName != CommandCatalog.Version)
            {
                Console.Out.Write(CommandCatalog.RenderCommandHelp(selfCmd));
                exitCode = 0;
                return true;
            }
        }

        exitCode = 0;
        return false;
    }

    private static async Task<int> RunSlowAsync(string[] args)
    {
        try
        {
            ParserServices? parsers = null;
            ParserServices GetParsers() => parsers ??= DotSchemaParsersFactory.Create(ExtractSearchPath(args));

            var lazyPropsParser = new LazyPropertiesFileParser(() => GetParsers().PropertiesFileParser);
            var app = new CliApp(
                serviceFactory: () =>
                {
                    var p = GetParsers();
                    var dialects = DotSchemaDialectsFactory.Create();
                    return DotSchemaEngineFactory.Create(p, dialects);
                },
                Console.Out,
                Console.Error,
                lazyPropsParser);

            return await app.RunAsync(args).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static string? ExtractSearchPath(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--search-path", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--searchPath", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length)
                {
                    return args[i + 1];
                }
            }
            else if (arg.StartsWith("--search-path=", StringComparison.OrdinalIgnoreCase))
            {
                return arg["--search-path=".Length..];
            }
            else if (arg.StartsWith("--searchPath=", StringComparison.OrdinalIgnoreCase))
            {
                return arg["--searchPath=".Length..];
            }
        }

        return Environment.GetEnvironmentVariable("DOTSCHEMA_SEARCH_PATH")
            ?? Environment.GetEnvironmentVariable("LIQUIBASE_SEARCH_PATH");
    }

    private sealed class LazyPropertiesFileParser(Func<IPropertiesFileParser> factory) : IPropertiesFileParser
    {
        private IPropertiesFileParser? _inner;

        public IReadOnlyDictionary<string, string> Parse(string content)
            => (_inner ??= factory()).Parse(content);
    }
}
