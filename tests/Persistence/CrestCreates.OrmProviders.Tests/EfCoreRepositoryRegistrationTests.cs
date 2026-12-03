using System;
using CrestCreates.Data.EFCore.Extensions;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.Domain.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrestCreates.OrmProviders.Tests;

public class EfCoreRepositoryRegistrationTests
{
    [Fact]
    public void AddCrestEfCoreRepositories_Registers_Closed_Descriptors_Only()
    {
        var services = new ServiceCollection();

        var result = services.AddCrestEfCoreRepositories();

        Assert.Same(services, result);
        Assert.Equal(2, services.Count);
        AssertScopedOpenGeneric(services, typeof(IRepository<,>), typeof(DomainRepositoryAdapter<,>));
        AssertScopedOpenGeneric(services, typeof(ICrestRepositoryBase<,>), typeof(EfCoreRepository<,>));
    }

    [Fact]
    public void EnsureDynamicCodeAvailable_Rejects_NativeAot_Hosts()
    {
        var exception = Assert.Throws<NotSupportedException>(() =>
            EfCoreRepositoryServiceCollectionExtensions.EnsureDynamicCodeAvailable(dynamicCodeSupported: false));

        Assert.Contains("JIT-only", exception.Message, StringComparison.Ordinal);
        Assert.Contains("NativeAOT", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureDynamicCodeAvailable_Allows_Jit_Hosts()
    {
        EfCoreRepositoryServiceCollectionExtensions.EnsureDynamicCodeAvailable(dynamicCodeSupported: true);
    }

    [Fact]
    public void AddCrestEfCoreRepositories_Rejects_Null_Services()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ((IServiceCollection)null!).AddCrestEfCoreRepositories());
    }

    private static void AssertScopedOpenGeneric(
        ServiceCollection services,
        Type openServiceType,
        Type expectedImplementationType)
    {
        var descriptor = Assert.Single(services, d => d.ServiceType == openServiceType);
        Assert.Equal(expectedImplementationType, descriptor.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }
}
