using System;

namespace CrestCreates.Aop.Abstractions;

public static class ServiceProviderAccessorExtensions
{
    public static T? ResolveService<T>(this IServiceProviderAccessor? accessor) where T : class
    {
        return accessor?.ServiceProvider?.GetService(typeof(T)) as T;
    }
}
