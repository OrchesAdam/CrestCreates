using System;
using CrestCreates.Application.Contracts.Interfaces;
using CrestCreates.Security.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CrestCreates.Infrastructure.Authorization;

public static class IdentityAuthenticationServiceCollectionExtensions
{
    public static IServiceCollection AddCrestIdentityAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.TryAddSingleton(configuration);
        services.AddOptions<IdentityAuthenticationOptions>()
            .Configure<IConfiguration>((options, finalConfiguration) =>
                Apply(finalConfiguration.GetSection(IdentityAuthenticationOptions.SectionName), options))
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<IdentityAuthenticationOptions>>(
            serviceProvider => new ConfigurationChangeTokenSource<IdentityAuthenticationOptions>(
                Options.DefaultName,
                serviceProvider.GetRequiredService<IConfiguration>().GetSection(IdentityAuthenticationOptions.SectionName)));
        services.AddSingleton<IValidateOptions<IdentityAuthenticationOptions>, ValidateIdentityAuthenticationOptions>();

        services.TryAddSingleton<IPasswordPolicyValidator, PasswordPolicyValidator>();
        services.TryAddScoped<IIdentityClaimsBuilder, IdentityClaimsBuilder>();

        return services;
    }

    private static void Apply(IConfigurationSection section, IdentityAuthenticationOptions options)
    {
        options.MinPasswordLength = ReadInt(section, nameof(options.MinPasswordLength), options.MinPasswordLength);
        options.RequireDigit = ReadBool(section, nameof(options.RequireDigit), options.RequireDigit);
        options.RequireLowercase = ReadBool(section, nameof(options.RequireLowercase), options.RequireLowercase);
        options.RequireUppercase = ReadBool(section, nameof(options.RequireUppercase), options.RequireUppercase);
        options.RequireNonAlphanumeric = ReadBool(section, nameof(options.RequireNonAlphanumeric), options.RequireNonAlphanumeric);
        options.MaxAccessFailedCount = ReadInt(section, nameof(options.MaxAccessFailedCount), options.MaxAccessFailedCount);
        options.LockoutMinutes = ReadInt(section, nameof(options.LockoutMinutes), options.LockoutMinutes);
    }

    private static ValidateOptionsResult ValidateOptions(IdentityAuthenticationOptions options, string sectionPath)
    {
        var failures = new System.Collections.Generic.List<string>();
        if (options.MinPasswordLength is < 8 or > 128)
        {
            failures.Add($"Configuration key '{sectionPath}:{nameof(options.MinPasswordLength)}' must be between 8 and 128.");
        }

        if (options.MaxAccessFailedCount <= 0)
        {
            failures.Add($"Configuration key '{sectionPath}:{nameof(options.MaxAccessFailedCount)}' must be positive.");
        }

        if (options.LockoutMinutes <= 0)
        {
            failures.Add($"Configuration key '{sectionPath}:{nameof(options.LockoutMinutes)}' must be positive.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static int ReadInt(IConfigurationSection section, string key, int defaultValue)
    {
        var value = section[key];
        if (value is null)
        {
            return defaultValue;
        }

        return int.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Configuration key '{section.Path}:{key}' contains an invalid value.");
    }

    private static bool ReadBool(IConfigurationSection section, string key, bool defaultValue)
    {
        var value = section[key];
        if (value is null)
        {
            return defaultValue;
        }

        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Configuration key '{section.Path}:{key}' contains an invalid value.");
    }

    private sealed class ValidateIdentityAuthenticationOptions : IValidateOptions<IdentityAuthenticationOptions>
    {
        public ValidateOptionsResult Validate(string? name, IdentityAuthenticationOptions options) =>
            name is null || name == Options.DefaultName
                ? ValidateOptions(options, IdentityAuthenticationOptions.SectionName)
                : ValidateOptionsResult.Skip;
    }
}
