using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.MultiTenancy;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.MultiTenancy.Middleware;
using CrestCreates.MultiTenancy.Providers;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SaaSHelpdesk.EntityFrameworkCore;
using SaaSHelpdesk.EntityFrameworkCore.Modules;
using Xunit;

namespace SaaSHelpdesk.Tests;

public class SharedDatabaseTenantIsolationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tenant_without_an_isolated_connection_is_rejected_before_data_access(bool useExplicitSharedConnection)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Host=localhost;Database=helpdesk;Username=test;SearchPath=host",
            })
            .Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddScoped<DataFilterState>();
        services.AddScoped<IDomainEventPublisher, NoOpDomainEventPublisher>();
        new EntityFrameworkCoreModule().OnConfigureServices(services);
        services.AddMultiTenancy();
        services.AddTenantResolvers(TenantResolutionStrategy.Header);
        services.AddSingleton<ICurrentTenant, CurrentTenant>();
        services.AddSingleton<ITenantProvider, RepositoryTenantProvider>();

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        currentTenant.Change(new TenantInfo(
            Guid.NewGuid().ToString(),
            "shared-tenant",
            useExplicitSharedConnection ? "Database=helpdesk;Host=LOCALHOST;Username=test;SearchPath=host" : null));

        var action = async () =>
        {
            _ = scope.ServiceProvider.GetRequiredService<ICrestRepositoryBase<SaaSHelpdesk.Domain.Entities.Ticket, Guid>>();
            await Task.CompletedTask;
        };
        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage(useExplicitSharedConnection ? "*cannot use the host database target*" : "*isolated database connection*");
    }

    [Fact]
    public async Task Two_non_host_tenants_cannot_share_the_same_database_target()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "",
                ["SeedIdentity:TenantId"] = "host",
            })
            .Build();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var store = new HelpdeskTenantDatabaseStore(new[]
        {
            new TenantDatabaseTarget(firstId, "tenant-one",
                "Host=LOCALHOST;Database=tenant-shared;Username=test;SearchPath=tenant",
                "localhost|5432|tenant-shared|tenant", true),
            new TenantDatabaseTarget(secondId, "tenant-two",
                "Host=localhost;Database=tenant-shared;Username=other;SearchPath=\"tenant\"",
                "localhost|5432|tenant-shared|tenant", true),
        });
        var service = new TenantDatabaseIsolationService(store, configuration);

        var action = async () => await service.ValidateAsync();
        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*shares a database target with tenant*isolated tenant databases are required*");
    }

    [Fact]
    public async Task Tenant_manager_rejects_a_missing_schema_before_persisting_an_update()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Host=localhost;Database=helpdesk;Username=test;SearchPath=host",
                ["SeedIdentity:TenantId"] = "host",
            })
            .Build();
        var tenantId = Guid.NewGuid();
        var tenant = new Tenant(tenantId, "tenant-one");
        var repository = new Mock<ITenantRepository>();
        repository.Setup(value => value.FindByNameAsync("tenant-one", It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        var store = new HelpdeskTenantDatabaseStore(new[]
        {
            new TenantDatabaseTarget(Guid.NewGuid(), "tenant-two",
                "Host=localhost;Database=tenant-shared;Username=test", "localhost|5432|tenant-shared|public", false),
        });
        var manager = new HelpdeskTenantManager(
            new TenantManager(repository.Object, NullLogger<TenantManager>.Instance),
            repository.Object,
            store,
            configuration);

        var action = async () => await manager.UpdateAsync("tenant-one", null,
            "Host=localhost;Database=tenant-shared;Username=other");

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*exactly one PostgreSQL schema*");
        repository.Verify(value => value.UpdateAsync(It.IsAny<Tenant>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Missing_connections_do_not_falsely_conflict_during_startup_validation()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
            })
            .Build();
        var store = new HelpdeskTenantDatabaseStore(new[]
        {
            new TenantDatabaseTarget(Guid.NewGuid(), "tenant-one", null, string.Empty, false),
            new TenantDatabaseTarget(Guid.NewGuid(), "tenant-two", null, string.Empty, false),
        });
        var service = new TenantDatabaseIsolationService(store, configuration);

        var action = async () => await service.ValidateAsync();
        await action.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Ambiguous_multi_schema_targets_are_rejected_before_persisting_an_update()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Host=localhost;Database=helpdesk;Username=test;SearchPath=host",
            })
            .Build();
        var tenant = new Tenant(Guid.NewGuid(), "tenant-one");
        var repository = new Mock<ITenantRepository>();
        repository.Setup(value => value.FindByNameAsync("tenant-one", It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        var manager = new HelpdeskTenantManager(
            new TenantManager(repository.Object, NullLogger<TenantManager>.Instance),
            repository.Object,
            new HelpdeskTenantDatabaseStore(Array.Empty<TenantDatabaseTarget>()),
            configuration);

        var action = async () => await manager.UpdateAsync("tenant-one", null,
            "Host=localhost;Database=tenant-one;Username=test;SearchPath=tenant,public");

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("*exactly one PostgreSQL schema*");
        repository.Verify(value => value.UpdateAsync(It.IsAny<Tenant>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class HelpdeskTenantDatabaseStore(IReadOnlyList<TenantDatabaseTarget> targets)
        : ITenantDatabaseStore
    {
        public Task<IReadOnlyList<TenantDatabaseTarget>> GetActiveTargetsAsync(
            CancellationToken cancellationToken = default) => Task.FromResult(targets);

        public Task<IReadOnlyList<TenantDatabaseTarget>> GetTargetsAsync(
            CancellationToken cancellationToken = default) => Task.FromResult(targets);

        public Task<TenantDatabaseTarget?> GetTargetAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(targets.FirstOrDefault(target => target.TenantId == tenantId));

        public Task<string> ReserveAsync(
            Guid tenantId,
            string connectionString,
            CancellationToken cancellationToken = default) => Task.FromResult(DatabaseTargetKey.Create(connectionString));
    }

    private sealed class NoOpDomainEventPublisher : IDomainEventPublisher
    {
        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => Task.CompletedTask;
    }
}
