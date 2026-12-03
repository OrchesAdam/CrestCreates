namespace SaaSHelpdesk.Web;

internal static class HelpdeskSampleCredentials
{
    private static readonly string[] PublicBootstrapPasswords =
    [
        "Admin123!",
        "Password123!",
    ];

    public static IReadOnlyList<string> PublicBootstrapPasswordCandidates => PublicBootstrapPasswords;

    public static bool IsPublicBootstrapPassword(string password) =>
        PublicBootstrapPasswords.Contains(password, StringComparer.Ordinal);
}
