using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;

namespace CrestCreates.Logging.Sinks;

/// <summary>
/// Buffers events without any I/O until the host has passed startup validation.
/// The real SQL sink (and its table DDL) is attached only by <see cref="CrestSqlServerSinkActivation"/>,
/// so an invalid host configuration can never create the log table.
/// </summary>
internal sealed class DeferredSqlServerSink : ILogEventSink, IDisposable
{
    private const int BufferLimit = 10_000;
    private static readonly Meter Meter = new("CrestCreates.Logging");
    private static long _startupDroppedCount;

    private readonly object _gate = new();
    private readonly Queue<LogEvent> _buffer = new();
    private Logger? _inner;
    private bool _disposed;
    private bool _reportedOverflow;

    static DeferredSqlServerSink()
    {
        Meter.CreateObservableCounter<long>(
            "crestcreates.logging.sqlserver.startup.dropped",
            () => Interlocked.Read(ref _startupDroppedCount),
            unit: "{event}",
            description: "SQL log events dropped because the startup buffer was full or discarded before activation.");
    }

    public bool IsActivated
    {
        get
        {
            lock (_gate)
            {
                return _inner is not null;
            }
        }
    }

    public void Emit(LogEvent logEvent)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_inner is not null)
            {
                _inner.Write(logEvent);
                return;
            }

            if (_buffer.Count < BufferLimit)
            {
                _buffer.Enqueue(logEvent);
                return;
            }

            Interlocked.Increment(ref _startupDroppedCount);
            if (_reportedOverflow)
            {
                return;
            }

            _reportedOverflow = true;
        }

        SelfLog.WriteLine("CrestLogging:SqlServer sink buffer is full before host activation; startup events are being dropped.");
    }

    // The host activation service calls this at most once. Keep accepting buffered events
    // during factory I/O and transfer ownership only if disposal has not won the race.
    public void Activate(Func<Logger> createLogger)
    {
        Logger? inner = null;
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            inner = createLogger();
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                while (_buffer.TryPeek(out var logEvent))
                {
                    inner.Write(logEvent);
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _buffer.Dequeue();
                }

                _inner = inner;
            }
        }
        catch (Exception activationFailure)
        {
            Dispose();
            try
            {
                inner?.Dispose();
            }
            catch (Exception disposalFailure)
            {
                throw new AggregateException(activationFailure, disposalFailure);
            }

            throw;
        }
    }

    public void Dispose()
    {
        Logger? inner;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Interlocked.Add(ref _startupDroppedCount, _buffer.Count);
            _buffer.Clear();
            inner = _inner;
            _inner = null;
        }

        inner?.Dispose();
    }
}