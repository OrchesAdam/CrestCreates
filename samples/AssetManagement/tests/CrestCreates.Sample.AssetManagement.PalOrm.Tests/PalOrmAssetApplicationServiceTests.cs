using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.Sample.AssetManagement.Application;
using CrestCreates.Sample.AssetManagement.Contracts.Dtos;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrm.Tests;

/// <summary>
/// S1 回归：既有 <see cref="AssetApplicationService"/> 在 PalORM store（真实 PG、真实工作单元）上
/// 保持与 SqliteAssetStore 相同的应用契约。
/// </summary>
[Collection("palorm-asset-store")]
public class PalOrmAssetApplicationServiceTests(PalOrmAssetStoreDatabase database)
{
    private const string TenantA = "tenant-a";
    private readonly Guid _actor = Guid.Parse("3d2f4aec-8a9b-4b7e-9c1d-0f6a8b7c5d4e");

    [Fact]
    public async Task Application_service_lifecycle_keeps_its_contract_on_the_palorm_store()
    {
        database.SetTenant(TenantA, _actor);
        var organization = Guid.NewGuid();

        AssetResult registered = null!;
        await database.InWorkAsync(async scope =>
        {
            registered = await CreateService(scope).RegisterAsync(
                new RegisterAssetInput
                {
                    AssetTag = "P5-APP-1",
                    Name = "Laptop",
                    Description = "golden chain",
                    Category = "it",
                    OrganizationId = organization,
                    Location = "sh",
                },
                TenantA, _actor.ToString(), CancellationToken.None);
        });
        registered.Id.Should().NotBeEmpty();
        registered.Status.Should().Be("Available");
        registered.OrganizationId.Should().Be(organization);

        await database.InWorkAsync(async scope =>
        {
            var service = CreateService(scope);
            var queried = await service.QueryAsync(
                new AssetQueryInput { Search = "P5-APP-1" }, TenantA, CancellationToken.None);
            queried.Should().ContainSingle(result => result.Id == registered.Id);
            var loaded = await service.GetAsync(registered.Id, TenantA, CancellationToken.None);
            loaded.ConcurrencyStamp.Should().Be(registered.ConcurrencyStamp, "读取不轮换戳");
        });

        AssetResult updated = null!;
        await database.InWorkAsync(async scope =>
        {
            updated = await CreateService(scope).UpdateAsync(
                registered.Id,
                new UpdateAssetInput { Name = "Laptop 2", Description = "golden chain", Category = "it", Location = "bj" },
                TenantA, _actor.ToString(), CancellationToken.None);
        });
        updated.Name.Should().Be("Laptop 2");
        updated.Location.Should().Be("bj");
        updated.ConcurrencyStamp.Should().NotBe(registered.ConcurrencyStamp);

        AssetResult assigned = null!;
        await database.InWorkAsync(async scope =>
        {
            assigned = await CreateService(scope).AssignAsync(
                registered.Id,
                new AssignAssetInput { UserId = "user-9", OrganizationId = organization },
                TenantA, _actor.ToString(), CancellationToken.None);
        });
        assigned.Status.Should().Be("Assigned");
        assigned.AssignedUserId.Should().Be("user-9");
        assigned.ActiveAssignmentId.Should().NotBeNull();

        AssetResult returned = null!;
        await database.InWorkAsync(async scope =>
        {
            returned = await CreateService(scope).ReturnAsync(
                registered.Id, TenantA, _actor.ToString(), CancellationToken.None);
        });
        returned.Status.Should().Be("Available");
        returned.AssignedUserId.Should().BeNull();
        returned.ActiveAssignmentId.Should().BeNull();
    }

    private AssetApplicationService CreateService(IServiceScope scope)
        => new(
            database.Store(scope),
            database.User,
            new PassthroughDataPermissionFilter(),
            new AllowAllPermissionChecker(),
            new NotConfiguredWorkflowStarter());

    private sealed class PassthroughDataPermissionFilter : IDataPermissionFilter
    {
        public Task<IQueryable<TEntity>> ApplyFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
            => Task.FromResult(query);

        public Task<IQueryable<TEntity>> ApplyTenantFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
            => Task.FromResult(query);

        public Task<IQueryable<TEntity>> ApplyOrganizationFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
            => Task.FromResult(query);
    }

    private sealed class AllowAllPermissionChecker : IPermissionChecker
    {
        public Task<bool> IsGrantedAsync(PermissionName permissionName) => Task.FromResult(true);

        public Task<MultiplePermissionGrantResult> IsGrantedAsync(IReadOnlyCollection<PermissionName> permissionNames)
            => Task.FromResult(new MultiplePermissionGrantResult(permissionNames.ToDictionary(name => name, _ => true)));

        public Task CheckAsync(PermissionName permissionName) => Task.CompletedTask;
    }

    private sealed class NotConfiguredWorkflowStarter : IAssetMaintenanceWorkflowStarter
    {
        public Task<AssetMaintenanceWorkflowLease> StartAsync(Guid assetId, string tenantId, string requesterId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The maintenance workflow is not part of this regression.");

        public Task ConfirmStartedAsync(Guid assetId, string tenantId, AssetMaintenanceWorkflowLease lease, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The maintenance workflow is not part of this regression.");

        public Task<AssetMaintenanceWorkflowLease?> TryRecoverStartAsync(Guid assetId, string tenantId, string requesterId, string workflowInstanceId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The maintenance workflow is not part of this regression.");

        public Task AbortAsync(AssetMaintenanceWorkflowLease lease, string reason, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The maintenance workflow is not part of this regression.");
    }
}
