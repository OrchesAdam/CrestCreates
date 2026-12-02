using System;

namespace SaaSHelpdesk.EntityFrameworkCore;

/// <summary>
/// The permission directory is the host database, independent of the request tenant. Grant rows,
/// portal provenance and directory markers are always read and written through this context so
/// tenant requests can never observe or mutate a tenant-local authorization copy.
/// </summary>
public sealed class HelpdeskPermissionDirectory : IDisposable
{
    public HelpdeskPermissionDirectory(HelpdeskDbContext context)
    {
        Context = context;
    }

    public HelpdeskDbContext Context { get; }

    public void Dispose() => Context.Dispose();
}
