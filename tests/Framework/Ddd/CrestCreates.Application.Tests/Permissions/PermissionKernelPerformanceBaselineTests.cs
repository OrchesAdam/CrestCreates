using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Claims;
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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace CrestCreates.Application.Tests.Permissions;

/// <summary>
/// B2/B3 性能基线（spec §11/§12）：单请求准入路径（有效权限集解析：进程缓存命中/目录评估，
/// 随后帧内集合判断）与撤销失效延迟。以真实 PermissionGrantManager → PermissionGrantStore
/// 组合解析、真实帧化 PermissionChecker 判断，仅叶子（仓储/主体访问）由测试实现替代；
/// 角色名 → RoleId 的仓储解析开销不在本基线内（B3 帧承载 RoleId）。预算取宽松上限以
/// 拦截数量级回归，实测值随环境记录于规格 §16。
/// </summary>
[Trait("Category", "Performance")]
public class PermissionKernelPerformanceBaselineTests
{
    private const int WarmIterations = 2000;
    private const int ColdIterations = 300;
    private const int RevocationIterations = 200;

    private static readonly TimeSpan WarmMeanBudget = TimeSpan.FromMicroseconds(250);
    private static readonly TimeSpan ColdMeanBudget = TimeSpan.FromMilliseconds(2);
    private static readonly TimeSpan RevocationNextCheckBudget = TimeSpan.FromMilliseconds(5);

    private readonly ITestOutputHelper _output;

    public PermissionKernelPerformanceBaselineTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Cached_check_hit_path_stays_within_the_b2_baseline_budget()
    {
        var harness = new KernelHarness();
        await harness.CheckBooksViewAsync(expectGranted: true);

        var readsBefore = harness.DirectoryReads;
        var elapsed = await harness.MeasureChecksAsync(
            WarmIterations,
            invalidateEachIteration: false,
            expectGranted: true);
        var mean = elapsed / WarmIterations;
        _output.WriteLine(
            "warm-check: {0:F1} µs/check over {1} checks (budget {2:F0} µs)",
            mean.TotalMicroseconds, WarmIterations, WarmMeanBudget.TotalMicroseconds);

        mean.Should().BeLessThan(
            WarmMeanBudget,
            $"cached check mean {mean.TotalMicroseconds:F1} µs over {WarmIterations} checks (budget {WarmMeanBudget.TotalMicroseconds:F0} µs)");
        (harness.DirectoryReads - readsBefore).Should().Be(0,
            "a cache hit must not read the directory store");
    }

    [Fact]
    public async Task Cold_directory_evaluation_path_stays_within_the_b2_baseline_budget()
    {
        var harness = new KernelHarness();
        await harness.CheckBooksViewAsync(expectGranted: true);

        var readsBefore = harness.DirectoryReads;
        var elapsed = await harness.MeasureChecksAsync(
            ColdIterations,
            invalidateEachIteration: true,
            expectGranted: true);
        var mean = elapsed / ColdIterations;
        _output.WriteLine(
            "cold-evaluation: {0:F1} µs/check over {1} checks (budget {2:F0} µs)",
            mean.TotalMicroseconds, ColdIterations, ColdMeanBudget.TotalMicroseconds);

        mean.Should().BeLessThan(
            ColdMeanBudget,
            $"cold evaluation mean {mean.TotalMicroseconds:F1} µs over {ColdIterations} checks (budget {ColdMeanBudget.TotalMicroseconds:F0} µs)");
        (harness.DirectoryReads - readsBefore).Should().Be(ColdIterations * 2,
            "each cold evaluation reads the user subject and the resolved role subject");
    }

    [Fact]
    public async Task Revocation_is_visible_on_the_next_check_within_the_b2_baseline_budget()
    {
        var harness = new KernelHarness();
        var permissionName = new PermissionName("HumanTask.Complete");
        var grant = harness.TenantGrant(permissionName);

        var nextCheckTimes = new List<TimeSpan>(RevocationIterations);
        for (var iteration = 0; iteration < RevocationIterations; iteration++)
        {
            await harness.Manager.GrantAsync(grant);
            await harness.CheckAsync(permissionName, expectGranted: true);

            await harness.Manager.RevokeAsync(grant);

            var started = Stopwatch.GetTimestamp();
            await harness.CheckAsync(permissionName, expectGranted: false);
            nextCheckTimes.Add(Stopwatch.GetElapsedTime(started));
        }

        var mean = TimeSpan.FromTicks((long)nextCheckTimes.Average(time => time.Ticks));
        var p99 = nextCheckTimes.OrderBy(time => time).ElementAt((int)(nextCheckTimes.Count * 0.99) - 1);
        _output.WriteLine(
            "post-revoke-next-check: mean {0:F1} µs, p99 {1:F1} µs over {2} iterations (budget {3:F0} µs)",
            mean.TotalMicroseconds, p99.TotalMicroseconds, RevocationIterations,
            RevocationNextCheckBudget.TotalMicroseconds);

        mean.Should().BeLessThan(
            RevocationNextCheckBudget,
            $"revocation must be visible on the next check; mean {mean.TotalMicroseconds:F1} µs, p99 {p99.TotalMicroseconds:F1} µs over {RevocationIterations} iterations (budget {RevocationNextCheckBudget.TotalMicroseconds:F0} µs)");
    }

    private sealed class KernelHarness
    {
        private const string TenantIdValue = "tenant-1";
        private const string UserIdValue = "user-1";

        private readonly List<PermissionGrant> _rows = new();

