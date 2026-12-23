using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Meety.Nexus.Server.Discovery;

/// <summary><c>/.well-known/meety-nexus</c>: what a client asks before anything else. Open to everyone and to
/// pages of other origins; it says nothing about users.</summary>
public static class DiscoveryEndpoints
{
    public const int MaxAgeSeconds = 300;

    public static IEndpointRouteBuilder MapDiscoveryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapMethods(DiscoveryDocument.Path, [HttpMethods.Get, HttpMethods.Head], (DiscoveryAnswer answer, HttpContext context) =>
        {
            Pages.Share(context, MaxAgeSeconds);
            IHeaderDictionary headers = context.Response.Headers;
            headers.ETag = answer.ETag;
            headers.AccessControlAllowOrigin = "*";
            return context.Request.GetTypedHeaders().IfNoneMatch.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(new EntityTagHeaderValue(answer.ETag), useStrongComparison: false))
                ? Results.StatusCode(StatusCodes.Status304NotModified)
                : Results.Bytes(answer.Body, "application/json");
        }).At(Entrance.Client | Entrance.Local).AllowAnonymous();
        return endpoints;
    }

    internal static void AddDiscovery(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<DiscoveryOptions>, DiscoveryOptionsValidator>();
        services.AddOptions<DiscoveryOptions>().Bind(configuration.GetSection(DiscoveryOptions.SectionName));
        services.AddSingleton<DiscoveryAnswer>();
    }
}
