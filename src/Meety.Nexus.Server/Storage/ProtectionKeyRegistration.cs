using Microsoft.AspNetCore.DataProtection;

namespace Meety.Nexus.Server.Storage;

public static class ProtectionKeyRegistration
{
    /// <summary>Encryption with the keys in the database. The sign-in adds the framework's data protection as well, and
    /// what replaces parts of it has to come afterwards.</summary>
    public static IServiceCollection AddProtectionKeys(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddSingleton<ProtectionKeys>();
        services.AddSingleton<IDataProtectionProvider>(provider => provider.GetRequiredService<ProtectionKeys>());

        // While starting, the framework would create a key of its own in the home folder.
        foreach (ServiceDescriptor early in services
            .Where(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Assembly == typeof(DataProtectionOptions).Assembly).ToList())
        {
            services.Remove(early);
        }

        return services;
    }
}
