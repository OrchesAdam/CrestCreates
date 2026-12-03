using CrestCreates.Aop.Abstractions;
using CrestCreates.Caching.Abstractions;
using CrestCreates.MultiTenancy.Abstract;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rougamo;
using Rougamo.Context;

namespace CrestCreates.Caching.Interceptors;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public class CacheMoAttribute : AsyncMoAttribute
{
    private readonly string _prefix;
    private readonly int _expirationMinutes;
    public int Order => InterceptorOrders.Cache;

    public CacheMoAttribute(string prefix, int expirationMinutes = 0)
    {
        _prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
        _expirationMinutes = expirationMinutes;
    }

    public override async ValueTask OnEntryAsync(MethodContext context)
    {
        try
        {
            var cacheOptions = ResolveService<IOptions<CacheOptions>>(context)?.Value;
            if (cacheOptions?.Enabled != true)
            {
                return;
            }

            var cache = ResolveService<ICrestCacheService>(context);
            if (cache == null)
            {
                var logger = ResolveService<ILogger<CacheMoAttribute>>(context);
                logger?.LogWarning("ICrestCacheService 未注册，跳过缓存");
                return;
            }

            var keyGenerator = ResolveService<ICrestCacheKeyGenerator>(context);
            if (keyGenerator == null)
            {
                var logger = ResolveService<ILogger<CacheMoAttribute>>(context);
                logger?.LogWarning("ICrestCacheKeyGenerator 未注册，跳过缓存");
                return;
            }

            var tenantId = ResolveService<ICurrentTenant>(context)?.Id;
            var cachedValue = string.IsNullOrWhiteSpace(tenantId)
                ? await cache.GetAsync<object>(_prefix, context.Arguments!)
                : await cache.GetAsync<object>(_prefix, tenantId, context.Arguments!);
            if (cachedValue != null)
            {
                context.ReturnValue = cachedValue;
            }
        }
        catch (Exception exception)
        {
            var logger = ResolveService<ILogger<CacheMoAttribute>>(context);
            logger?.LogWarning(exception, "缓存读取失败");
        }
    }

    private static T? ResolveService<T>(MethodContext context) where T : class
    {
        return (context.Target as IServiceProviderAccessor).ResolveService<T>();
    }

    public override async ValueTask OnSuccessAsync(MethodContext context)
    {
        try
        {
            var cacheOptions = ResolveService<IOptions<CacheOptions>>(context)?.Value;
            if (cacheOptions?.Enabled != true)
            {
                return;
            }

            var cache = ResolveService<ICrestCacheService>(context);
            if (cache == null)
            {
                return;
            }

            if (context.ReturnValue != null)
            {
                var expiration = _expirationMinutes > 0 
                    ? TimeSpan.FromMinutes(_expirationMinutes) 
                    : cacheOptions.DefaultExpiration;
                var tenantId = ResolveService<ICurrentTenant>(context)?.Id;

                if (string.IsNullOrWhiteSpace(tenantId))
                {
                    await cache.SetAsync(_prefix, context.ReturnValue, expiration, context.Arguments!);
                }
                else
                {
                    await cache.SetAsync(_prefix, tenantId, context.ReturnValue, expiration, context.Arguments!);
                }
            }
        }
        catch (Exception exception)
        {
            var logger = ResolveService<ILogger<CacheMoAttribute>>(context);
            logger?.LogWarning(exception, "缓存写入失败");
        }
    }

    public override ValueTask OnExceptionAsync(MethodContext context)
    {
        return ValueTask.CompletedTask;
    }
}
