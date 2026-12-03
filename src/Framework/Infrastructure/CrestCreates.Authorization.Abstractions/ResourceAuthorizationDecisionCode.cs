namespace CrestCreates.Authorization.Abstractions;

/// <summary>
/// The closed resource-decision code table. Codes are stable audit and telemetry facts: adding a
/// code is a contract change shipped with parser/evaluator coverage, never a runtime registration.
/// </summary>
public enum ResourceAuthorizationDecisionCode
{
    Allowed = 0,

    SuperAdminBypass = 1,

    DeniedNotAuthenticated = 2,

    DeniedResourceTypeNotRegistered = 3,

    DeniedTenantMismatch = 4,

    DeniedPermission = 5,

    DeniedOwnerMismatch = 6,

    DeniedByAcl = 7,

    DeniedByPolicy = 8,

    PolicyError = 9
}
