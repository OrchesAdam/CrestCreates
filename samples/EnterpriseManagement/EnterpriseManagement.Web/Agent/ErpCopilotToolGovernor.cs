using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories.Permission;
using CrestCreates.Domain.Shared.Permissions;
using CrestCreates.Schema.Abstractions;
using EnterpriseManagement.Domain.Shared.AgentCopilot;
using EnterpriseManagement.Domain.Shared.Permissions;

namespace EnterpriseManagement.Web.Agent;

/// <summary>
/// Capability/schema governance for the ERP Copilot tool catalog. The run actor's directory
/// identity and effective permissions are resolved independently of the ambient HTTP/outbox
/// context, so resumed approvals stay authorized and forged run contexts fail closed.
/// </summary>
public sealed class ErpCopilotToolGovernor(
    IUserRepository users,
    IRoleRepository roles,
    IPermissionGrantManager permissionGrants,
    ISchemaValidator schemas)
{
    private static readonly SchemaDescriptor EmptyInputSchema = Schema("erp.copilot.input.empty");
    private static readonly SchemaDescriptor StockInputSchema = Schema(
        "erp.copilot.input.stock-balances",
        Optional("materialCode", "string", maxLength: 128),
        Optional("checkDelivery", "bool"),
        Optional("checkPurchases", "bool"));
    private static readonly SchemaDescriptor RequisitionInputSchema = Schema(
        "erp.copilot.input.requisition-draft",
        Optional("materialCode", "string", maxLength: 128),
        Optional("quantity", "decimal", minValue: 0.0001),
        Optional("unitPrice", "decimal", minValue: 0),
        Optional("notes", "string", maxLength: 1000));
    private static readonly SchemaDescriptor AnnouncementInputSchema = Schema(
        "erp.copilot.input.announcement-draft",
        Optional("title", "string", maxLength: 200),
        Optional("content", "string", maxLength: 4000));

    public async ValueTask<ErpCopilotToolDecision> EvaluateAsync(
        AgentRunContext context,
        AgentToolSelection selection,
        CancellationToken cancellationToken)
    {
        var tool = ErpCopilotTools.Find(selection.Name);
        if (tool is null)
        {
            return ErpCopilotToolDecision.Reject(new AgentToolObservation("UNKNOWN_TOOL", false, null));
        }

        var authorization = await ResolveActorPermissionsAsync(context, cancellationToken).ConfigureAwait(false);
        if (!authorization.Authorized)
        {
            return Forbidden();
        }

        if (!authorization.IsSuperAdmin && !authorization.Permissions.Contains(tool.RequiredPermission))
        {
            return Forbidden();
        }

        var arguments = selection.Arguments ?? EmptyObject();
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return InvalidArguments();
        }

        var validation = schemas.Validate(SchemaFor(tool.Name), arguments, rejectUnknownProperties: true);
        if (!validation.IsValid)
        {
            return InvalidArguments();
        }

        if (!authorization.IsSuperAdmin
            && AdditionalPermissions(tool.Name, arguments).Any(permission => !authorization.Permissions.Contains(permission)))
        {
            return Forbidden();
        }

        return ErpCopilotToolDecision.Allow(arguments);
    }

    private async ValueTask<ActorAuthorization> ResolveActorPermissionsAsync(
        AgentRunContext context,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(context.ActorId, out var actorId)
            || string.IsNullOrWhiteSpace(context.Execution.TenantId))
        {
            return ActorAuthorization.Unauthorized;
        }

        var identity = await users.FindIdentityRecordAsync(actorId, cancellationToken).ConfigureAwait(false);
        if (identity is not { IsActive: true })
        {
            return ActorAuthorization.Unauthorized;
        }

        // Superadmin cross-tenant admission is an explicit identity fact; ordinary actors stay
        // bound to their directory tenant.
        if (identity.IsSuperAdmin)
        {
            return ActorAuthorization.SuperAdmin;
        }

        if (!string.Equals(identity.TenantId, context.Execution.TenantId, StringComparison.OrdinalIgnoreCase))
        {
            return ActorAuthorization.Unauthorized;
        }

        var memberships = await roles.GetByUserIdAsync(identity.Id, cancellationToken).ConfigureAwait(false);
        var roleIds = memberships
            .Where(role => role.IsActive
                && string.Equals(role.TenantId, context.Execution.TenantId, StringComparison.OrdinalIgnoreCase))
            .Select(role => new RoleId(role.Id))
            .Distinct()
            .ToArray();
        var effective = await permissionGrants.GetEffectivePermissionsAsync(
            new SubjectId(context.ActorId),
            roleIds,
            TenantId.From(context.Execution.TenantId),
            cancellationToken).ConfigureAwait(false);
        var granted = effective
            .Select(permission => permission.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToHashSet(StringComparer.Ordinal);
        return ActorAuthorization.Allowed(granted);
    }

    private static IReadOnlyList<string> AdditionalPermissions(string toolName, JsonElement arguments)
    {
        if (!string.Equals(toolName, ErpCopilotTools.StockBalances, StringComparison.Ordinal))
        {
            return Array.Empty<string>();
        }

        var required = new List<string>();
        if (ReadBoolean(arguments, "checkDelivery"))
        {
            required.Add(ErpPermissions.SalesOrders.Search);
        }

        if (ReadBoolean(arguments, "checkPurchases"))
        {
            required.Add(ErpPermissions.PurchaseOrders.Search);
        }

        return required;
    }

    private static SchemaDescriptor SchemaFor(string toolName) => toolName switch
    {
        ErpCopilotTools.DashboardSummary
            or ErpCopilotTools.ProductionOrders
            or ErpCopilotTools.CrmLeads => EmptyInputSchema,
        ErpCopilotTools.StockBalances => StockInputSchema,
        ErpCopilotTools.RequisitionDraft => RequisitionInputSchema,
        ErpCopilotTools.AnnouncementDraft => AnnouncementInputSchema,
        _ => EmptyInputSchema
    };

    private static SchemaDescriptor Schema(string id, params SchemaFieldDescriptor[] fields) => new()
    {
        Id = id,
        Name = id,
        Version = 1,
        Fields = fields
    };

    private static SchemaFieldDescriptor Optional(
        string name,
        string fieldType,
        int? maxLength = null,
        double? minValue = null) => new()
    {
        Name = name,
        FieldType = fieldType,
        IsRequired = false,
        IsNullable = true,
        MaxLength = maxLength,
        MinValue = minValue
    };

    private static bool ReadBoolean(JsonElement arguments, string name)
        => arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static ErpCopilotToolDecision InvalidArguments()
        => Reject("INVALID_ARGUMENTS", "工具参数无效。");

    private static ErpCopilotToolDecision Forbidden()
        => Reject("TOOL_FORBIDDEN", "当前用户无权执行该工具。");

    private static ErpCopilotToolDecision Reject(string code, string message)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("error", message);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return ErpCopilotToolDecision.Reject(
            new AgentToolObservation(code, false, document.RootElement.Clone()));
    }

    private readonly record struct ActorAuthorization(
        bool Authorized,
        bool IsSuperAdmin,
        IReadOnlySet<string> Permissions)
    {
        public static ActorAuthorization Unauthorized { get; }
            = new(false, false, new HashSet<string>(StringComparer.Ordinal));

        public static ActorAuthorization SuperAdmin { get; }
            = new(true, true, new HashSet<string>(StringComparer.Ordinal));

        public static ActorAuthorization Allowed(IReadOnlySet<string> permissions)
            => new(true, false, permissions);
    }
}

public sealed record ErpCopilotToolDecision(JsonElement Arguments, AgentToolObservation? Rejection)
{
    public static ErpCopilotToolDecision Allow(JsonElement arguments) => new(arguments, null);

    public static ErpCopilotToolDecision Reject(AgentToolObservation rejection) => new(default, rejection);
}
