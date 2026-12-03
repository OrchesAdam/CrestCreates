using System.Threading;

namespace CrestCreates.MultiTenancy.Abstract;

/// <summary>
/// Exposes the caller-visible unit-of-work execution token without making the tenancy abstractions
/// depend on a persistence provider.
/// </summary>
public interface ICurrentUnitOfWorkExecutionTokenAccessor
{
    CancellationToken CurrentExecutionToken { get; }
}
