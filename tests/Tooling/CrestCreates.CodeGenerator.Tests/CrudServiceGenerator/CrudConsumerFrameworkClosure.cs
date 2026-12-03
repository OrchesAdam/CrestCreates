using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CrestCreates.CodeGenerator.Tests.CrudServiceGenerator;

/// <summary>
/// The shared-framework assemblies a real formal-CRUD consumer receives from
/// <c>&lt;FrameworkReference Include="Microsoft.AspNetCore.App" /&gt;</c> plus the base runtime.
/// The harness closes the compilation over the frameworks as a set — not over hand-picked file
/// names — because the producer's required types live in split assemblies that move between
/// versions: <c>Microsoft.AspNetCore.Http.HttpContext</c> is declared in
/// <c>Microsoft.AspNetCore.Http.Abstractions</c> (ASP.NET framework), while .NET 11 relocated
/// <c>Microsoft.Extensions.DependencyInjection.Abstractions</c> (which declares
/// <c>IServiceCollection</c>) into <c>Microsoft.NETCore.App</c>, leaving only a type forward in the
/// ASP.NET framework's <c>Microsoft.Extensions.DependencyInjection</c>. A real consumer never
/// depends on which physical assembly each type happens to be in, so both framework directories
/// are enumerated in a deterministic order.
/// The shared-framework files are not copied next to the test assembly, so they are resolved from
/// the runtime directory of the loaded framework.
/// </summary>
internal static class CrudConsumerFrameworkClosure
{
    internal static IEnumerable<string> SharedFrameworkAssemblies()
    {
        var directories = new List<string>();
        var aspNetCoreDirectory = Path.GetDirectoryName(
            typeof(Microsoft.AspNetCore.Http.HttpContext).Assembly.Location);
        if (!string.IsNullOrEmpty(aspNetCoreDirectory))
        {
            directories.Add(aspNetCoreDirectory);
        }

        var baseDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (!string.IsNullOrEmpty(baseDirectory) && !directories.Contains(baseDirectory))
        {
            directories.Add(baseDirectory);
        }

        foreach (var directory in directories)
        {
            foreach (var path in Directory
                         .EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                yield return path;
            }
        }
    }
}
