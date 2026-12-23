using Meety.Nexus.Server.Administration;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>What administrators decide for the whole installation.</summary>
public static class SettingsEndpoints
{
    internal static void MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/settings", async (InstallationDefaults defaults, CancellationToken cancellationToken) =>
                TypedResults.Ok(await defaults.GetAsync(cancellationToken).ConfigureAwait(false)))
            .WithName("InstallationSettings").WithSummary("The defaults of the installation");
        api.MapPut("/settings", async (InstallationDefaultsInfo wanted, InstallationDefaults defaults, HttpContext context) =>
                TypedResults.Ok(await defaults.ChangeAsync(context.Actor(), wanted, context.RequestAborted).ConfigureAwait(false)))
            .WithName("ChangeInstallationSettings").WithSummary("Change the defaults of the installation")
            .WithDescription("They apply to accounts made from now on. Existing accounts keep their own choices.");
    }
}
