using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.MultiTenancy.Abstract;
using FluentAssertions;
using Moq;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class ResourceAclManagerTests
{
    private const string BoundTenantValue = "tenant-1";

    private static readonly TenantId Tenant = new(BoundTenantValue);
    private static readonly ResourceTypeRef DocumentType = new("Documents.Document");
    private static readonly PermissionName View = new("Documents.Document.View");
    private static readonly PermissionName Undefined = new("Undefined.Permission");

    private readonly Mock<IResourceAclRepository> _repositoryMock = new();
    private readonly Mock<ICurrentTenant> _currentTenantMock = new();
    private readonly Mock<IResourceAclAuditSink> _auditSinkMock = new();
    private readonly Mock<ICurrentUser> _currentUserMock = new();
    private readonly ResourceAclManager _manager;

    public ResourceAclManagerTests()
    {
        _currentTenantMock.Setup(tenant => tenant.Id).Returns(BoundTenantValue);
        _currentUserMock.Setup(user => user.Id).Returns("actor-1");
        _manager = new ResourceAclManager(
            _repositoryMock.Object,
            _currentTenantMock.Object,
            PermissionKernelTestDefinitions.Create("Documents.Document.View"),
            _auditSinkMock.Object,
            _currentUserMock.Object,
            TimeProvider.System);
    }

    [Fact]
    public async Task UpsertAsync_WhenPermissionIsNotDefined_RejectsBeforeRepositoryAccess()
    {
        var entry = new ResourceAclRecord(
            Resource("doc-1"), Undefined, SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);

        var action = () => _manager.UpsertAsync(Tenant, entry);

        var exception = await action.Should().ThrowAsync<ResourceAclValidationException>();
        exception.Which.Code.Should().Be(ResourceAclValidationException.PermissionNotDefinedCode);
        _repositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpsertAsync_WhenEntryIsNew_InsertsCanonicalRowAndAudits()
    {
        var entry = new ResourceAclRecord(
            Resource("doc-1"), View, SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);
        _repositoryMock
            .Setup(repository => repository.FindAsync(
                Tenant, entry.Resource, View, entry.Subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ResourceAclEntry?)null);
        _repositoryMock
            .Setup(repository => repository.InsertAsync(It.IsAny<ResourceAclEntry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ResourceAclEntry entity, CancellationToken _) => entity);

        await _manager.UpsertAsync(Tenant, entry);

        _repositoryMock.Verify(
            repository => repository.InsertAsync(
                It.Is<ResourceAclEntry>(row =>
                    row.TenantId == "tenant-1" &&
                    row.ResourceType == "Documents.Document" &&
                    row.ResourceId == "doc-1" &&
                    row.PermissionName == "Documents.Document.View" &&
                    row.SubjectKind == PermissionGrantProviderType.User &&
                    row.SubjectKey == "user-1" &&
                    row.Effect == ResourceAclEffect.Allow),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _auditSinkMock.Verify(
            sink => sink.RecordAsync(
                It.Is<ResourceAclAuditEvent>(auditEvent =>
                    auditEvent.EventType == ResourceAclAuditEventType.Upserted &&
                    auditEvent.TenantId == Tenant &&
                    auditEvent.Resource == entry.Resource &&
                    auditEvent.PermissionName == View &&
                    auditEvent.Effect == ResourceAclEffect.Allow &&
                    auditEvent.AffectedCount == null &&
                    auditEvent.ActorSubjectId == new SubjectId("actor-1")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UpsertAsync_WhenTheSameEffectExists_IsIdempotentWithoutWritesOrAudit()
    {
        var entry = new ResourceAclRecord(
            Resource("doc-1"), View, SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);
        _repositoryMock
            .Setup(repository => repository.FindAsync(
                Tenant, entry.Resource, View, entry.Subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ExistingEntry(ResourceAclEffect.Allow));

        await _manager.UpsertAsync(Tenant, entry);

        _repositoryMock.Verify(
            repository => repository.InsertAsync(It.IsAny<ResourceAclEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _repositoryMock.Verify(
            repository => repository.UpdateAsync(It.IsAny<ResourceAclEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _auditSinkMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpsertAsync_WhenTheEffectChanges_UpdatesTheExistingRowAndAudits()
    {
        var entry = new ResourceAclRecord(
            Resource("doc-1"), View, SubjectRef.ForUser("user-1"), ResourceAclEffect.Deny);
        var existing = ExistingEntry(ResourceAclEffect.Allow);
        _repositoryMock
            .Setup(repository => repository.FindAsync(
                Tenant, entry.Resource, View, entry.Subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _repositoryMock
            .Setup(repository => repository.UpdateAsync(It.IsAny<ResourceAclEntry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ResourceAclEntry entity, CancellationToken _) => entity);

        await _manager.UpsertAsync(Tenant, entry);

        existing.Effect.Should().Be(ResourceAclEffect.Deny);
        _repositoryMock.Verify(
            repository => repository.UpdateAsync(existing, It.IsAny<CancellationToken>()),
            Times.Once);
        _repositoryMock.Verify(
            repository => repository.InsertAsync(It.IsAny<ResourceAclEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _auditSinkMock.Verify(
            sink => sink.RecordAsync(
                It.Is<ResourceAclAuditEvent>(auditEvent =>
                    auditEvent.EventType == ResourceAclAuditEventType.Upserted &&
                    auditEvent.Effect == ResourceAclEffect.Deny),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UpsertAsync_WithAnEmptyTargetTenant_RejectsBeforeRepositoryAccess()
    {
        var entry = new ResourceAclRecord(
            Resource("doc-1"), View, SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);

        var action = () => _manager.UpsertAsync(default, entry);

        var exception = await action.Should().ThrowAsync<ResourceAclValidationException>();
        exception.Which.Code.Should().Be(ResourceAclValidationException.TenantContextRequiredCode);
        _repositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpsertAsync_FromTheHostContext_RejectsEvenForSuperAdmin()
    {
        _currentTenantMock.Setup(tenant => tenant.Id).Returns((string?)null);
        var entry = new ResourceAclRecord(
            Resource("doc-1"), View, SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);

        var action = () => _manager.UpsertAsync(Tenant, entry);

        var exception = await action.Should().ThrowAsync<ResourceAclValidationException>();
        exception.Which.Code.Should().Be(ResourceAclValidationException.TenantContextRequiredCode);
        exception.Which.Message.Should().Contain("host context is rejected");
        _repositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpsertAsync_WhenTheTargetTenantDiffersFromTheBoundTenant_Rejects()
    {
        var entry = new ResourceAclRecord(
            Resource("doc-1"), View, SubjectRef.ForUser("user-1"), ResourceAclEffect.Allow);

        var action = () => _manager.UpsertAsync(new TenantId("tenant-2"), entry);

        var exception = await action.Should().ThrowAsync<ResourceAclValidationException>();
        exception.Which.Code.Should().Be(ResourceAclValidationException.TenantContextRequiredCode);
        _repositoryMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RemoveAsync_WhenTheRowExists_DeletesItAndAuditsRemoved()
    {
        var subject = SubjectRef.ForUser("user-1");
        var existing = ExistingEntry(ResourceAclEffect.Allow, subject);
        _repositoryMock
            .Setup(repository => repository.FindAsync(
                Tenant, Resource("doc-1"), View, subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _repositoryMock
            .Setup(repository => repository.DeleteAsync(existing, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _manager.RemoveAsync(Tenant, Resource("doc-1"), View, subject);

        _repositoryMock.Verify(
            repository => repository.DeleteAsync(existing, It.IsAny<CancellationToken>()),
            Times.Once);
        _auditSinkMock.Verify(
            sink => sink.RecordAsync(
                It.Is<ResourceAclAuditEvent>(auditEvent =>
                    auditEvent.EventType == ResourceAclAuditEventType.Removed &&
                    auditEvent.Effect == ResourceAclEffect.Allow),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RemoveAsync_WhenTheRowIsMissing_DoesNothingAndDoesNotAudit()
    {
        var subject = SubjectRef.ForUser("user-1");
        _repositoryMock
            .Setup(repository => repository.FindAsync(
                Tenant, Resource("doc-1"), View, subject, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ResourceAclEntry?)null);

        await _manager.RemoveAsync(Tenant, Resource("doc-1"), View, subject);

        _repositoryMock.Verify(
            repository => repository.DeleteAsync(It.IsAny<ResourceAclEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _auditSinkMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DeleteForResourceAsync_WhenRowsAreDeleted_AuditsClearedWithTheAffectedCount()
    {
        _repositoryMock
            .Setup(repository => repository.DeleteForResourceAsync(
                Tenant, Resource("doc-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(3);

        var deleted = await _manager.DeleteForResourceAsync(Tenant, Resource("doc-1"));

        deleted.Should().Be(3);
        _auditSinkMock.Verify(
            sink => sink.RecordAsync(
                It.Is<ResourceAclAuditEvent>(auditEvent =>
                    auditEvent.EventType == ResourceAclAuditEventType.Cleared &&
                    auditEvent.Resource == Resource("doc-1") &&
                    auditEvent.PermissionName == null &&
                    auditEvent.Subject == null &&
                    auditEvent.AffectedCount == 3),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DeleteForResourceAsync_WhenNothingWasDeleted_DoesNotAudit()
    {
        _repositoryMock
            .Setup(repository => repository.DeleteForResourceAsync(
                Tenant, Resource("doc-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        var deleted = await _manager.DeleteForResourceAsync(Tenant, Resource("doc-1"));

        deleted.Should().Be(0);
        _auditSinkMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetForResourceAsync_MapsVisibleRowsToTypedRecords()
    {
        _repositoryMock
            .Setup(repository => repository.GetListByResourceAsync(
                Tenant, Resource("doc-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ResourceAclEntry>
            {
                ExistingEntry(ResourceAclEffect.Allow, SubjectRef.ForUser("user-1")),
                ExistingEntry(ResourceAclEffect.Allow, SubjectRef.ForRole(new RoleId(Guid.NewGuid())))
            });

        var records = await _manager.GetForResourceAsync(Tenant, Resource("doc-1"));

        records.Should().HaveCount(2);
        records[0].Resource.Should().Be(Resource("doc-1"));
        records[0].PermissionName.Should().Be(View);
        records[0].Subject.Kind.Should().Be(PermissionGrantProviderType.User);
        records[1].Subject.Kind.Should().Be(PermissionGrantProviderType.Role);
    }

    [Fact]
    public void Deny_ForANonUserSubject_IsRejectedAtConstruction()
    {
        var resource = Resource("doc-1");
        var role = SubjectRef.ForRole(new RoleId(Guid.NewGuid()));

        var record = () => new ResourceAclRecord(resource, View, role, ResourceAclEffect.Deny);
        var entity = () => new ResourceAclEntry(
            Guid.NewGuid(), Tenant, resource, View, role, ResourceAclEffect.Deny);

        record.Should().Throw<ArgumentException>().WithMessage("*user subjects*");
        entity.Should().Throw<ArgumentException>().WithMessage("*user subjects*");
    }

    private static ResourceRef Resource(string id) => new(DocumentType, ResourceId.FromCanonical(id));

    private static ResourceAclEntry ExistingEntry(
        ResourceAclEffect effect,
        SubjectRef? subject = null)
        => new(
            Guid.NewGuid(),
            Tenant,
            Resource("doc-1"),
            View,
            subject ?? SubjectRef.ForUser("user-1"),
            effect);
}
