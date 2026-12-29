using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class SystemSubjectTests
{
    [Fact]
    public async Task System_frame_grants_only_explicit_permissions_and_audits_actor_system()
    {
        var subject = new SystemSubject(
            "erp.job.test",
            [new PermissionName("Books.View")]);
        var frameAccessor = new StubFrameAccessor
        {
            Frame = ExecutionFrame.CreateSystem(subject, TenantId.From("tenant-a"))
        };
        var sink = new RecordingDecisionSink();
        var checker = new PermissionChecker(
            frameAccessor, sink, TimeProvider.System, NullLogger<PermissionChecker>.Instance);

        (await checker.IsGrantedAsync(new PermissionName("Books.View"))).Should().BeTrue();
        (await checker.IsGrantedAsync(new PermissionName("Books.Delete"))).Should().BeFalse();

        frameAccessor.Frame!.IsSuperAdmin.Should().BeFalse();
        frameAccessor.Frame.SubjectId.Should().Be(subject.SubjectId);
        frameAccessor.Frame.TenantId.Should().Be(TenantId.From("tenant-a"));
        sink.Events.Should().Contain(entry =>
            entry.Kind == PermissionDecisionKind.SystemSubjectGranted
            && entry.Actor == "system"
            && entry.ActorServiceId == "erp.job.test"
            && entry.SubjectId == subject.SubjectId
            && entry.TenantId == TenantId.From("tenant-a"));
        sink.Events.Should().Contain(entry =>
            entry.Kind == PermissionDecisionKind.Denied
            && entry.Actor == "system"
            && entry.ActorServiceId == "erp.job.test");
    }

    [Fact]
    public void System_frame_rejects_super_admin_bypass()
    {
        var subject = new SystemSubject("erp.job.test", [new PermissionName("Books.View")]);

        var act = () => new ExecutionFrame(
            isAuthenticated: true,
            isSuperAdmin: true,
            subjectId: subject.SubjectId,
            tenantId: null,
            subjectTenantId: null,
            authenticationProvider: SystemSubject.AuthenticationProviderName,
            roleNames: null,
            roleIds: null,
            providerRoleKeys: null,
            permissions: subject.Permissions,
            systemSubject: subject);

        act.Should().Throw<ArgumentException>()
            .WithMessage("*cannot be a super administrator*");
    }

    [Fact]
    public void System_subject_scope_binds_frame_and_restores_previous_frame()
    {
        var accessor = new ExecutionFrameAccessor();
        var scopeProvider = new SystemSubjectExecutionScope(accessor);
        var subject = new SystemSubject("erp.job.test", [new PermissionName("Books.View")]);

        using (scopeProvider.Begin(subject, "tenant-a"))
        {
            accessor.Frame.Should().NotBeNull();
            accessor.Frame!.IsSystemSubject.Should().BeTrue();
            accessor.Frame.SystemSubject.Should().BeSameAs(subject);
            accessor.Frame.TenantId.Should().Be(TenantId.From("tenant-a"));
        }

        accessor.Frame.Should().BeNull();
    }

    private sealed class StubFrameAccessor : IExecutionFrameAccessor
    {
        public ExecutionFrame? Frame { get; set; }

        public IDisposable Change(ExecutionFrame? frame)
        {
            Frame = frame;
            return new NoopDisposable();
        }

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class RecordingDecisionSink : IPermissionDecisionAuditSink
    {
        public List<PermissionDecisionAuditEvent> Events { get; } = [];

        public Task RecordAsync(
            PermissionDecisionAuditEvent auditEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }
}
