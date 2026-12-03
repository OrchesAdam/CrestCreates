using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Domain.Shared.Attributes;

namespace CrestCreates.Web.PlatformManagement;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IResourceAclAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/resource-acls",
    CapabilityIdPrefix = "compat.appservice.resource-acl")]
public static class ResourceAclHttpProjectionAnchor;
