using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Authorization;

/// <summary>
/// Async-local frame holder so the frame survives child DI scopes (e.g. requiresNew unit-of-work
/// scopes) within the same request execution. Restores the previous frame on dispose.
/// </summary>
public sealed class ExecutionFrameAccessor : IExecutionFrameAccessor
{
    private readonly AsyncLocal<FrameScope?> _current = new();

    public ExecutionFrame? Frame => _current.Value?.Frame;

    public IDisposable Change(ExecutionFrame? frame)
    {
        var scope = new FrameScope(this, _current.Value, frame);
        _current.Value = scope;
        return scope;
    }

    private sealed class FrameScope(
        ExecutionFrameAccessor accessor, FrameScope? previous, ExecutionFrame? frame) : IDisposable
    {
        private ExecutionFrameAccessor? _accessor = accessor;
        private ExecutionFrame? _frame = frame;

        public ExecutionFrame? Frame => Volatile.Read(ref _frame);

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _accessor, null);
            if (owner is null)
            {
                return;
            }

            // Captured execution contexts share this scope. Clearing its frame also ends
            // admission in work that outlives the request.
            Volatile.Write(ref _frame, null);
            if (ReferenceEquals(owner._current.Value, this))
            {
                owner._current.Value = previous;
            }
        }
    }
}
