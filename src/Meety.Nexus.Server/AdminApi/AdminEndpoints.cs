using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;

namespace Meety.Nexus.Server.AdminApi;

public static class AdminEndpoints
{
    /// <summary>Attempts to sign in or to use a setup link, per address.</summary>
    internal const string SignIn = "admin-sign-in";

    private const int SignInsPerMinute = 10;

    internal static void AddAdminLimits(this IServiceCollection services) => services.Configure<RateLimiterOptions>(limiter =>
        limiter.AddPolicy(SignIn, context => RequestLimits.PerMinute(RequestLimits.Network(context.Connection.RemoteIpAddress), SignInsPerMinute)));

    internal static void MapAdminEndpoints(this WebApplication app)
    {
        RouteGroupBuilder api = app.MapGroup(Entrances.AdministrationPath + "/v1")
            .At(Entrance.Local | Entrance.Admin)
            .RequireAuthorization(new AuthorizationPolicyBuilder(LocalOperatorSignIn.SchemeName, AdministratorSignIn.SchemeName).RequireAuthenticatedUser().Build());
        api.ProducesProblem(StatusCodes.Status401Unauthorized);
        api.MapSessionEndpoints();
        api.MapUserEndpoints();
        api.MapInvitationEndpoints();
        api.MapOperationEndpoints();
        api.MapFileEndpoints();
        api.MapJobEndpoints();
        api.MapAdministratorEndpoints();
        api.MapSettingsEndpoints();
    }

    /// <summary>Who administers always comes from the sign-in, never from the content of a request.</summary>
    internal static Actor Actor(this HttpContext context) =>
        context.Features.Get<Actor>() ?? throw new InvalidOperationException("The endpoint needs a signed-in administrator.");
}
