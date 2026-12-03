using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Serilog.Core;

namespace CrestCreates.Logging.Sinks;

/// <summary>
/// Owns the SQL sink lifecycle: logger construction only attaches a buffering sink,
/// and the real sink (including its AutoCreateSqlTable DDL) is built in the hosted
/// StartedAsync phase, i.e. after every startup validation has passed.
/// </summary>
internal sealed class CrestSqlServerSinkActivation : ICrestLoggingReadiness
{
    private readonly object _gate = new();
    private volatile DeferredSqlServerSink? _sink;
    private Func<Logger>? _createLogger;
    private bool _started;
    private ExceptionDispatchInfo? _failure;

    public bool IsActivated => _sink?.IsActivated == true;

    // No attached sink means no gate; an attached, not yet activated sink blocks admission.
    public bool IsLoggingReady => _sink is not { } sink || sink.IsActivated;

    public void Attach(DeferredSqlServerSink sink, Func<Logger> createLogger)
    {
        lock (_gate)
        {
            if (_started || _sink is not null)
            {
                throw new InvalidOperationException("CrestLogging:EnableSqlServer requires one sink attached before host startup.");
            }

            _sink = sink;
            _createLogger = createLogger;
        }
    }

    public void Activate()
    {
        lock (_gate)
        {
            _failure?.Throw();
            if (_started)
            {
                return;
            }

            _started = true;
            if (_sink is not { } sink || _createLogger is not { } createLogger)
            {
                return;
            }

            _createLogger = null;
            try
            {
                sink.Activate(createLogger);
            }
            catch (Exception exception)
            {
                // A failed startup can leave SQL side effects. A new host owns any retry.
                _failure = ExceptionDispatchInfo.Capture(exception);
                throw;
            }
        }
    }
}

internal sealed class CrestSqlServerSinkActivationHostedService : IHostedLifecycleService
{
    private readonly CrestSqlServerSinkActivation _activation;

    public CrestSqlServerSinkActivationHostedService(CrestSqlServerSinkActivation activation)
    {
        _activation = activation;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken)
    {
        // StartedAsync runs after options ValidateOnStart and every hosted service StartAsync.
        // A DDL exception propagates out of host startup.
        cancellationToken.ThrowIfCancellationRequested();
        _activation.Activate();
        return Task.CompletedTask;
    }

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}