using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Application.Services;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.Domain.Shared.Entities;
using FluentAssertions;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Services;

public class CrestAppServiceBasePermissionTests
{
    [Fact]
    public async Task ExistsAsync_requires_read_permission_before_querying_repository()
    {
        var checker = new RecordingPermissionChecker(allow: false);
        var repository = CreateRepository();
        var service = CreateService(repository, checker);

        var act = () => service.ExistsAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<CrestPermissionException>();
        checker.Checks.Should().Equal("ProbeEntity.Get");
        repository.Verify(candidate => candidate.GetQueryable(), Times.Never);
    }

    [Fact]
    public async Task CountAsync_requires_search_permission_before_querying_repository()
    {
        var checker = new RecordingPermissionChecker(allow: false);
        var repository = CreateRepository();
        var service = CreateService(repository, checker);

        var act = () => service.CountAsync();

        await act.Should().ThrowAsync<CrestPermissionException>();
        checker.Checks.Should().Equal("ProbeEntity.Search");
        repository.Verify(candidate => candidate.GetQueryable(), Times.Never);
    }

    [Fact]
    public async Task ExistsAndCount_use_expected_permissions_when_granted()
    {
        var existing = Guid.NewGuid();
        var checker = new RecordingPermissionChecker(allow: true);
        var repository = CreateRepository(
            new ProbeEntity { Id = existing },
            new ProbeEntity { Id = Guid.NewGuid() });
        var service = CreateService(repository, checker);

        (await service.ExistsAsync(existing)).Should().BeTrue();
        (await service.ExistsAsync(Guid.NewGuid())).Should().BeFalse();
        (await service.CountAsync()).Should().Be(2);
        checker.Checks.Should().Equal("ProbeEntity.Get", "ProbeEntity.Get", "ProbeEntity.Search");
    }

    private static ProbeAppService CreateService(
        Mock<ICrestRepositoryBase<ProbeEntity, Guid>> repository,
        IPermissionChecker checker)
        => new(
            repository.Object,
            Mock.Of<IServiceProvider>(),
            Mock.Of<ICurrentUser>(),
            new PassThroughDataPermissionFilter(),
            checker);

    private static Mock<ICrestRepositoryBase<ProbeEntity, Guid>> CreateRepository(params ProbeEntity[] entities)
    {
        var repository = new Mock<ICrestRepositoryBase<ProbeEntity, Guid>>();
        repository.Setup(candidate => candidate.GetQueryable()).Returns(entities.AsQueryable());
        return repository;
    }

    public sealed class ProbeEntity : IEntity<Guid>
    {
        public Guid Id { get; init; }
    }

    public sealed class ProbeDto
    {
        public Guid Id { get; init; }
    }

    public sealed class ProbeAppService : CrestAppServiceBase<ProbeEntity, Guid, ProbeDto, ProbeDto, ProbeDto>
    {
        public ProbeAppService(
            ICrestRepositoryBase<ProbeEntity, Guid> repository,
            IServiceProvider serviceProvider,
            ICurrentUser currentUser,
            IDataPermissionFilter dataPermissionFilter,
            IPermissionChecker permissionChecker)
            : base(repository, serviceProvider, currentUser, dataPermissionFilter, permissionChecker)
        {
        }

        protected override ProbeEntity MapToEntity(ProbeDto dto) => new() { Id = dto.Id };

        protected override void MapToEntity(ProbeDto dto, ProbeEntity entity)
        {
        }

        protected override ProbeDto MapToDto(ProbeEntity entity) => new() { Id = entity.Id };
    }

    private sealed class PassThroughDataPermissionFilter : IDataPermissionFilter
    {
        public Task<IQueryable<TEntity>> ApplyFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
            => Task.FromResult(query);

        public Task<IQueryable<TEntity>> ApplyTenantFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
            => Task.FromResult(query);

        public Task<IQueryable<TEntity>> ApplyOrganizationFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
            => Task.FromResult(query);
    }

    private sealed class RecordingPermissionChecker(bool allow) : IPermissionChecker
    {
        public List<string> Checks { get; } = new();

        public Task<bool> IsGrantedAsync(PermissionName permissionName) => Task.FromResult(allow);

        public Task<MultiplePermissionGrantResult> IsGrantedAsync(
            IReadOnlyCollection<PermissionName> permissionNames)
            => Task.FromResult(new MultiplePermissionGrantResult(
                permissionNames.ToDictionary(name => name, _ => allow)));

        public Task CheckAsync(PermissionName permissionName)
        {
            Checks.Add(permissionName.Value ?? string.Empty);
            if (!allow)
            {
                throw new CrestPermissionException(permissionName);
            }

            return Task.CompletedTask;
        }
    }
}
