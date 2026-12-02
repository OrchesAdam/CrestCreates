namespace CrestCreates.Data.TenantTarget;

public static class TenantDatabaseTargetKey
{
    /// <summary>
    /// Returns the trailing database|schema segments of a dialect-produced target key,
    /// used for the structural binding check before a connection opens.
    /// </summary>
    public static string DatabaseSchemaOf(string key)
    {
        var last = key.LastIndexOf('|');
        var previous = last <= 0 ? -1 : key.LastIndexOf('|', last - 1);
        return previous < 0 ? key : key[(previous + 1)..];
    }
}