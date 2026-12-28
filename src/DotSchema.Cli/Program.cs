using DotSchema.Dialects;
using DotSchema.Engine;
using DotSchema.Parsers;

namespace DotSchema.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var searchPath = ExtractSearchPath(args);
            var parsers = DotSchemaParsersFactory.Create(searchPath);
            var dialects = DotSchemaDialectsFactory.Create();
            var service = DotSchemaEngineFactory.Create(parsers, dialects);
            var app = new CliApp(service, Console.Out, Console.Error, parsers.PropertiesFileParser);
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
}
