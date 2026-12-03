using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SaaSHelpdesk.Tests;

/// <summary>
/// B2 性能基线（spec §11/§12）的目录库侧证据：走真实 PostgreSQL 授权目录的冷评估
/// （缓存失效 → IPermissionChecker 全链）。默认路径以无授予的随机主体测量读取延迟，
/// 宿主上下文无租户绑定，角色名解析不引入额外查询。预算取宽松上限拦截数量级回归，
/// 实测值随环境记录于规格 §16。
/// </summary>
[Trait("Category", "Performance")]
public class PermissionKernelDirectoryLatencyTests : BaseTest
{
    private const int ColdIterations = 50;
    private static readonly TimeSpan ColdMeanBudget = TimeSpan.FromMilliseconds(20);

    private readonly ITestOutputHelper _output;

    public PermissionKernelDirectoryLatencyTests(
        Fixtures.HelpdeskWebApplicationFactory factory,
        ITestOutputHelper output) : base(factory)
    {
        _output = output;
    }

    [Fact]
    public async Task Cold_evaluation_against_the_postgres_directory_stays_within_the_b2_baseline_budget()
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var checker = services.GetRequiredService<IPermissionChecker>();
        var cache = Factory.Services.GetRequiredService<PermissionEvaluationCache>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D")),
            new Claim("is_super_admin", "false")
        }, "permission-directory-latency"));

        using var frame = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(principal);
        var permissionName = new PermissionName("Ticket.Search");

        cache.InvalidateAll();
        (await checker.IsGrantedAsync(permissionName)).Should().BeFalse();

        var times = new List<TimeSpan>(ColdIterations);
        for (var iteration = 0; iteration < ColdIterations; iteration++)
        {
            cache.InvalidateAll();
            var started = Stopwatch.GetTimestamp();
            var granted = await checker.IsGrantedAsync(permissionName);
            times.Add(Stopwatch.GetElapsedTime(started));
            granted.Should().BeFalse();
        }

        var mean = TimeSpan.FromTicks((long)times.Average(time => time.Ticks));
        var p99 = times.OrderBy(time => time).ElementAt((int)(times.Count * 0.99) - 1);
        _output.WriteLine(
            "pg-cold-evaluation: mean {0:F1} µs, p99 {1:F1} µs over {2} checks (budget {3:F0} µs)",
            mean.TotalMicroseconds, p99.TotalMicroseconds, ColdIterations, ColdMeanBudget.TotalMicroseconds);

        mean.Should().BeLessThan(
            ColdMeanBudget,
            $"PostgreSQL directory cold evaluation mean {mean.TotalMicroseconds:F1} µs, p99 {p99.TotalMicroseconds:F1} µs (budget {ColdMeanBudget.TotalMilliseconds:F0} ms)");
    }
}
