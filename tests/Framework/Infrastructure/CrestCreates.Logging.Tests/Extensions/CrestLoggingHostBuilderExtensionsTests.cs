using CrestCreates.Logging;
using CrestCreates.Logging.Extensions;
using CrestCreates.Logging.Options;
using CrestCreates.Logging.Sinks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog;
using Xunit;

namespace CrestCreates.Logging.Tests.Extensions;

[Collection("Crest Serilog hosts")]
public class CrestLoggingHostBuilderExtensionsTests
{
    [Fact]
    public void Standalone_host_layers_callbacks_over_configuration_and_uses_the_application_name_fallback()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"crest-logging-host-{Guid.NewGuid()}-.txt");
        var builder = new HostBuilder()
            .ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.ApplicationKey] = "Fallback.App",
            }))
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CrestLogging:EnableConsole"] = "false",
                ["CrestLogging:ApplicationName"] = " ",
                ["CrestLogging:MinimumLevel"] = "Error",
                ["CrestLogging:filesizelimitbytes"] = null,
                ["CrestLogging:RETAINEDFILECOUNTLIMIT"] = null,
                ["CrestLogging:FilePath"] = tempFile,
                ["CrestLogging:OutputTemplate"] = "{Application} {Message:lj}{NewLine}",
            }))
            .ConfigureServices(services => services.AddCrestLogging(options => options.MinimumLevel = LogLevel.Warning))
            .UseCrestSerilog();

        using (var host = builder.Build())
        {
            var options = host.Services.GetRequiredService<IOptionsMonitor<CrestLoggingOptions>>().CurrentValue;
            options.FileSizeLimitBytes.Should().BeNull();
            options.RetainedFileCountLimit.Should().BeNull();
            options.MinimumLevel.Should().Be(LogLevel.Warning);
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Crest.Logging.Tests")
                .LogWarning("host fallback emitted");
        }

        ReadLogFile(tempFile).Should().Contain("Fallback.App host fallback emitted");
    }

    [Fact]
    public void ConvertLogLevel_ShouldMapCriticalToFatal()
    {
        var result = CrestLoggingHostBuilderExtensions.ConvertLogLevel(LogLevel.Critical);

        result.Should().Be(Serilog.Events.LogEventLevel.Fatal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Host_logger_uses_final_di_options_and_respects_explicit_binding_order(bool registerHostFirst)
    {
        const string category = "Crest.Logging.Tests.Category";
        var tempFile = Path.Combine(Path.GetTempPath(), $"crest-logging-di-{Guid.NewGuid()}-.txt");
        var builder = new HostBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CrestLogging:EnableFile"] = "false",
            }));
        if (registerHostFirst)
        {
            builder.UseCrestSerilog();
        }

        var finalConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CrestLogging:ApplicationName"] = "From DI",
                ["CrestLogging:MinimumLevel"] = "Error",
                ["CrestLogging:EnableConsole"] = "false",
                ["CrestLogging:EnableSqlServer"] = "true",
                ["CrestLogging:FilePath"] = tempFile,
                ["CrestLogging:Overrides:Microsoft"] = "Error",
            })
            .Build();
        builder.ConfigureServices((context, services) =>
        {
            services.AddSingleton<IConfiguration>(finalConfiguration);
            services.AddCrestLogging(options =>
            {
                options.Overrides[category] = options.ApplicationName is null ? LogLevel.Debug : LogLevel.Error;
            });
            services.AddCrestLogging(context.Configuration);
            services.AddCrestLogging(options => options.MinimumLevel = LogLevel.Warning);
            services.PostConfigure<CrestLoggingOptions>(options =>
            {
                options.EnableSqlServer = false;
                options.OutputTemplate = "{Application} {Message:lj}{NewLine}";
                options.ApplicationName += " + PostConfigure";
            });
            services.AddOptions<CrestLoggingOptions>("other").Configure(options => options.MinimumLevel = LogLevel.Trace);
        });
        if (!registerHostFirst)
        {
            builder.UseCrestSerilog();
        }

        using (var host = builder.Build())
        {
            var monitor = host.Services.GetRequiredService<IOptionsMonitor<CrestLoggingOptions>>();
            var options = monitor.CurrentValue;
            options.ApplicationName.Should().Be("From DI + PostConfigure");
            options.MinimumLevel.Should().Be(LogLevel.Warning);
            options.Overrides[category].Should().Be(LogLevel.Debug);
            options.Overrides["Microsoft"].Should().Be(LogLevel.Error);
            options.Overrides["System"].Should().Be(LogLevel.Warning);
            monitor.Get("other").MinimumLevel.Should().Be(LogLevel.Trace);
            monitor.Get("other").EnableConsole.Should().BeTrue();
            monitor.Get("other").ApplicationName.Should().BeNull();

            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);
            logger.LogDebug("configured override emitted");
        }

        ReadLogFile(tempFile).Should().Contain("From DI + PostConfigure configured override emitted");
    }

    [Fact]
    public void Host_rejects_invalid_file_limits_added_by_post_configure()
    {
        var builder = new HostBuilder().UseCrestSerilog()
            .ConfigureServices(services => services.PostConfigure<CrestLoggingOptions>(options =>
            {
                options.FileSizeLimitBytes = 0;
            }));

        Assert.Throws<InvalidOperationException>(() => builder.Build())
            .Message.Should().Contain("CrestLogging:FileSizeLimitBytes");
    }

    [Fact]
    public void ConfigureLogger_ShouldAllowCategoryOverrideBelowGlobalMinimum()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"crest-logging-override-{Guid.NewGuid()}-.txt");
        var options = new CrestLoggingOptions
        {
            EnableConsole = false,
            EnableFile = true,
            FilePath = tempFile,
            MinimumLevel = LogLevel.Error,
        };
        options.Overrides["CrestCreates.Tests.DebugCategory"] = LogLevel.Debug;

        var logger = CrestLoggingHostBuilderExtensions
            .ConfigureLogger(new LoggerConfiguration(), options, "Test")
            .CreateLogger();

        logger.ForContext("SourceContext", "CrestCreates.Tests.DebugCategory").Debug("category override emitted");
        logger.Dispose();

        ReadLogFile(tempFile).Should().Contain("category override emitted");
    }

    [Fact]
    public void SqlServerSinkOptions_ShouldAutoCreateConfiguredTableToPreventSilentLogLoss()
    {
        var options = new CrestLoggingOptions { SqlServerTableName = "ApplicationLogs" };

        var sinkOptions = CrestLoggingHostBuilderExtensions.CreateSqlServerSinkOptions(options);

        sinkOptions.TableName.Should().Be("ApplicationLogs");
        sinkOptions.AutoCreateSqlTable.Should().BeTrue(
            "a missing pre-created table otherwise causes SQL sink writes to fail without a visible fallback");
        sinkOptions.AutoCreateSqlDatabase.Should().BeFalse(
            "creating the database is separate from ensuring the configured table exists");
    }

    [Fact]
    public void Enabled_sql_server_sink_without_a_connection_string_names_the_configuration_key()
    {
        var options = new CrestLoggingOptions
        {
            EnableConsole = false,
            EnableFile = false,
            EnableSqlServer = true,
        };

        var action = () => CrestLoggingHostBuilderExtensions
            .ConfigureLogger(new LoggerConfiguration(), options, "Test");

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{CrestLoggingOptions.SectionName}:SqlServerConnectionString*required*");
    }

    [Fact]
    public void Enabled_seq_sink_without_a_server_url_names_the_configuration_key()
    {
        var options = new CrestLoggingOptions
        {
            EnableConsole = false,
            EnableFile = false,
            EnableSeq = true,
        };

        var action = () => CrestLoggingHostBuilderExtensions
            .ConfigureLogger(new LoggerConfiguration(), options, "Test");

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{CrestLoggingOptions.SectionName}:SeqServerUrl*required*");
    }

    [Fact]
    public void ConfigureLogger_ShouldWriteToConfiguredFile()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"crest-logging-{Guid.NewGuid()}-.txt");
        var options = new CrestLoggingOptions
        {
            ApplicationName = "Logging.Tests",
            EnableConsole = false,
            EnableFile = true,
            FilePath = tempFile,
            MinimumLevel = LogLevel.Information
        };

        var logger = CrestLoggingHostBuilderExtensions
            .ConfigureLogger(new LoggerConfiguration(), options, "Test")
            .CreateLogger();

        logger.Information("Hello from logging tests");
        logger.Dispose();

        ReadLogFile(tempFile).Should().Contain("Hello from logging tests");
    }

    [Fact]
    public void Sql_sink_readiness_blocks_admission_until_activation_completes()
    {
        var activation = new CrestSqlServerSinkActivation();
        ICrestLoggingReadiness readiness = activation;
        readiness.IsLoggingReady.Should().BeTrue("no attached sink means no gate");

        using var sink = new DeferredSqlServerSink();
        activation.Attach(sink, LoggerConfigurationFactory());
        readiness.IsLoggingReady.Should().BeFalse(
            "an attached but not yet activated sink must withhold request admission");

        activation.Activate();
        readiness.IsLoggingReady.Should().BeTrue();
    }

    [Fact]
    public void Enabled_sql_sink_with_a_malformed_connection_string_names_the_key()
    {
        var options = new CrestLoggingOptions
        {
            EnableConsole = false,
            EnableFile = false,
            EnableSqlServer = true,
            SqlServerConnectionString = "not-a-connection-string",
        };

        var action = () => CrestLoggingHostBuilderExtensions
            .ConfigureLogger(new LoggerConfiguration(), options, "Test");

        action.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{CrestLoggingOptions.SectionName}:SqlServerConnectionString*");
    }

    [Fact]
    public void File_limits_bound_while_disabled_are_validated_after_a_later_enable()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [CrestLoggingOptions.SectionName + ":EnableFile"] = "false",
            [CrestLoggingOptions.SectionName + ":FileSizeLimitBytes"] = "12345",
        }).Build();
        var options = new CrestLoggingOptions();
        options.Read(configuration);
        options.FileSizeLimitBytes.Should().Be(12345,
            "limits must be bound even while file logging is disabled so a later enable keeps them");

        options.EnableFile = true;
        options.FilePath = Path.Combine(Path.GetTempPath(), $"crest-logging-{Guid.NewGuid()}-.txt");
        var validate = options.ValidateSinkConfiguration;

        validate.Should().NotThrow();
    }

    private static Func<Serilog.Core.Logger> LoggerConfigurationFactory()
        => () => new LoggerConfiguration().CreateLogger();

    private static string ReadLogFile(string path)
    {
        var createdFile = Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path).Replace("-.txt", "*.txt"))
            .Single();
        return File.ReadAllText(createdFile);
    }
}
