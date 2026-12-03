using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Shared.Permissions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrestCreates.Application.Tests.Permissions;

public class PermissionCheckerTests
{
    private readonly RecordingDecisionSink _decisionSink = new();
    private readonly StubFrameAccessor _frameAccessor = new();
    private readonly CrestCreates.Authorization.PermissionChecker _permissionChecker;

    public PermissionCheckerTests()
    {
        _permissionChecker = new CrestCreates.Authorization.PermissionChecker(
            _frameAccessor,
            _decisionSink,
            TimeProvider.System,
            NullLogger<CrestCreates.Authorization.PermissionChecker>.Instance);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenFrameIsSuperAdmin_GrantsAndRecordsBypass()
    {
        _frameAccessor.Frame = CreateFrame(isSuperAdmin: true);

        var result = await _permissionChecker.IsGrantedAsync(new PermissionName("Books.Delete"));

        result.Should().BeTrue();
        _decisionSink.Events.Should().ContainSingle()
            .Which.Kind.Should().Be(PermissionDecisionKind.SuperAdminBypass);
        _decisionSink.Events[0].PermissionNames.Should().Equal(new PermissionName("Books.Delete"));
    }

    [Fact]
    public async Task IsGrantedAsync_WhenFramePermissionExists_ReturnsTrueWithoutDecisionEvent()
    {
        _frameAccessor.Frame = CreateFrame(permissions: [new PermissionName("Books.Edit")]);

        var result = await _permissionChecker.IsGrantedAsync(new PermissionName("Books.Edit"));

        result.Should().BeTrue();
        _decisionSink.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task IsGrantedAsync_WhenFrameLacksPermission_ReturnsFalseAndRecordsDenial()
    {
        _frameAccessor.Frame = CreateFrame(permissions: [new PermissionName("Books.Edit")]);

        var result = await _permissionChecker.IsGrantedAsync(new PermissionName("Books.Delete"));

        result.Should().BeFalse();
        _decisionSink.Events.Should().ContainSingle()
            .Which.Kind.Should().Be(PermissionDecisionKind.Denied);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenFrameIsAnonymous_ReturnsFalse()
    {
        _frameAccessor.Frame = ExecutionFrame.Anonymous;

        var result = await _permissionChecker.IsGrantedAsync(new PermissionName("Books.View"));

        result.Should().BeFalse();
        _decisionSink.Events.Should().ContainSingle()
            .Which.Kind.Should().Be(PermissionDecisionKind.Denied);
    }

    [Fact]
    public async Task IsGrantedAsync_WhenNoFrameExists_FailsClosed()
    {
        _frameAccessor.Frame = null;

        var result = await _permissionChecker.IsGrantedAsync(new PermissionName("Books.View"));

        result.Should().BeFalse("a missing admission frame must fail closed");
        _decisionSink.Events.Should().ContainSingle()
            .Which.Kind.Should().Be(PermissionDecisionKind.Denied);
    }

    [Fact]
    public async Task CollectionCheck_ReportsPerPermissionResultsAndDeniedSubset()
    {
        _frameAccessor.Frame = CreateFrame(permissions: [new PermissionName("Books.View")]);
        var permissionNames = new[]
        {
            new PermissionName("Books.View"),
            new PermissionName("Books.Delete"),
            new PermissionName("Books.Edit")
        };

        var result = await _permissionChecker.IsGrantedAsync(permissionNames);

        result.Result[new PermissionName("Books.View")].Should().BeTrue();
        result.Result[new PermissionName("Books.Delete")].Should().BeFalse();
        result.Result[new PermissionName("Books.Edit")].Should().BeFalse();
        result.AllGranted.Should().BeFalse();
        var denial = _decisionSink.Events.Should().ContainSingle().Subject;
        denial.Kind.Should().Be(PermissionDecisionKind.Denied);
        denial.PermissionNames.Should().Equal(
            new PermissionName("Books.Delete"),
            new PermissionName("Books.Edit"));
    }

    [Fact]
    public async Task CollectionCheck_WhenFrameIsSuperAdmin_GrantsAllAndRecordsSingleBypass()
    {
        _frameAccessor.Frame = CreateFrame(isSuperAdmin: true);

        var result = await _permissionChecker.IsGrantedAsync(
            new[] { new PermissionName("Books.View"), new PermissionName("Books.Delete") });

        result.AllGranted.Should().BeTrue();
        _decisionSink.Events.Should().ContainSingle()
            .Which.Kind.Should().Be(PermissionDecisionKind.SuperAdminBypass);
    }

    [Fact]
    public async Task CollectionCheck_WhenFrameIsAnonymous_DeniesAll()
    {
        _frameAccessor.Frame = ExecutionFrame.Anonymous;

        var result = await _permissionChecker.IsGrantedAsync(
            new[] { new PermissionName("Books.View"), new PermissionName("Books.Delete") });

        result.AllProhibited.Should().BeTrue();
    }

    [Fact]
    public async Task CheckAsync_WhenDenied_ThrowsPermissionException()
    {
        _frameAccessor.Frame = CreateFrame();

        var act = () => _permissionChecker.CheckAsync(new PermissionName("Books.Delete"));

        await act.Should().ThrowAsync<CrestPermissionException>();
    }

    [Fact]
    public async Task CheckAsync_WhenGranted_Completes()
    {
        _frameAccessor.Frame = CreateFrame(permissions: [new PermissionName("Books.View")]);

        await _permissionChecker.CheckAsync(new PermissionName("Books.View"));
    }

    [Fact]
    public async Task IsGrantedAsync_WhenDecisionSinkFails_KeepsTheGrantDecision()
    {
        _frameAccessor.Frame = CreateFrame(isSuperAdmin: true);
        _decisionSink.Failure = new InvalidOperationException("audit store unavailable");

        var result = await _permissionChecker.IsGrantedAsync(new PermissionName("Books.Delete"));

        result.Should().BeTrue("decision audit is observability and must not flip a bypass");
    }

    [Fact]
    public async Task DisposingTheFrameScopeClearsAdmissionFromACapturedExecutionContext()
    {
        var accessor = new CrestCreates.Authorization.ExecutionFrameAccessor();
        var releaseChild = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ExecutionFrame?> captured;
        using (accessor.Change(CreateFrame(isSuperAdmin: true)))
        {
            captured = Task.Run(async () =>
            {
                await releaseChild.Task;
                return accessor.Frame;
            });
            using (accessor.Change(ExecutionFrame.Anonymous))
            {
                accessor.Frame.Should().BeSameAs(ExecutionFrame.Anonymous);
            }

            accessor.Frame!.IsSuperAdmin.Should().BeTrue();
        }

        releaseChild.SetResult();
        (await captured).Should().BeNull();
        accessor.Frame.Should().BeNull();
    }

    private static ExecutionFrame CreateFrame(
        bool isSuperAdmin = false,
        PermissionName[]? permissions = null)
        => new(
            isAuthenticated: true,
            isSuperAdmin: isSuperAdmin,
            subjectId: new SubjectId("user-1"),
            tenantId: new TenantId("tenant-1"),
            subjectTenantId: new TenantId("tenant-1"),
            authenticationProvider: null,
            roleNames: Array.Empty<string>(),
            roleIds: Array.Empty<RoleId>(),
            providerRoleKeys: Array.Empty<ProviderRoleKey>(),
            permissions: permissions ?? Array.Empty<PermissionName>());

    private sealed class StubFrameAccessor : IExecutionFrameAccessor
    {
        public ExecutionFrame? Frame { get; set; }

        public IDisposable Change(ExecutionFrame? frame)
        {
            Frame = frame;
            return new NoopDisposable();
        }
    }

    private sealed class RecordingDecisionSink : IPermissionDecisionAuditSink
    {
        public List<PermissionDecisionAuditEvent> Events { get; } = new();

        public Exception? Failure { get; set; }

        public Task RecordAsync(
            PermissionDecisionAuditEvent auditEvent,
            CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
