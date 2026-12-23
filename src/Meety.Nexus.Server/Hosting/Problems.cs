using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Errors as ProblemDetails. The <c>type</c> is part of the API and never changes its
/// meaning; the texts may.</summary>
public static class Problems
{
    private const string Prefix = "urn:meety-nexus:";

    public const string SignInRequired = Prefix + "sign-in-required";
    public const string ForeignOrigin = Prefix + "foreign-origin";
    public const string TooManyRequests = Prefix + "too-many-requests";
    public const string TooManyStreams = Prefix + "too-many-streams";
    public const string Busy = Prefix + "busy";
    public const string Unavailable = Prefix + "unavailable";
    public const string ResultUnknown = Prefix + "result-unknown";
    public const string InvalidName = Prefix + "invalid-name";
    public const string InvalidSearch = Prefix + "invalid-search";
    public const string CodeNotValid = Prefix + "code-not-valid";
    public const string AlreadySignedIn = Prefix + "already-signed-in";
    public const string DeviceNotFound = Prefix + "device-not-found";
    public const string LoginNameTaken = Prefix + "login-name-taken";
    public const string UserNotFound = Prefix + "user-not-found";
    public const string UserDisabled = Prefix + "user-disabled";
    public const string WrongPassword = Prefix + "wrong-password";
    public const string InvalidPassword = Prefix + "invalid-password";
    public const string ConfirmationRequired = Prefix + "confirmation-required";
    public const string AdministratorNotFound = Prefix + "administrator-not-found";
    public const string AdministrationOff = Prefix + "administration-off";
    public const string InvalidSettings = Prefix + "invalid-settings";
    public const string InvalidCall = Prefix + "invalid-call";
    public const string CallNotFound = Prefix + "call-not-found";
    public const string CallMovedOn = Prefix + "call-moved-on";
    public const string InACall = Prefix + "in-a-call";
    public const string OnAnotherDevice = Prefix + "on-another-device";
    public const string HistoryChanged = Prefix + "history-changed";
    public const string InvalidToken = Prefix + "invalid-token";
    public const string InvalidEmail = Prefix + "invalid-email";
    public const string EmailTaken = Prefix + "email-taken";
    public const string InvalidPicture = Prefix + "invalid-picture";
    public const string PictureNotFound = Prefix + "picture-not-found";
    public const string NoFreeMeeting = Prefix + "no-free-meeting";
    public const string SwitchedOff = Prefix + "switched-off";
    public const string InvalidMeeting = Prefix + "invalid-meeting";
    public const string EmailRequired = Prefix + "email-required";
    public const string RequestIdReused = Prefix + "request-id-reused";
    public const string ProviderNotFound = Prefix + "provider-not-found";
    public const string InvalidRegistration = Prefix + "invalid-registration";
    public const string RegistrationTaken = Prefix + "registration-taken";
    public const string InvitationNotFound = Prefix + "invitation-not-found";
    public const string InvitationUsed = Prefix + "invitation-used";
    public const string InvalidExpiry = Prefix + "invalid-expiry";
    public const string ConversationNotFound = Prefix + "conversation-not-found";
    public const string InvalidConversation = Prefix + "invalid-conversation";
    public const string InvalidMessage = Prefix + "invalid-message";
    public const string MessageNotFound = Prefix + "message-not-found";
    public const string OwnersOnly = Prefix + "owners-only";
    public const string DirectConversation = Prefix + "direct-conversation";
    public const string TooManyMembers = Prefix + "too-many-members";
    public const string NotTheAuthor = Prefix + "not-the-author";
    public const string NestedThread = Prefix + "nested-thread";
    public const string PersonRemoved = Prefix + "person-removed";
    public const string ClientTooOld = Prefix + "client-too-old";
    public const string JobRunning = Prefix + "job-running";
    public const string JobNotFound = Prefix + "job-not-found";
    public const string EditConflict = Prefix + "edit-conflict";
    public const string PreconditionRequired = Prefix + "precondition-required";
    public const string InvalidReaction = Prefix + "invalid-reaction";
    public const string TooManyReactions = Prefix + "too-many-reactions";
    public const string InvalidAttachment = Prefix + "invalid-attachment";
    public const string AttachmentNotFound = Prefix + "attachment-not-found";
    public const string AttachmentLost = Prefix + "attachment-lost";
    public const string AttachmentRefused = Prefix + "attachment-refused";
    public const string TooManyAttachments = Prefix + "too-many-attachments";
    public const string FileTooLarge = Prefix + "file-too-large";
    public const string QuotaExceeded = Prefix + "quota-exceeded";
    public const string StorageFull = Prefix + "storage-full";
    public const string FilesUnavailable = Prefix + "files-unavailable";

