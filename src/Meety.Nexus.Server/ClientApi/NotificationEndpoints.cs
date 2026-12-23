using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Notifications;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Lets the server wake this device for calls and new messages while it is not listening, for example a closed browser.</summary>
public static class NotificationEndpoints
{
    /// <param name="Id">Stable; it goes into the path to register.</param>
    /// <param name="Options">What the client needs to register, for example <c>applicationServerKey</c> for <c>web-push</c>.</param>
    /// <param name="Registered">This device has a registration.</param>
    public sealed record NotificationProviderAnswer(string Id, IReadOnlyDictionary<string, string> Options, bool Registered);

    /// <param name="Providers">The providers that the operator has switched on; often none.</param>
    public sealed record NotificationsAnswer(IReadOnlyList<NotificationProviderAnswer> Providers);

    /// <param name="Conversations">The newest first, at most 20. Empty if nothing has come since the device was last connected.</param>
    public sealed record NewsAnswer(IReadOnlyList<ConversationNews> Conversations);

    /// <param name="Registration">In the provider's format; for <c>web-push</c> the browser's <c>PushSubscription</c> as JSON.</param>
    public sealed record RegisterRequest(JsonElement Registration);

    internal static void MapNotificationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/devices/current/notifications", ListAsync).WithName("Notifications").WithSummary("The ways to wake this device");
        api.MapPut("/devices/current/notifications/{provider}", RegisterAsync).WithName("RegisterNotifications")
            .WithSummary("Wake this device for calls and messages")
            .WithDescription("Replaces an earlier registration for the provider. The same registration again changes nothing.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        api.MapGet("/devices/current/news", async (MessageNews news, HttpContext context) =>
                new NewsAnswer(await news.ForAsync(context.Device(), context.RequestAborted).ConfigureAwait(false)))
            .WithName("News").WithSummary("New messages from others since this device was last connected")
            .WithDescription("For a woken device that shows a notification: per conversation the sender of the newest message and how many, "
                + "never text, file names or names of groups. Messages read on another device, deleted ones and those older than a day do not count. "
                + "Changes nothing.");
        api.MapDelete("/devices/current/notifications/{provider}", RemoveAsync).WithName("RemoveNotifications")
            .WithSummary("Stop waking this device")
            .WithDescription("Also for a provider that is switched off.")
            .Produces(StatusCodes.Status204NoContent);
    }

    private static async Task<NotificationsAnswer> ListAsync(NotificationProviders providers, NotificationService notifications, HttpContext context)
    {
        string[] registered = await notifications.RegisteredAsync(context.Device(), context.RequestAborted).ConfigureAwait(false);
        return new NotificationsAnswer([.. providers.All.OrderBy(provider => provider.Id, StringComparer.Ordinal)
            .Select(provider => new NotificationProviderAnswer(provider.Id, provider.ClientOptions, registered.Contains(provider.Id)))]);
    }

    private static async Task<IResult> RegisterAsync(string provider, RegisterRequest request, NotificationService notifications, HttpContext context) =>
        await notifications.SaveAsync(context.Device(), provider, request.Registration, context.RequestAborted).ConfigureAwait(false) switch
        {
            Registering.Saved => TypedResults.NoContent(),
            Registering.UnknownProvider => Problems.Create(StatusCodes.Status404NotFound, Problems.ProviderNotFound, "This way of notifying is not switched on."),
            Registering.Invalid => Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidRegistration, "The registration cannot be used."),
            _ => Problems.Create(StatusCodes.Status409Conflict, Problems.RegistrationTaken, "Another device has this registration. Make a new one."),
        };

    private static async Task<IResult> RemoveAsync(string provider, NotificationService notifications, HttpContext context)
    {
        await notifications.RemoveAsync(context.Device(), provider, context.RequestAborted).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
