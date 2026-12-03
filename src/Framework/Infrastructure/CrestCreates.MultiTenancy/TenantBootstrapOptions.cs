namespace CrestCreates.MultiTenancy;

public class TenantBootstrapOptions
{
    public bool EnableAutoBootstrap { get; set; } = true;
    public string DefaultAdminUserName { get; set; } = "admin";
    public string DefaultAdminEmail { get; set; } = "admin@{0}.local";
    public string DefaultAdminPassword { get; set; } = "Admin123!";
    public string DefaultRoleName { get; set; } = "Default";
    public string DefaultRoleDisplayName { get; set; } = "默认角色";
}
