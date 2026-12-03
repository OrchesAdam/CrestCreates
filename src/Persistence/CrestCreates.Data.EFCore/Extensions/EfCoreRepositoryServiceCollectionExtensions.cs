using System;
using System.Runtime.CompilerServices;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.Domain.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace CrestCreates.Data.EFCore.Extensions;

/// <summary>
/// EF Core repository registrations. The open generic descriptors require dynamic code, so the
/// registration is the composition-time boundary between EF-backed JIT hosts and NativeAOT hosts.
/// </summary>
public static class EfCoreRepositoryServiceCollectionExtensions
{
    public static IServiceCollection AddCrestEfCoreRepositories(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        EnsureDynamicCodeAvailable(RuntimeFeature.IsDynamicCodeSupported);

        services.AddScoped(typeof(IRepository<,>), typeof(DomainRepositoryAdapter<,>));
        services.AddScoped(typeof(ICrestRepositoryBase<,>), typeof(EfCoreRepository<,>));
        return services;
    }

    internal static void EnsureDynamicCodeAvailable(bool dynamicCodeSupported)
    {
        if (!dynamicCodeSupported)
        {
            throw new NotSupportedException(
                "EF Core persistence is JIT-only: runtime model building, migrations and open generic "
                + "repositories require dynamic code, so an EF-backed host cannot start under NativeAOT. "
                + "Publish EF hosts as JIT or trimmed; NativeAOT-verified hosts use closed fixture repositories.");
        }
    }
}