        public KernelHarness()
        {
            var currentTenant = new Mock<ICurrentTenant>();
            currentTenant.SetupGet(tenant => tenant.Id).Returns(TenantIdValue);

            var currentUser = new Mock<ICurrentUser>();
            currentUser.SetupGet(user => user.Id).Returns(UserIdValue);
            currentUser.SetupGet(user => user.IsSuperAdmin).Returns(false);

            var repository = new Mock<IPermissionGrantRepository>();
            repository
                .Setup(r => r.GetListBySubjectAsync(It.IsAny<SubjectRef>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SubjectRef subject, CancellationToken _) =>
                {
                    DirectoryReads++;
                    return _rows
                        .Where(row => row.ProviderType == subject.Kind &&
                                      row.ProviderKey == subject.CanonicalKey)
                        .ToList();
                });
            repository
                .Setup(r => r.FindAsync(
                    It.IsAny<PermissionName>(),
                    It.IsAny<SubjectRef>(),
                    It.IsAny<PermissionGrantScope>(),
                    It.IsAny<TenantId?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((PermissionName permissionName, SubjectRef subject,
                    PermissionGrantScope scope, TenantId? tenantId, CancellationToken _) =>
                    _rows.FirstOrDefault(row =>
                        row.PermissionName == permissionName.Value &&
                        row.ProviderType == subject.Kind &&
                        row.ProviderKey == subject.CanonicalKey &&
                        row.Scope == scope &&
                        row.TenantId == tenantId?.Value));
            repository
                .Setup(r => r.InsertAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((PermissionGrant grant, CancellationToken _) =>
                {
                    _rows.Add(grant);
                    return grant;
                });
            repository
                .Setup(r => r.UpdateAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((PermissionGrant grant, CancellationToken _) => grant);
            repository
                .Setup(r => r.DeleteAsync(It.IsAny<PermissionGrant>(), It.IsAny<CancellationToken>()))
                .Callback((PermissionGrant grant, CancellationToken _) => _rows.Remove(grant))
                .Returns(Task.CompletedTask);

            var store = new PermissionGrantStore(repository.Object, TimeProvider.System);
            var scopeValidator = new TenantPermissionScopeValidator(
                currentTenant.Object,
                currentUser.Object,
                Mock.Of<ITenantProvider>(),
                NullLogger<TenantPermissionScopeValidator>.Instance);

            Cache = new PermissionEvaluationCache();
            Manager = new PermissionGrantManager(
                repository.Object,
                store,
                scopeValidator,
                PermissionKernelTestDefinitions.CreateDefault(),
                new NoopAuditSink(),
                currentUser.Object,
                TimeProvider.System,
                Cache);

            Checker = new PermissionChecker(
                FrameAccessor,
                new NoopDecisionSink(),
                TimeProvider.System,
                NullLogger<PermissionChecker>.Instance);

            _rows.Add(new PermissionGrant(
                Guid.NewGuid(),
                new PermissionName("Books.View"),
                SubjectRef.ForUser(UserIdValue),
                PermissionGrantScope.Global));
            _rows.Add(new PermissionGrant(
                Guid.NewGuid(),
                new PermissionName("Books.Edit"),
                SubjectRef.ForRole(RoleId),
                PermissionGrantScope.Tenant,
                new TenantId(TenantIdValue)));
        }

        public PermissionGrantManager Manager { get; }
        public PermissionChecker Checker { get; }
        public PermissionEvaluationCache Cache { get; }
        public StubFrameAccessor FrameAccessor { get; } = new();
        public RoleId RoleId { get; } = new(Guid.Parse("11111111-1111-1111-1111-111111111111"));
        public int DirectoryReads { get; private set; }

        public PermissionGrantInfo TenantGrant(PermissionName permissionName) => new()
        {
            PermissionName = permissionName,
            Subject = SubjectRef.ForUser(UserIdValue),
            Scope = PermissionGrantScope.Tenant,
            TenantId = new TenantId(TenantIdValue)
        };

        public async Task CheckBooksViewAsync(bool expectGranted)
            => await CheckAsync(new PermissionName("Books.View"), expectGranted);

        public async Task CheckAsync(PermissionName permissionName, bool expectGranted)
        {
            var permissions = await Manager.GetEffectivePermissionsAsync(
                new SubjectId(UserIdValue),
                new[] { RoleId },
                new TenantId(TenantIdValue));

            FrameAccessor.Frame = new ExecutionFrame(
                isAuthenticated: true,
                isSuperAdmin: false,
                subjectId: new SubjectId(UserIdValue),
                tenantId: new TenantId(TenantIdValue),
                subjectTenantId: new TenantId(TenantIdValue),
                authenticationProvider: null,
                roleNames: Array.Empty<string>(),
                roleIds: new[] { RoleId },
                providerRoleKeys: Array.Empty<ProviderRoleKey>(),
                permissions: permissions);

            var granted = await Checker.IsGrantedAsync(permissionName);
            granted.Should().Be(expectGranted);
        }

        public async Task<TimeSpan> MeasureChecksAsync(
            int iterations,
            bool invalidateEachIteration,
            bool expectGranted)
        {
            var started = Stopwatch.GetTimestamp();
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                if (invalidateEachIteration)
                {
                    Cache.InvalidateAll();
                }

                await CheckBooksViewAsync(expectGranted);
            }

            return Stopwatch.GetElapsedTime(started);
        }
    }

    private sealed class NoopAuditSink : IPermissionGrantAuditSink
    {
        public Task RecordAsync(
            PermissionGrantAuditEvent auditEvent,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoopDecisionSink : IPermissionDecisionAuditSink
    {
        public Task RecordAsync(
            PermissionDecisionAuditEvent auditEvent,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubFrameAccessor : IExecutionFrameAccessor
    {
        public ExecutionFrame? Frame { get; set; }

        public IDisposable Change(ExecutionFrame? frame)
        {
            Frame = frame;
            return new NoopDisposable();
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
