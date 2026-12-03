namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// Holds the admission frame for the current execution context. The boundary middleware sets it;
/// every downstream authorization decision reads it instead of claims or ambient context.
/// A missing frame is not an implicit allow: consumers must fail closed.
/// </summary>
public interface IExecutionFrameAccessor
{
    ExecutionFrame? Frame { get; }

    IDisposable Change(ExecutionFrame? frame);
}
