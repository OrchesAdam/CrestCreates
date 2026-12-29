using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

/// <summary>
/// Guards the B3 admission contract: one middleware resolves the execution frame exactly once,
/// publishes it for downstream consumption, and performs no tenant/permission decisions of its
/// own. The retired claims-comparison tenant boundary must not come back as a second decision point.
/// The kernel resolver serves directory-backed hosts; the only allowlisted host-provided resolver
/// is the Asset golden host, whose header-driven identity has no directory record, and the only
/// allowlisted non-request publisher is its in-process execution scope (same resolver, explicit
/// frame scope for MCP/Agent invocations outside HTTP).
/// </summary>
public class AdmissionDecisionPointArchitectureTests
{
    private static readonly Lazy<IReadOnlyList<(string Relative, string Text)>> s_sources =
        new(LoadActiveProductionSources);

    [Fact]
    public void ADM01_TenantBoundaryMiddleware_IsRetiredFromActiveCode()
    {
        var offenders = s_sources.Value
            .Where(source => source.Text.Contains("TenantBoundaryMiddleware", StringComparison.Ordinal)
                             || source.Text.Contains("UseTenantBoundary", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "the claims-comparison tenant boundary middleware is retired; admission is decided once by "
            + "ExecutionFrameMiddleware. Offenders: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ADM02_UseCrestWeb_RunsExecutionFrameAfterAuthenticationAndBeforeAuthorization()
    {
        var pipeline = s_sources.Value.Single(source =>
            source.Relative.EndsWith(
                "src/Platform/CrestCreates.Web/CrestCreatesWebApplicationExtensions.cs", StringComparison.Ordinal)).Text;
        var start = pipeline.IndexOf("public static WebApplication UseCrestWeb", StringComparison.Ordinal);
        Assert.True(start >= 0, "UseCrestWeb was not found in the Web application extensions");
        var end = pipeline.IndexOf("return app;", start, StringComparison.Ordinal);
        Assert.True(end > start, "the UseCrestWeb body could not be delimited");
        var body = pipeline[start..end];

        int IndexOf(string token)
        {
            var index = body.IndexOf(token, StringComparison.Ordinal);
            Assert.True(index >= 0, $"the Web pipeline no longer contains '{token}'");
            return index;
        }

        Assert.True(IndexOf("app.UseMultiTenancy();") < IndexOf("app.UseAuthentication();"),
            "tenant resolution must run before authentication so the frame can bind the ambient tenant");
        Assert.True(IndexOf("app.UseAuthentication();") < IndexOf("app.UseExecutionFrame();"),
            "the admission frame must be resolved after authentication");
        Assert.True(IndexOf("app.UseExecutionFrame();") < IndexOf("app.UseAuthorization();"),
            "authorization consumes the frame and must run after admission");
        Assert.Equal(1, CountOccurrences(body, "app.UseExecutionFrame();"));
    }

    [Fact]
    public void ADM03_ExecutionFrameResolver_HasASingleConsumptionPoint()
    {
        var allowed = new[]
        {
            "src/Framework/Infrastructure/CrestCreates.Authorization.Abstractions/IExecutionFrameResolver.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/AuthorizationServiceCollectionExtensions.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/ExecutionFrameResolver.cs",
            "src/Framework/Web/CrestCreates.AspNetCore/Authorization/ExecutionFrameMiddleware.cs",
            "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/AssetExecutionFrameResolver.cs",
            "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/AssetGoldenExecutionFrame.cs"
        };

        var actual = s_sources.Value
            .Where(source => source.Text.Contains("IExecutionFrameResolver", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowed.OrderBy(relative => relative, StringComparer.Ordinal), actual);
    }

    [Fact]
    public void ADM04_OnlyTheAdmissionMiddleware_PublishesTheFrame()
    {
        var allowed = new[]
        {
            "src/Framework/Web/CrestCreates.AspNetCore/Authorization/ExecutionFrameMiddleware.cs",
            "src/Framework/Infrastructure/CrestCreates.Authorization/SystemSubjectExecutionScope.cs",
            "samples/AssetManagement/src/CrestCreates.Sample.AssetManagement.Host/AssetGoldenExecutionFrame.cs"
        };

        var publishers = s_sources.Value
            .Where(source => source.Text.Contains("IExecutionFrameAccessor", StringComparison.Ordinal)
                             && source.Text.Contains(".Change(", StringComparison.Ordinal))
            .Select(source => source.Relative)
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(allowed.OrderBy(relative => relative, StringComparer.Ordinal), publishers);
    }

    [Fact]
    public void ADM05_AdmissionMiddleware_CarriesNoIndependentDecisionSources()
    {
        var middleware = s_sources.Value.Single(source =>
            source.Relative.EndsWith(
                "src/Framework/Web/CrestCreates.AspNetCore/Authorization/ExecutionFrameMiddleware.cs", StringComparison.Ordinal)).Text;

        // The middleware transports the resolver's decision; it must not re-decide tenant, identity
        // or permission admission from claims or ambient state.
        foreach (var forbidden in new[]
                 {
                     "ICurrentUser",
                     "ICurrentPrincipalAccessor",
                     "ICurrentTenant",
                     "ClaimsPrincipal",
                     "ClaimTypes",
                     "is_super_admin",
                     "IPermissionChecker"
                 })
        {
            Assert.DoesNotContain(forbidden, middleware, StringComparison.Ordinal);
        }

        Assert.Equal(1, CountOccurrences(middleware, ".ResolveAsync("));
    }

    [Fact]
    public void ADM06_CapabilityContextRequirement_ConsumesTheFrameFirst()
    {
        var middleware = s_sources.Value.Single(source =>
            source.Relative.EndsWith(
                "src/Runtime/Capability/CrestCreates.Capability/Middleware/ContextRequirementMiddleware.cs",
                StringComparison.Ordinal)).Text;

        Assert.Contains("IExecutionFrameAccessor", middleware, StringComparison.Ordinal);
        Assert.Contains("_frameAccessor?.Frame", middleware, StringComparison.Ordinal);
        Assert.Contains("frame.IsAuthenticated", middleware, StringComparison.Ordinal);
        Assert.Contains("frame.TenantId", middleware, StringComparison.Ordinal);
        Assert.Contains("AllowAmbientContextWithoutExecutionFrame", middleware, StringComparison.Ordinal);
    }

    [Fact]
    public void ADM07_BackgroundJobRunsUnderExplicitSystemSubjectFrame()
    {
        var job = s_sources.Value.Single(source =>
            source.Relative.EndsWith(
                "samples/EnterpriseManagement/EnterpriseManagement.Application/Jobs/LowStockScanJob.cs",
                StringComparison.Ordinal)).Text;

        Assert.Contains("ISystemSubjectExecutionScope", job, StringComparison.Ordinal);
        Assert.Contains("SystemSubject", job, StringComparison.Ordinal);
        Assert.Contains("systemScopes.Begin", job, StringComparison.Ordinal);
        Assert.DoesNotContain("ICurrentUser", job, StringComparison.Ordinal);
        Assert.DoesNotContain("IsSuperAdmin", job, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string token)
        => text.Split(token, StringSplitOptions.None).Length - 1;

    private static IReadOnlyList<(string Relative, string Text)> LoadActiveProductionSources()
    {
        var root = TenantIdentityArchitectureTests.FindRepositoryRoot();
        var sources = new List<(string Relative, string Text)>();
        foreach (var topLevel in new[] { "src", "samples" })
        {
            var directory = Path.Combine(root, topLevel);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (relative.Split('/').Any(segment =>
                        segment is "bin" or "obj"
                        || segment.EndsWith(".Tests", StringComparison.Ordinal)))
                {
                    continue;
                }

                sources.Add((relative, File.ReadAllText(file)));
            }
        }

        return sources;
    }
}
