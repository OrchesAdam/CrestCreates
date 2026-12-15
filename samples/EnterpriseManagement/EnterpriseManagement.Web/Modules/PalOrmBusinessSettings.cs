using Microsoft.Extensions.Configuration;
using Npgsql;

namespace EnterpriseManagement.Web.Modules;

internal static class PalOrmBusinessSettings
{
    public static string ResolveSchema(IConfiguration configuration)
    {
        var schema = configuration["Business:Schema"];
        return string.IsNullOrWhiteSpace(schema) ? "crest_business" : schema.Trim();
    }

    public static string ResolveConnectionString(IConfiguration configuration)
    {
        var configured = configuration["Business:ConnectionString"];
        var baseConnection = string.IsNullOrWhiteSpace(configured)
            ? configuration.GetConnectionString("Default")
            : configured;
        if (string.IsNullOrWhiteSpace(baseConnection))
            throw new InvalidOperationException(
                "Business:ConnectionString or ConnectionStrings:Default is required for the PalORM business module.");
        return new NpgsqlConnectionStringBuilder(baseConnection)
        {
            SearchPath = ResolveSchema(configuration),
            ApplicationName = "crest-business",
            Pooling = false
        }.ConnectionString;
    }

    public static IReadOnlyList<string> ResolveSchemaScriptPaths(string contentRootPath, IConfiguration configuration)
    {
        var configuredFile = configuration["Business:SchemaScriptPath"];
        if (!string.IsNullOrWhiteSpace(configuredFile))
            return [configuredFile];

        var configuredDirectory = configuration["Business:SchemaScriptsDirectory"];
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
            return EnumerateScripts(configuredDirectory);

        var candidateDirectories = new[]
        {
            Path.Combine(contentRootPath, "..", "scripts", "sql"),
            Path.Combine(contentRootPath, "scripts", "sql"),
            Path.Combine(AppContext.BaseDirectory, "scripts", "sql")
        };
        foreach (var candidate in candidateDirectories)
        {
            var fullPath = Path.GetFullPath(candidate);
            if (Directory.Exists(fullPath))
                return EnumerateScripts(fullPath);
        }

        throw new InvalidOperationException(
            "The versioned business DDL scripts were not found. Set Business:SchemaScriptsDirectory "
            + "or publish scripts/sql alongside the application.");
    }

    private static IReadOnlyList<string> EnumerateScripts(string directory)
    {
        var scripts = Directory.GetFiles(directory, "*.sql")
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (scripts.Length == 0)
            throw new InvalidOperationException($"No versioned SQL scripts (*.sql) were found in '{directory}'.");
        return scripts;
    }
}
