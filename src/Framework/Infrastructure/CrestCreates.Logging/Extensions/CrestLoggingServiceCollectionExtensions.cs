using CrestCreates.Logging.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CrestCreates.Logging.Extensions;

public static class CrestLoggingServiceCollectionExtensions
{
    private static readonly ServiceDescriptor HostConfigurationDefaults =
        ServiceDescriptor.Singleton<IConfigureOptions<CrestLoggingOptions>, ConfigurationBinding>();

    public static IServiceCollection AddCrestLogging(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        AddConfigurationOptions(services);
        services.Remove(HostConfigurationDefaults);
        services.AddSingleton<IConfigureOptions<CrestLoggingOptions>, ConfigurationBinding>();
        services.TryAddSingleton<IHttpContextAccessor, HttpContextAccessor>();

        return services;
    }

    public static IServiceCollection AddCrestLogging(
        this IServiceCollection services,
        Action<CrestLoggingOptions> configure)
    {
        services.AddOptions<CrestLoggingOptions>().Configure(configure);
        services.TryAddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        return services;
    }

    internal static void AddCrestLoggingHostDefaults(this IServiceCollection services)
    {
        AddConfigurationOptions(services);
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IConfigureOptions<CrestLoggingOptions>) &&
            descriptor.ImplementationType == typeof(ConfigurationBinding)))
        {
            // Standalone hosts layer configuration under their option callbacks. An explicit
            // AddCrestLogging(configuration) instead binds at its position in the registration order.
            services.Insert(0, HostConfigurationDefaults);
        }
    }

    private static void AddConfigurationOptions(IServiceCollection services)
    {
        services.AddOptions<CrestLoggingOptions>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IOptionsChangeTokenSource<CrestLoggingOptions>, ConfigurationReload>());
    }

    private sealed class ConfigurationBinding : ConfigureNamedOptions<CrestLoggingOptions>
    {
        public ConfigurationBinding(IConfiguration configuration)
            : base(Microsoft.Extensions.Options.Options.DefaultName, options => options.Read(configuration))
        {
        }
    }

    private sealed class ConfigurationReload : ConfigurationChangeTokenSource<CrestLoggingOptions>
    {
        public ConfigurationReload(IConfiguration configuration)
            : base(Microsoft.Extensions.Options.Options.DefaultName, configuration.GetSection(CrestLoggingOptions.SectionName))
        {
        }
    }
}
