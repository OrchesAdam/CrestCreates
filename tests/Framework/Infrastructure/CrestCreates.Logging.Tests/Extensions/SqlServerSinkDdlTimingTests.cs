using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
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
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace CrestCreates.Logging.Tests.Extensions;

[Collection("Crest Serilog hosts")]
public class SqlServerSinkDdlTimingTests
{
    private sealed class ProbeHostOptions
    {
    }

    private static HostBuilder CreateHost(string sqlConnectionString, bool validHostConfiguration, string tableName)
    {
        var builder = new HostBuilder();
        builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrestLogging:EnableConsole"] = "false",
            ["CrestLogging:EnableFile"] = "false",
            ["CrestLogging:EnableSqlServer"] = "true",
            ["CrestLogging:SqlServerConnectionString"] = sqlConnectionString,
            ["CrestLogging:SqlServerTableName"] = tableName,
        }));
        builder.UseCrestSerilog();
        builder.ConfigureServices(services =>
        {
            var optionsBuilder = services.AddOptions<ProbeHostOptions>();
            if (!validHostConfiguration)
            {
                optionsBuilder.Validate(_ => false, "ProbeHost:RequiredKey is required.");
            }
            optionsBuilder.ValidateOnStart();
        });
        return builder;
    }

    private static string LoopbackConnectionString(int port) =>
        $"Server=tcp:127.0.0.1,{port};Database=crest_logging;User Id=sa;Password=FixtureOnly123!;TrustServerCertificate=True;Connect Timeout=2";

    private static Task<int> StartAcceptCounter(TcpListener listener, out Func<int> readCount)
    {
        var accepted = 0;
        readCount = () => Volatile.Read(ref accepted);
        return Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref accepted);
                }
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            return Volatile.Read(ref accepted);
        });
    }

    [Fact]
    public async Task Enabled_sql_sink_with_invalid_host_configuration_opens_no_sql_connection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptLoop = StartAcceptCounter(listener, out var readAccepted);

        using var host = CreateHost(LoopbackConnectionString(port), validHostConfiguration: false, "Logs").Build();

        readAccepted().Should().Be(0, "logger construction must stay pure configuration binding");
        var activation = host.Services.GetRequiredService<CrestSqlServerSinkActivation>();
        activation.IsActivated.Should().BeFalse();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        exception.Message.Should().Contain("ProbeHost:RequiredKey");
        await Task.Delay(200);
        readAccepted().Should().Be(0,
            "a failed host preflight must never reach the SQL sink DDL, so no table can be created");
        activation.IsActivated.Should().BeFalse();
        listener.Stop();
        await acceptLoop;
    }

    [Fact]
    public async Task Sql_sink_ddl_is_attempted_only_after_host_validation_passes()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptLoop = StartAcceptCounter(listener, out var readAccepted);

        using var host = CreateHost(LoopbackConnectionString(port), validHostConfiguration: true, "Logs").Build();

        readAccepted().Should().Be(0, "logger construction must not open a SQL connection");
        var activation = host.Services.GetRequiredService<CrestSqlServerSinkActivation>();
        activation.IsActivated.Should().BeFalse();

        // The loopback listener is not a real SQL Server, so the deferred DDL fails closed
        // at activation; the point of the control is that the attempt happens only now.
        await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        activation.IsActivated.Should().BeFalse("a connection attempt does not activate the SQL sink");
        listener.Stop();
        (await acceptLoop).Should().BeGreaterThan(0,
            "the SQL connection attempt belongs to the post-validation activation step");
    }

    [Fact]
    public async Task Sql_sink_ddl_waits_for_every_hosted_service_start()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var builder = CreateHost(LoopbackConnectionString(port), validHostConfiguration: true, "Logs");
        builder.ConfigureServices(services => services.AddHostedService<FailingStartService>());
        using var host = builder.Build();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        error.Message.Should().Be("Probe StartAsync failed.");
        listener.Pending().Should().BeFalse();
        host.Services.GetRequiredService<CrestSqlServerSinkActivation>().IsActivated.Should().BeFalse();
    }

    [Fact]
    public void Startup_buffer_keeps_the_first_ten_thousand_events_and_counts_overflow()
    {
        using var sink = new DeferredSqlServerSink();
        using var metrics = ListenForStartupDrops(out var readDrops);
        var baseline = readDrops();
        var activation = new CrestSqlServerSinkActivation();
        var recorded = new RecordingSink();
        var factoryCalls = 0;
        activation.Attach(sink, () =>
        {
            factoryCalls++;
            return new LoggerConfiguration().WriteTo.Sink(recorded).CreateLogger();
        });
        var expected = Enumerable.Range(0, 10_000).Select(i => CreateEvent($"startup event {i}")).ToArray();
        foreach (var logEvent in expected)
        {
            sink.Emit(logEvent);
        }
        sink.Emit(CreateEvent("overflow"));
        sink.Emit(CreateEvent("overflow again"));

        readDrops().Should().Be(baseline + 2);
        activation.IsActivated.Should().BeFalse();
        recorded.Events.Should().BeEmpty();
        activation.Activate();
        activation.Activate();
        activation.IsActivated.Should().BeTrue();
        var live = CreateEvent("live event");
        sink.Emit(live);

        factoryCalls.Should().Be(1);
        recorded.Events.Should().Equal(expected.Append(live));
        sink.Dispose();
        sink.Dispose();
        sink.Emit(CreateEvent("after disposal"));
        activation.IsActivated.Should().BeFalse();
        recorded.DisposalCount.Should().Be(1);
        readDrops().Should().Be(baseline + 2);
    }

    [Fact]
    public void Factory_failure_clears_the_buffer_and_is_rethrown_without_retry()
    {
        using var sink = new DeferredSqlServerSink();
        using var metrics = ListenForStartupDrops(out var readDrops);
        var baseline = readDrops();
        var activation = new CrestSqlServerSinkActivation();
        var failure = new InvalidOperationException("Factory failed.");
        var factoryCalls = 0;
        activation.Attach(sink, () =>
        {
            factoryCalls++;
            throw failure;
        });
        var logEvent = CreateEvent("startup event");
        sink.Emit(logEvent);
        sink.Emit(logEvent);

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(activation.Activate));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(activation.Activate));
        activation.IsActivated.Should().BeFalse();
        factoryCalls.Should().Be(1);
        readDrops().Should().Be(baseline + 2);

        for (var i = 0; i <= 10_000; i++)
        {
            sink.Emit(logEvent);
        }
        sink.Dispose();
        readDrops().Should().Be(baseline + 2);
    }

    [Fact]
    public void Disposing_before_activation_discards_events_and_skips_the_factory()
    {
        using var sink = new DeferredSqlServerSink();
        using var metrics = ListenForStartupDrops(out var readDrops);
        var baseline = readDrops();
        var activation = new CrestSqlServerSinkActivation();
        var factoryCalls = 0;
        activation.Attach(sink, () =>
        {
            factoryCalls++;
            return new LoggerConfiguration().CreateLogger();
        });
        var logEvent = CreateEvent("before disposal");
        sink.Emit(logEvent);
        sink.Dispose();
        for (var i = 0; i <= 10_000; i++)
        {
            sink.Emit(logEvent);
        }

        Assert.Throws<ObjectDisposedException>(activation.Activate);
        activation.IsActivated.Should().BeFalse();
        factoryCalls.Should().Be(0);
        readDrops().Should().Be(baseline + 1);
    }

    [Fact]
    public async Task Disposing_during_activation_releases_the_new_inner_sink_without_draining()
    {
        using var sink = new DeferredSqlServerSink();
        using var metrics = ListenForStartupDrops(out var readDrops);
        var baseline = readDrops();
        var activation = new CrestSqlServerSinkActivation();
        var recorded = new RecordingSink();
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activation.Attach(sink, () =>
        {
            factoryStarted.SetResult();
            releaseFactory.Task.GetAwaiter().GetResult();
            return new LoggerConfiguration().WriteTo.Sink(recorded).CreateLogger();
        });
        var timeout = TimeSpan.FromSeconds(5);
        var activate = Task.Run(activation.Activate);
        try
        {
            await factoryStarted.Task.WaitAsync(timeout);
            await Task.Run(() =>
            {
                sink.Emit(CreateEvent("while factory is running"));
                sink.Dispose();
            }).WaitAsync(timeout);
            activation.IsActivated.Should().BeFalse();
        }
        finally
        {
            releaseFactory.TrySetResult();
        }

        await Assert.ThrowsAsync<ObjectDisposedException>(() => activate.WaitAsync(timeout));
        recorded.Events.Should().BeEmpty();
        recorded.DisposalCount.Should().Be(1);
        activation.IsActivated.Should().BeFalse();
        readDrops().Should().Be(baseline + 1);
    }

    private static LogEvent CreateEvent(string message) => new(
        DateTimeOffset.UtcNow, LogEventLevel.Information, null, new MessageTemplateParser().Parse(message), []);

    private static MeterListener ListenForStartupDrops(out Func<long> readDrops)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "CrestCreates.Logging" && instrument.Name == "crestcreates.logging.sqlserver.startup.dropped")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        var dropped = 0L;
        listener.SetMeasurementEventCallback<long>((_, count, _, _) => dropped = count);
        listener.Start();
        readDrops = () =>
        {
            listener.RecordObservableInstruments();
            return dropped;
        };
        return listener;
    }

    private sealed class RecordingSink : ILogEventSink, IDisposable
    {
        public List<LogEvent> Events { get; } = new();
        public int DisposalCount { get; private set; }

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);

        public void Dispose() => DisposalCount++;
    }

    private sealed class FailingStartService : IHostedService
    {
        public FailingStartService()
        {
        }

        public Task StartAsync(CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("Probe StartAsync failed."));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void Enabled_sql_sink_without_the_host_activation_service_is_rejected_with_the_key()
    {
        var options = new CrestLoggingOptions
        {
            EnableConsole = false,
            EnableFile = false,
            EnableSqlServer = true,
            SqlServerConnectionString = "Server=unused;Database=unused;",
        };

        var action = () => CrestLoggingHostBuilderExtensions.ConfigureLogger(new LoggerConfiguration(), options, "Test");

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("*CrestLogging:EnableSqlServer*UseCrestSerilog*");
    }

    [Fact]
    public void Enabled_sql_sink_attaches_a_buffering_sink_without_activating_it()
    {
        var options = new CrestLoggingOptions
        {
            EnableConsole = false,
            EnableFile = false,
            EnableSqlServer = true,
            SqlServerConnectionString = "Server=unused;Database=unused;",
        };
        var activation = new CrestSqlServerSinkActivation();

        using var logger = CrestLoggingHostBuilderExtensions
            .ConfigureLogger(new LoggerConfiguration(), options, "Test", activation)
            .CreateLogger();
        logger.Information("buffered before activation");

        activation.IsActivated.Should().BeFalse();
    }

    [SqlServerRequiredFact]
    public async Task Enabled_sql_sink_with_invalid_host_configuration_creates_no_table()
    {
        var connectionString = SqlServerRequiredFactAttribute.RequiredConnection();
        var tableName = $"S6Negative_{Guid.NewGuid():N}";
        using var host = CreateHost(connectionString, validHostConfiguration: false, tableName).Build();

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        (await TableExistsAsync(connectionString, tableName)).Should().BeFalse(
            "invalid host configuration must fail before the SQL sink creates its table");
    }

    [SqlServerRequiredFact]
    public async Task Valid_host_creates_the_table_only_at_activation_and_drains_buffered_events()
    {
        var connectionString = SqlServerRequiredFactAttribute.RequiredConnection();
        var tableName = $"S6Positive_{Guid.NewGuid():N}";
        using var host = CreateHost(connectionString, validHostConfiguration: true, tableName).Build();

        (await TableExistsAsync(connectionString, tableName)).Should().BeFalse(
            "logger construction must not create the table");

        var logger = host.Services.GetRequiredService<ILogger<SqlServerSinkDdlTimingTests>>();
        logger.LogInformation("S6 buffered startup event {Marker}", "drain-proof");

        await host.StartAsync();
        try
        {
            (await TableExistsAsync(connectionString, tableName)).Should().BeTrue(
                "the table is created by the post-validation activation step");
            (await WaitForLoggedMarkerAsync(connectionString, tableName, "drain-proof")).Should().BeTrue(
                "events buffered before activation must reach the table");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(string connectionString, string tableName)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = @name";
        command.Parameters.AddWithValue("@name", tableName);
        return (int)await command.ExecuteScalarAsync()! > 0;
    }

    private static async Task<bool> WaitForLoggedMarkerAsync(string connectionString, string tableName, string marker)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            await using var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM dbo.[{tableName}] WHERE Message LIKE @marker";
            command.Parameters.AddWithValue("@marker", $"%{marker}%");
            if ((int)await command.ExecuteScalarAsync()! > 0)
            {
                return true;
            }
            await Task.Delay(500);
        }
        return false;
    }
}

public sealed class SqlServerRequiredFactAttribute : FactAttribute
{
    public const string ConnectionVariable = "CREST_LOGGING_TEST_SQLSERVER_CONNECTION";

    public SqlServerRequiredFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"{ConnectionVariable} is not set (provision SQL Server to run the real DDL controls)";
        }
    }

    public static string RequiredConnection()
    {
        var value = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{ConnectionVariable} is required.");
        }
        return value;
    }
}