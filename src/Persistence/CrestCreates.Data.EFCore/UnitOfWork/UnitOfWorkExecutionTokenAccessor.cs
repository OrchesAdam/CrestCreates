using System.Threading;
using CrestCreates.Data.Abstractions;
using CrestCreates.MultiTenancy.Abstract;

namespace CrestCreates.Data.EFCore.UnitOfWork;

internal sealed class UnitOfWorkExecutionTokenAccessor : ICurrentUnitOfWorkExecutionTokenAccessor
{
    public CancellationToken CurrentExecutionToken => UnitOfWorkExecutionContext.CurrentExecutionToken;
}
