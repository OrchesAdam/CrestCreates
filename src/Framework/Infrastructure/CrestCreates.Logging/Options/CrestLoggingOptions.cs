using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CrestCreates.Logging.Options;

public class CrestLoggingOptions
{
    public const string SectionName = "CrestLogging";

    public string? ApplicationName { get; set; }

    public LogLevel MinimumLevel { get; set; } = LogLevel.Information;

    public Dictionary<string, LogLevel> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft"] = LogLevel.Warning,
        ["Microsoft.AspNetCore"] = LogLevel.Warning,
        ["System"] = LogLevel.Warning
    };

    public bool EnableConsole { get; set; } = true;

    public bool EnableFile { get; set; } = true;

    public string FilePath { get; set; } = "logs/log-.txt";

    public long? FileSizeLimitBytes { get; set; } = 10 * 1024 * 1024;

    public int? RetainedFileCountLimit { get; set; } = 7;

    public bool EnableSeq { get; set; }

    public string? SeqServerUrl { get; set; }

    public string? SeqApiKey { get; set; }

    /// <summary>
    /// Enables the SQL Server sink. The sink's table is created only after host startup
    /// validation has passed, so the connection requires the corresponding DDL permission
    /// at activation time, not during logger construction.
    /// </summary>
    public bool EnableSqlServer { get; set; }

    public string? SqlServerConnectionString { get; set; }

    public string SqlServerTableName { get; set; } = "Logs";

    public string OutputTemplate { get; set; } =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj} {Properties:j}{NewLine}{Exception}";

    private readonly List<string> _invalidFileLimitKeys = new();

    private void TryReadFileLimits(IConfigurationSection section)
    {
        try
        {
            FileSizeLimitBytes = ReadNullableLong(section, nameof(FileSizeLimitBytes), FileSizeLimitBytes);
        }
        catch (InvalidOperationException)
        {
            _invalidFileLimitKeys.Add(nameof(FileSizeLimitBytes));
        }

        try
        {
            RetainedFileCountLimit = ReadNullableInt(section, nameof(RetainedFileCountLimit), RetainedFileCountLimit);
        }
        catch (InvalidOperationException)
        {
            _invalidFileLimitKeys.Add(nameof(RetainedFileCountLimit));
        }
    }

    public void Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        ApplicationName = section[nameof(ApplicationName)] ?? ApplicationName;
        MinimumLevel = ReadLogLevel(section, nameof(MinimumLevel), MinimumLevel);
        EnableConsole = ReadBool(section, nameof(EnableConsole), EnableConsole);
        EnableFile = ReadBool(section, nameof(EnableFile), EnableFile);
        FilePath = section[nameof(FilePath)] ?? FilePath;
        EnableSeq = ReadBool(section, nameof(EnableSeq), EnableSeq);
        SeqServerUrl = section[nameof(SeqServerUrl)] ?? SeqServerUrl;
        SeqApiKey = section[nameof(SeqApiKey)] ?? SeqApiKey;
        EnableSqlServer = ReadBool(section, nameof(EnableSqlServer), EnableSqlServer);
        SqlServerConnectionString = section[nameof(SqlServerConnectionString)] ?? SqlServerConnectionString;
        SqlServerTableName = section[nameof(SqlServerTableName)] ?? SqlServerTableName;
        OutputTemplate = section[nameof(OutputTemplate)] ?? OutputTemplate;

        // Limits are always read so a PostConfigure that enables file logging still sees the
        // configured values. Range and parse validation is deferred to ValidateSinkConfiguration,
        // which runs against the final enable flag.
        _invalidFileLimitKeys.Clear();
        TryReadFileLimits(section);

        var overridesSection = section.GetSection(nameof(Overrides));
        foreach (var child in overridesSection.GetChildren())
        {
            Overrides[child.Key] = ReadLogLevel(overridesSection, child.Key, Overrides.GetValueOrDefault(child.Key));
        }
    }

    /// <summary>
    /// An explicitly enabled sink must carry its own required settings; silently skipping it would
    /// drop logs that the operator asked for. Called before any sink is attached to the logger.
    /// </summary>
    public void ValidateSinkConfiguration()
    {
        if (EnableFile)
        {
            if (_invalidFileLimitKeys.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{SectionName}:{_invalidFileLimitKeys[0]} contains an invalid value.");
            }

            if (string.IsNullOrWhiteSpace(FilePath))
            {
                throw new InvalidOperationException(
                    $"{SectionName}:{nameof(FilePath)} is required when {nameof(EnableFile)} is enabled.");
            }

            ValidateFileLimits();
        }

        if (EnableSeq && (!Uri.TryCreate(SeqServerUrl, UriKind.Absolute, out var seqUri) ||
                          (seqUri.Scheme != Uri.UriSchemeHttp && seqUri.Scheme != Uri.UriSchemeHttps)))
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(SeqServerUrl)} is required and must be an absolute HTTP(S) URI when {nameof(EnableSeq)} is enabled.");
        }

        if (!EnableSqlServer)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SqlServerConnectionString))
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(SqlServerConnectionString)} is required when {nameof(EnableSqlServer)} is enabled.");
        }

        try
        {
            _ = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(SqlServerConnectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(SqlServerConnectionString)} is not a valid SQL Server connection string.");
        }

        if (string.IsNullOrWhiteSpace(SqlServerTableName))
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(SqlServerTableName)} is required when {nameof(EnableSqlServer)} is enabled.");
        }
    }

    private void ValidateFileLimits()
    {
        if (FileSizeLimitBytes is <= 0)
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(FileSizeLimitBytes)} must be positive when file logging is enabled.");
        }

        if (RetainedFileCountLimit is <= 0)
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(RetainedFileCountLimit)} must be positive when file logging is enabled.");
        }
    }

    private static bool ReadBool(IConfigurationSection section, string key, bool defaultValue)
    {
        var value = section[key];
        if (value is null)
        {
            return defaultValue;
        }

        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"{section.Path}:{key} contains an invalid value.");
    }

    private static int? ReadNullableInt(IConfigurationSection section, string key, int? defaultValue)
    {
        var explicitValue = section.GetChildren()
            .Any(child => child.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (!explicitValue)
        {
            return defaultValue;
        }

        var value = section[key];
        if (value is null)
        {
            return null;
        }

        return int.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"{section.Path}:{key} contains an invalid value.");
    }

    private static long? ReadNullableLong(IConfigurationSection section, string key, long? defaultValue)
    {
        var explicitValue = section.GetChildren()
            .Any(child => child.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (!explicitValue)
        {
            return defaultValue;
        }

        var value = section[key];
        if (value is null)
        {
            return null;
        }

        return long.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"{section.Path}:{key} contains an invalid value.");
    }

    private static LogLevel ReadLogLevel(IConfigurationSection section, string key, LogLevel defaultValue)
    {
        var value = section[key];
        if (value is null)
        {
            return defaultValue;
        }

        return Enum.TryParse<LogLevel>(value, ignoreCase: true, out var parsed) &&
               Enum.IsDefined(parsed) && parsed != LogLevel.None
            ? parsed
            : throw new InvalidOperationException($"{section.Path}:{key} contains an invalid value.");
    }
}
