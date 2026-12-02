namespace CrestCreates.Logging;

/// <summary>
/// Reports whether the optional SQL log sink finished startup activation. Hosts with the SQL sink
/// enabled use this to withhold request admission until the deferred activation has completed.
/// </summary>
public interface ICrestLoggingReadiness
{
    bool IsLoggingReady { get; }
}
