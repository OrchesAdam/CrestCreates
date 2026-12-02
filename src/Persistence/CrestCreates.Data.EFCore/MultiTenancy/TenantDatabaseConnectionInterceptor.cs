using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.TenantTarget;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CrestCreates.Data.EFCore.MultiTenancy;

/// <summary>
/// EF Core adapter for the platform verified-connection protocol. All validation logic lives in
/// <see cref="TenantDatabaseConnectionProtocol"/>; this type only forwards interception events.
/// </summary>
public sealed class TenantDatabaseConnectionInterceptor : DbConnectionInterceptor
{
    private readonly TenantDatabaseConnectionProtocol _protocol;

    public TenantDatabaseConnectionInterceptor(TenantDatabaseConnectionProtocol protocol)
    {
        _protocol = protocol;
    }

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        await _protocol.OnOpeningAsync(connection, cancellationToken);
        return result;
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        _protocol.OnOpening(connection);
        return result;
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await _protocol.OnOpenedAsync(connection, cancellationToken);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        _protocol.OnOpened(connection);
    }
}