using System;
namespace CrestCreates.Domain.Shared.Permissions;

public readonly record struct SubjectRef
{
    private readonly SubjectId? _userSubject;
    private readonly RoleId? _role;
    private readonly ProviderRoleKey? _providerRole;

    public PermissionGrantProviderType Kind { get; }

    private SubjectRef(
        PermissionGrantProviderType kind,
        SubjectId? userSubject,
        RoleId? role,
        ProviderRoleKey? providerRole)
    {
        Kind = kind;
        _userSubject = userSubject;
        _role = role;
        _providerRole = providerRole;
    }

    public bool IsEmpty
        => Kind is not (PermissionGrantProviderType.User
            or PermissionGrantProviderType.Role
            or PermissionGrantProviderType.AuthenticationProviderRole);

    public SubjectId UserSubject => Kind == PermissionGrantProviderType.User
        ? _userSubject ?? throw Uninitialized()
        : throw new InvalidOperationException("Subject reference is not a user subject.");

    public RoleId Role => Kind == PermissionGrantProviderType.Role
        ? _role ?? throw Uninitialized()
        : throw new InvalidOperationException("Subject reference is not a role subject.");

    public ProviderRoleKey ProviderRole => Kind == PermissionGrantProviderType.AuthenticationProviderRole
        ? _providerRole ?? throw Uninitialized()
        : throw new InvalidOperationException("Subject reference is not an authentication-provider role subject.");

    public string CanonicalKey => Kind switch
    {
        PermissionGrantProviderType.User => UserSubject.RequireValue(),
        PermissionGrantProviderType.Role => Role.ToString(),
        PermissionGrantProviderType.AuthenticationProviderRole => ProviderRole.ToString(),
        _ => throw new InvalidOperationException("Subject reference is not initialized.")
    };

    public static SubjectRef ForUser(SubjectId subjectId)
        => subjectId.IsEmpty
            ? throw new ArgumentException("User subject id cannot be empty.", nameof(subjectId))
            : new(PermissionGrantProviderType.User, subjectId, null, null);

    public static SubjectRef ForUser(string subjectId)
        => ForUser(new SubjectId(subjectId));

    public static SubjectRef ForRole(RoleId roleId)
        => roleId.IsEmpty
            ? throw new ArgumentException("Role subject id cannot be empty.", nameof(roleId))
            : new(PermissionGrantProviderType.Role, null, roleId, null);

    public static SubjectRef ForProviderRole(ProviderRoleKey providerRoleKey)
        => providerRoleKey.IsEmpty
            ? throw new ArgumentException(
                "Authentication-provider role key cannot be empty.", nameof(providerRoleKey))
            : new(PermissionGrantProviderType.AuthenticationProviderRole, null, null, providerRoleKey);

    public static SubjectRef Parse(PermissionGrantProviderType kind, string key)
        => kind switch
        {
            PermissionGrantProviderType.User => ForUser(new SubjectId(key)),
            PermissionGrantProviderType.Role => ForRole(RoleId.Parse(key)),
            PermissionGrantProviderType.AuthenticationProviderRole => ForProviderRole(ProviderRoleKey.Parse(key)),
            _ => throw new ArgumentOutOfRangeException(
                nameof(kind), kind, "Unsupported permission grant provider type.")
        };

    public override string ToString() => IsEmpty ? string.Empty : CanonicalKey;

    private InvalidOperationException Uninitialized()
        => new("Subject reference is not initialized.");
}
