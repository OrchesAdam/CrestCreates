using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Web.PlatformManagement;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IPermissionCatalogAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/permission-catalog",
    CapabilityIdPrefix = "compat.appservice.permission-catalog")]
public static class PermissionCatalogHttpProjectionAnchor;
