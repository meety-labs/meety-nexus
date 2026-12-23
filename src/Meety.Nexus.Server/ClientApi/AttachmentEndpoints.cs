using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Messaging;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Files in conversations: uploaded first, then sent with a message, and downloaded by the members who see it.</summary>
public static class AttachmentEndpoints
{
    /// <param name="Id">Stays the same.</param>
    /// <param name="Name">As uploaded, cleaned: no folders, no control characters, at most 255 characters.</param>
    /// <param name="ContentType">What the server found or the client declared; `application/octet-stream` if unknown. Pictures are
    /// only of the types that browsers show safely.</param>
    /// <param name="Size">In bytes.</param>
    /// <param name="Width">Of a picture, in pixels, if known.</param>
    /// <param name="Height">Of a picture, in pixels, if known.</param>
    /// <param name="Available">`false` once the file was lost: show that something was there, without a link.</param>
    /// <param name="Inline">`true` if the browser shows it with `inline=true`: pictures, and sound and video of types that browsers
    /// play. Others only come as a download.</param>
    /// <param name="LocationRemoved">Only in the answer to an upload: `true` if it is a photo whose location was removed, or that had
    /// none; `false` if it was kept, because the own setting is off or the file is no JPEG, PNG or WebP that the server can read.</param>
    public sealed record AttachmentItem(
        Guid Id, string Name, string ContentType, long Size, int? Width, int? Height, bool Available, bool Inline, bool? LocationRemoved = null);

    internal static void MapAttachmentEndpoints(this RouteGroupBuilder conversations)
    {
        RouteGroupBuilder files = conversations.MapGroup("/{id:guid}/attachments").AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<Attachments>().IsOn
                ? await next(context).ConfigureAwait(false)
                : OwnAccountEndpoints.Off("Files are switched off."));
        files.ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The server takes small bodies only. An upload counts its bytes itself and stops at the limit, with an answer that
        // tells why.
        files.MapPost(string.Empty, UploadAsync).RequireRateLimiting(ClientLimits.Uploads).WithMetadata(new DisableRequestSizeLimitAttribute())
            .WithName("UploadAttachment").WithSummary("Upload a file to send in the conversation")
            .WithDescription("The body is the file itself, with its type as `Content-Type`, and `name` its name. Send it with a message by "
                + "its ID soon: files not sent are removed after a while. Until then only the own user sees it. It counts towards the own quota from the start of the upload.")
            .AcceptsBytes("The file itself.")
            .Produces<AttachmentItem>(StatusCodes.Status201Created).NamesCreated("The address of the file, to download it.").ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status507InsufficientStorage);
        files.MapGet("/{attachment:guid}", DownloadAsync).WithName("Attachment").WithSummary("Download a file")
            .WithDescription("Of a message that the own user sees, or an own upload not sent yet. Ranges are supported. It comes as a "
                + "download; with `inline` pictures, sound and video come to be shown or played. A lost file answers 410.")
            .ProducesBytes()
            .ProducesProblem(StatusCodes.Status410Gone);
        files.MapDelete("/{attachment:guid}", RemoveAsync).WithName("RemoveAttachment").WithSummary("Take back an upload not sent yet")
            .WithDescription("Files of sent messages go with their message.")
            .Produces(StatusCodes.Status204NoContent);
    }

    internal static AttachmentItem Item(AttachmentView file) =>
        new(file.Id, file.Name, file.ContentType, file.Size, file.Width, file.Height, file.Available, AttachmentContent.MayShowInline(file.ContentType),
            file.LocationRemoved);

    private static async Task<IResult> UploadAsync(Guid id, string? name, Attachments attachments, LinkGenerator links, HttpContext context)
    {
        if (AttachmentContent.CleanName(name) is not { } clean)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidAttachment, "Give the `name` of the file.");
        }

        HttpRequest request = context.Request;
        (ConversationOutcome outcome, AttachmentView? file, string? refusal) = await attachments.UploadAsync(
            context.Device(), id, clean, request.ContentType, request.ContentLength, request.Body, context.RequestAborted).ConfigureAwait(false);
        return file is null
            ? ConversationProblems.Refused(outcome, refusal)
            : TypedResults.Created(links.GetPathByName(context, "Attachment", new { id, attachment = file.Id }), Item(file));
    }

    private static async Task<IResult> DownloadAsync(Guid id, Guid attachment, bool? inline, Attachments attachments, HttpContext context)
    {
        (ConversationOutcome outcome, AttachmentDownload? file) = await attachments.OpenAsync(context.Device(), id, attachment, context.RequestAborted)
            .ConfigureAwait(false);
        if (file is null)
        {
            return ConversationProblems.Refused(outcome);
        }

        // The bytes of an ID never change.
        Pages.Keep(context);
        Pages.File(context);
        EntityTagHeaderValue? tag = file.Sha256.Length == 0 ? null : new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(file.Sha256)}\"");
        if (inline == true && file.MayShowInline)
        {
            context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = file.Name }.ToString();
            return TypedResults.File(file.Content, file.ContentType, entityTag: tag, enableRangeProcessing: true);
        }

        return TypedResults.File(file.Content, file.ContentType, file.Name, entityTag: tag, enableRangeProcessing: true);
    }

    private static async Task<IResult> RemoveAsync(Guid id, Guid attachment, Attachments attachments, HttpContext context)
    {
        ConversationOutcome outcome = await attachments.RemoveUnsentAsync(context.Device(), id, attachment, context.RequestAborted).ConfigureAwait(false);
        return outcome == ConversationOutcome.Done ? TypedResults.NoContent() : ConversationProblems.Refused(outcome);
    }
}
