using System;
using System.Data;
using System.Threading.Tasks;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.UnitOfWork;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// PalORM Provider 注册与能力声明契约（Issue #197 P2）：
/// 唯一装配入口、requiresNew/隔离级别的执行前 fail-closed（均无 I/O）。
/// </summary>
public class PalOrmProviderRegistrationTests
{
    private const string ConnectionString = "Host=127.0.0.1;Port=1;Database=never_connected;Username=probe;Password=probe";

    [Fact]
    public void Registration_binds_the_manager_to_the_palorm_provider_without_io()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        using var unitOfWorkScope = manager.BeginScope();

        unitOfWorkScope.IsOwner.Should().BeTrue();
        unitOfWorkScope.UnitOfWork.Should().BeOfType<PalOrmUnitOfWork<PostgreSqlProvider>>(
            "the single binding supplies the default provider and resolves the scoped PalORM unit of work");
    }

    [Fact]
    public void Requires_new_is_rejected_before_any_transaction_starts()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        using var outer = manager.BeginScope();

        var act = () => manager.BeginScope(new UnitOfWorkOptions
        {
            Propagation = UnitOfWorkPropagation.RequiresNew
        });

        act.Should().Throw<NotSupportedException>().WithMessage("*PalORM*requiresNew*");
        manager.Current.Should().NotBeNull("a rejected requiresNew must not disturb the active scope");
    }

    [Fact]
    public void Undeclared_isolation_level_is_rejected_before_any_io()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        var act = () => manager.BeginScope(new UnitOfWorkOptions
        {
            IsolationLevel = IsolationLevel.ReadCommitted
        });

        act.Should().Throw<NotSupportedException>()
            .WithMessage("*PalORM*does not declare support for isolation level*<none declared>*");
    }

    [Fact]
    public void Declared_isolation_levels_are_accepted_at_scope_creation()
    {
        using var provider = BuildProvider(new UnitOfWorkProviderCapabilities
        {
            SupportedIsolationLevels = new[] { IsolationLevel.ReadCommitted }
        });
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();

        using var unitOfWorkScope = manager.BeginScope(new UnitOfWorkOptions
        {
            IsolationLevel = IsolationLevel.ReadCommitted
        });

        unitOfWorkScope.IsOwner.Should().BeTrue();
    }

    [Fact]
    public void Default_capabilities_declare_abandon_semantics_only()
    {
        var capabilities = PalOrmUnitOfWorkServiceCollectionExtensions.CreateDefaultCapabilities();

        capabilities.SupportsTransactions.Should().BeTrue();
        capabilities.SupportedIsolationLevels.Should().BeEmpty(
            "isolation support must be declared per actual provider/driver, never assumed");
        capabilities.PromptTerminationOnAbandon.Should().BeTrue();
        capabilities.DiscardUncommittedOnAbandon.Should().BeTrue();

        // 声明必须能被兑现：工作单元实现 IUnitOfWorkAbandonable。
        using var unitOfWork = new PalOrmUnitOfWork<PostgreSqlProvider>(
            new DbOptions { ConnectionString = ConnectionString },
            new NullDomainEventPublisher());
        ((IUnitOfWork)unitOfWork).Should().BeAssignableTo<IUnitOfWorkAbandonable>();
    }

    private static ServiceProvider BuildProvider(UnitOfWorkProviderCapabilities? capabilities = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher, NullDomainEventPublisher>();
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(
            _ => new DbOptions { ConnectionString = ConnectionString },
            capabilities);
        return services.BuildServiceProvider();
    }

    private sealed class NullDomainEventPublisher : IDomainEventPublisher
    {
        public Task PublishAsync(IDomainEvent domainEvent, System.Threading.CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishAsync<TEvent>(TEvent domainEvent, System.Threading.CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
            => Task.CompletedTask;
    }
}
