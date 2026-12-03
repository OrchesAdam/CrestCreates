using System.Security.Claims;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Core.Abstractions.Identity;
using CrestCreates.Domain.Permission;
using CrestCreates.Domain.Shared.Permissions;
using SaaSHelpdesk.EntityFrameworkCore;

namespace SaaSHelpdesk.Tests;

public class Review129S1PermissionFacts : BaseTest
{
    public Review129S1PermissionFacts(Fixtures.HelpdeskWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Undefined_permission_grants_are_rejected_by_the_formal_manager()
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var definitions = services.GetRequiredService<IPermissionDefinitionManager>();
        definitions.GetOrNull("Ticket.Get").Should().NotBeNull("S3 registers the five formal Ticket definitions");
        definitions.GetOrNull("Ticket.Unknown").Should().BeNull();
        var grants = services.GetRequiredService<IPermissionGrantManager>();
        var action = async () => await grants.GrantAsync(new PermissionGrantInfo
        {
            PermissionName = new PermissionName("Ticket.Unknown"),
            Subject = SubjectRef.ForUser(Guid.NewGuid().ToString()),
            Scope = PermissionGrantScope.Global
        });

        (await action.Should().ThrowAsync<PermissionGrantValidationException>())
            .WithMessage("*'Ticket.Unknown' is not defined*");
    }

    [Fact]
    public async Task GetAll_endpoint_permission_does_not_satisfy_the_real_service_permission()
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var userId = Guid.NewGuid().ToString();

        // 历史行可以绕过准入校验存在于目录库中；评估与端点门禁仍必须按正式定义判定。
        var db = services.GetRequiredService<HelpdeskDbContext>();
        db.PermissionGrants.Add(new PermissionGrant(
            Guid.NewGuid(),
            new PermissionName("Ticket.GetAll"),
            SubjectRef.ForUser(userId),
            PermissionGrantScope.Global));
        await db.SaveChangesAsync();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId), new Claim("is_super_admin", "false")
        }, "review-fact-control"));
        using var principalChange = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(principal);
        // The execution frame carries the effective permission set; the historical grant row must
        // surface here exactly like the real admission boundary, and the service gate still demands
        // the formal definition.
        var effective = await services.GetRequiredService<IPermissionGrantManager>()
            .GetEffectivePermissionsAsync(new SubjectId(userId), Array.Empty<RoleId>(), tenantId: null);
        using var executionFrame = services.GetRequiredService<IExecutionFrameAccessor>()
            .Change(new ExecutionFrame(
                isAuthenticated: true,
                isSuperAdmin: false,
                subjectId: new SubjectId(userId),
                tenantId: null,
                subjectTenantId: null,
                authenticationProvider: null,
                roleNames: Array.Empty<string>(),
                roleIds: Array.Empty<RoleId>(),
                providerRoleKeys: Array.Empty<ProviderRoleKey>(),
                permissions: effective));
        (await services.GetRequiredService<IPermissionChecker>().IsGrantedAsync("Ticket.GetAll")).Should().BeTrue();
        Func<Task> invoke = async () => await services.GetRequiredService<SaaSHelpdesk.Application.Contracts.Interfaces.ITicketAppService>().GetAllAsync();
        var denied = await invoke.Should().ThrowAsync<CrestPermissionException>();
        denied.Which.PermissionName.Should().Be("Ticket.Search");
    }

}
