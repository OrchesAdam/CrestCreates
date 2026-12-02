using CrestCreates.Authorization.Abstractions;

namespace CrestCreates.Authorization;

/// <summary>
/// Async-local frame holder so the frame survives child DI scopes (e.g. requiresNew unit-of-work
/// scopes) within the same request execution. Restores the previous frame on dispose.
/// </summary>
public sealed class ExecutionFrameAccessor : IExecutionFrameAccessor
{
    private readonly AsyncLocal<ExecutionFrame?> _currentFrame = new();

    public ExecutionFrame? Frame => _currentFrame.Value;

    public IDisposable Change(ExecutionFrame? frame)
    {
        var previous = _currentFrame.Value;
        _currentFrame.Value = frame;

        return new FrameRestore(previous, this);
    }

    private sealed class FrameRestore : IDisposable
    {
        private readonly ExecutionFrame? _previous;
        private readonly ExecutionFrameAccessor _accessor;

        public FrameRestore(ExecutionFrame? previous, ExecutionFrameAccessor accessor)
        {
            _previous = previous;
            _accessor = accessor;
        }

        public void Dispose() => _accessor._currentFrame.Value = _previous;
    }
}
