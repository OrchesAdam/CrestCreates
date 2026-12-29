namespace CrestCreates.Capability.Abstractions;

/// <summary>
/// Capability pipeline composition switches. Ambient context fallback without an execution frame
/// is disabled by default; only non-HTTP fixtures that intentionally run without the authorization
/// kernel may opt in explicitly.
/// </summary>
public sealed class CapabilityPipelineOptions
{
    public bool AllowAmbientContextWithoutExecutionFrame { get; set; }
}