    public static ProblemHttpResult Create(int status, string type, string title) =>
        TypedResults.Problem(statusCode: status, type: type, title: title);

    /// <summary>A request in a form that this server no longer knows. <c>discovery</c> says where the client learns
    /// what fits and where an update comes from.</summary>
    public static ProblemHttpResult TooOld() =>
        TypedResults.Problem(statusCode: StatusCodes.Status410Gone, type: ClientTooOld, title: "Update Nexus.",
            extensions: new Dictionary<string, object?> { ["discovery"] = Discovery.DiscoveryDocument.Path });

    internal static void AddProblems(this IServiceCollection services)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            if (context.ProblemDetails.Status == StatusCodes.Status401Unauthorized)
            {
                (context.ProblemDetails.Type, context.ProblemDetails.Title) = (SignInRequired, "Sign in first.");
            }
        });
        services.AddSingleton<IProblemDetailsWriter, AlwaysInTheApi>(); // After the ordinary one, so only if that does not write.
        services.AddExceptionHandler<StorageProblems>();

        // The same answer in every environment; otherwise development reports bad input as a crash.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
            options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });
    }

    /// <summary>The ordinary writer is silent if the request asks for something else, such as an event stream. But
    /// clients decide by the <c>type</c>: without it they cannot tell our refusal from one of a proxy.</summary>
    private sealed class AlwaysInTheApi(IOptions<ProblemDetailsOptions> options) : IProblemDetailsWriter
    {
        public bool CanWrite(ProblemDetailsContext context) =>
            context.HttpContext.Request.Path.StartsWithSegments("/api", StringComparison.Ordinal)
            || context.HttpContext.Request.Path.StartsWithSegments("/admin", StringComparison.Ordinal);

        public ValueTask WriteAsync(ProblemDetailsContext context)
        {
            int status = context.ProblemDetails.Status ??= context.HttpContext.Response.StatusCode;
            context.ProblemDetails.Title ??= ReasonPhrases.GetReasonPhrase(status);
            context.ProblemDetails.Extensions.TryAdd("traceId", Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);
            options.Value.CustomizeProblemDetails?.Invoke(context);
            return new(context.HttpContext.Response.WriteAsJsonAsync(
                context.ProblemDetails, options: null, "application/problem+json", context.HttpContext.RequestAborted));
        }
    }

    /// <summary>A database that is busy or away is no mistake of the server, and neither is a device
    /// that was removed meanwhile.</summary>
    private sealed class StorageProblems : IExceptionHandler
    {
        public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
        {
            if (exception is SignedOutException)
            {
                await Create(StatusCodes.Status401Unauthorized, SignInRequired, "Sign in first.").ExecuteAsync(httpContext).ConfigureAwait(false);
                return true;
            }

            if (exception is ConfirmationRequiredException)
            {
                await Create(StatusCodes.Status403Forbidden, ConfirmationRequired, "Enter your password again.").ExecuteAsync(httpContext).ConfigureAwait(false);
                return true;
            }

            (string Type, string Title)? problem = exception switch
            {
                ChangeRefusedException { Refusal: ChangeRefusal.Busy } => (Busy, "Busy. Try again."),
                ChangeRefusedException => (Unavailable, "Not available at the moment. Try again."),
                ChangeUncertainException => (ResultUnknown, "It is not known whether this was saved. Check before trying again."),
                _ when Unreachable(exception) => (Unavailable, "Not available at the moment. Try again."),
                _ => null,
            };
            if (problem is null)
            {
                return false;
            }

            if (problem.Value.Type != ResultUnknown)
            {
                httpContext.Response.Headers.RetryAfter = "1";
            }

            await Create(StatusCodes.Status503ServiceUnavailable, problem.Value.Type, problem.Value.Title).ExecuteAsync(httpContext).ConfigureAwait(false);
            return true;
        }

        private static bool Unreachable(Exception? exception) =>
            exception is not null && (exception is NpgsqlException and not PostgresException
                || exception is PostgresException { SqlState: ['5', '7', 'P', ..] or ['0', '8', ..] }
                || Unreachable(exception.InnerException));
    }
}
