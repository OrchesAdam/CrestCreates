using CrestCreates.Logging.Options;
using CrestCreates.Logging.Sinks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.MSSqlServer;

namespace CrestCreates.Logging.Extensions;

public static class CrestLoggingHostBuilderExtensions
{
    public static IHostBuilder UseCrestSerilog(this IHostBuilder hostBuilder)
    {
        hostBuilder.ConfigureServices(services =>
        {
            services.AddCrestLoggingHostDefaults();
            services.TryAddSingleton<CrestSqlServerSinkActivation>();
            services.TryAddSingleton<ICrestLoggingReadiness>(
                serviceProvider => serviceProvider.GetRequiredService<CrestSqlServerSinkActivation>());
            services.AddHostedService<CrestSqlServerSinkActivationHostedService>();
        });

        return hostBuilder.UseSerilog((context, services, loggerConfiguration) =>
        {
            var options = services.GetRequiredService<IOptionsMonitor<CrestLoggingOptions>>().CurrentValue;
            ConfigureLogger(
                loggerConfiguration,
                options,
                context.HostingEnvironment.EnvironmentName,
                services.GetRequiredService<CrestSqlServerSinkActivation>(),
                context.HostingEnvironment.ApplicationName);
        });
    }

    internal static LoggerConfiguration ConfigureLogger(
        LoggerConfiguration loggerConfiguration,
        CrestLoggingOptions options,
        string? environmentName = null,
        CrestSqlServerSinkActivation? sqlServerActivation = null,
        string? applicationName = null)
    {
        options.ValidateSinkConfiguration();
        var configuredApplicationName = string.IsNullOrWhiteSpace(options.ApplicationName)
            ? applicationName ?? AppDomain.CurrentDomain.FriendlyName
            : options.ApplicationName;

        loggerConfiguration
            .MinimumLevel.Is(ConvertLogLevel(options.MinimumLevel))
            .Enrich.FromLogContext()
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.WithProperty("Application", configuredApplicationName)
            .Enrich.WithProperty("Environment", environmentName ?? string.Empty);

        foreach (var item in options.Overrides)
        {
            loggerConfiguration.MinimumLevel.Override(item.Key, ConvertLogLevel(item.Value));
        }

        if (options.EnableConsole)
        {
            loggerConfiguration.WriteTo.Console(
                outputTemplate: options.OutputTemplate);
        }

        if (options.EnableFile)
        {
            loggerConfiguration.WriteTo.File(
                path: options.FilePath,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: options.FileSizeLimitBytes,
                retainedFileCountLimit: options.RetainedFileCountLimit,
                outputTemplate: options.OutputTemplate);
        }

        if (options.EnableSeq)
        {
            loggerConfiguration.WriteTo.Seq(
                serverUrl: options.SeqServerUrl!,
                apiKey: options.SeqApiKey);
        }

        if (options.EnableSqlServer)
        {
            if (sqlServerActivation is null)
            {
                throw new InvalidOperationException(
                    $"{CrestLoggingOptions.SectionName}:{nameof(options.EnableSqlServer)} requires the host sink activation service registered by {nameof(UseCrestSerilog)}.");
            }

            var sink = new DeferredSqlServerSink();
            var connectionString = options.SqlServerConnectionString!;
            var sinkOptions = CreateSqlServerSinkOptions(options);
            sqlServerActivation.Attach(sink, () => new LoggerConfiguration()
                .MinimumLevel.Verbose()
                .WriteTo.MSSqlServer(connectionString: connectionString, sinkOptions: sinkOptions)
                .CreateLogger());
            loggerConfiguration.WriteTo.Sink(sink);
        }

        return loggerConfiguration;
    }

    internal static MSSqlServerSinkOptions CreateSqlServerSinkOptions(CrestLoggingOptions options)
    {
        return new MSSqlServerSinkOptions
        {
            TableName = options.SqlServerTableName,
            // DDL runs when the activation service builds the real sink after host
            // validation has passed, never during logger construction.
            AutoCreateSqlTable = true
        };
    }

    internal static LogEventLevel ConvertLogLevel(Microsoft.Extensions.Logging.LogLevel logLevel)
    {
        return logLevel switch
        {
            Microsoft.Extensions.Logging.LogLevel.Trace => LogEventLevel.Verbose,
            Microsoft.Extensions.Logging.LogLevel.Debug => LogEventLevel.Debug,
            Microsoft.Extensions.Logging.LogLevel.Information => LogEventLevel.Information,
            Microsoft.Extensions.Logging.LogLevel.Warning => LogEventLevel.Warning,
            Microsoft.Extensions.Logging.LogLevel.Error => LogEventLevel.Error,
            Microsoft.Extensions.Logging.LogLevel.Critical => LogEventLevel.Fatal,
            _ => LogEventLevel.Information
        };
    }
}
