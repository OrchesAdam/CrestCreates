using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SaaSHelpdesk.Web;

public sealed class HelpdeskHostOptions
{
    public string? ConnectionString { get; set; }
    public SeedIdentityOptions SeedIdentity { get; set; } = new();
    public HelpdeskOpenIddictOptions OpenIddict { get; set; } = new();

    public void Read(IConfiguration configuration)
    {
        ConnectionString = configuration.GetConnectionString("Default");
        SeedIdentity.TenantId = configuration["SeedIdentity:TenantId"];
        SeedIdentity.RoleName = configuration["SeedIdentity:RoleName"];
        SeedIdentity.UserName = configuration["SeedIdentity:UserName"];
        SeedIdentity.Email = configuration["SeedIdentity:Email"];
        SeedIdentity.Password = configuration["SeedIdentity:Password"];

        OpenIddict.EnableDevelopmentEphemeralKeys = ReadBool(
            configuration, "OpenIddict:EnableDevelopmentEphemeralKeys", OpenIddict.EnableDevelopmentEphemeralKeys);
        OpenIddict.EnableDevelopmentPublicPasswordClient = ReadBool(
            configuration, "OpenIddict:EnableDevelopmentPublicPasswordClient", OpenIddict.EnableDevelopmentPublicPasswordClient);
        OpenIddict.EnablePasswordFlow = ReadBool(
            configuration, "OpenIddict:EnablePasswordFlow", OpenIddict.EnablePasswordFlow);
        OpenIddict.Issuer = configuration["OpenIddict:Issuer"];
        OpenIddict.AccessTokenLifetimeMinutes = ReadInt(
            configuration, "OpenIddict:AccessTokenLifetimeMinutes", OpenIddict.AccessTokenLifetimeMinutes);
        OpenIddict.RefreshTokenLifetimeDays = ReadInt(
            configuration, "OpenIddict:RefreshTokenLifetimeDays", OpenIddict.RefreshTokenLifetimeDays);
        BindCertificates(configuration, "OpenIddict:SigningCertificateFiles", OpenIddict.SigningCertificateFiles);
        BindCertificates(configuration, "OpenIddict:EncryptionCertificateFiles", OpenIddict.EncryptionCertificateFiles);
    }

    private static int ReadInt(IConfiguration configuration, string key, int defaultValue)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return int.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Configuration key '{key}' contains an invalid value.");
    }

    private static bool ReadBool(IConfiguration configuration, string key, bool defaultValue)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Configuration key '{key}' contains an invalid value.");
    }

    private static void BindCertificates(
        IConfiguration configuration,
        string key,
        List<HelpdeskOpenIddictCertificateOptions> target)
    {
        try
        {
            configuration.GetSection(key).Bind(target);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidOperationException($"Configuration key '{key}' contains an invalid value.");
        }
    }
}

public sealed class HelpdeskOpenIddictOptions
{
    public const string SectionName = "OpenIddict";

    public bool EnableDevelopmentEphemeralKeys { get; set; }
    public bool EnableDevelopmentPublicPasswordClient { get; set; }
    public bool EnablePasswordFlow { get; set; } = true;
    public string? Issuer { get; set; }
    public int AccessTokenLifetimeMinutes { get; set; } = 60;
    public int RefreshTokenLifetimeDays { get; set; } = 7;
    public List<HelpdeskOpenIddictCertificateOptions> SigningCertificateFiles { get; set; } = new();
    public List<HelpdeskOpenIddictCertificateOptions> EncryptionCertificateFiles { get; set; } = new();
}

public sealed class HelpdeskOpenIddictCertificateOptions
{
    public string Path { get; set; } = string.Empty;
    public string? Password { get; set; }
}

public sealed class SeedIdentityOptions
{
    public string? TenantId { get; set; }
    public string? RoleName { get; set; }
    public string? UserName { get; set; }
    public string? Email { get; set; }
    public string? Password { get; set; }
}
