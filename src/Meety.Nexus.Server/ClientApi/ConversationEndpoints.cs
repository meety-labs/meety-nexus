using System.Globalization;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Messaging;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Private conversations between users and their messages. Only members see a conversation; to everybody else it
/// does not exist.</summary>
public static class ConversationEndpoints
{
    /// <param name="Id">Stays the same.</param>
    /// <param name="Kind">`direct` (two users, always the same) or `group`. Clients show other kinds that they do not know as not supported.</param>
    /// <param name="Name">Of a group; `null` if it has none. Then the others name it.</param>
    /// <param name="Others">Up to three other members, the earliest first.</param>
    /// <param name="Members">How many, with the own user.</param>
    /// <param name="Role">Of the own user.</param>
    /// <param name="Last">The newest message that the own user can see; `null` if there is none.</param>
    /// <param name="Unread">Messages of others after `readUpTo`, not deleted; at most 99.</param>
    /// <param name="ReadUpTo">The sequence up to which the own user has read, on any device.</param>
    /// <param name="Version">Grows with every change in the conversation.</param>
    /// <param name="ActiveAt">Of the newest message, or of the creation.</param>
    public sealed record ConversationItem(
        Guid Id, ConversationKind Kind, string? Name, IReadOnlyList<Person> Others, int Members, MemberRole Role, MessageItem? Last,
        int Unread, long ReadUpTo, long Version, DateTimeOffset ActiveAt);

    /// <param name="Conversations">The most recently active first.</param>
    /// <param name="Next">Pass it as `after` for the next page; `null` on the last one.</param>
    public sealed record ConversationsAnswer(IReadOnlyList<ConversationItem> Conversations, string? Next);

    /// <param name="Id">Stays the same.</param>
    /// <param name="Sequence">Its place in the conversation: 1, 2, 3 and so on. A page is in this order.</param>
    /// <param name="Author">`null` once the author's account was deleted.</param>
    /// <param name="Kind">`text`. Clients show other kinds that they do not know as not supported, so later kinds do not break them.</param>
    /// <param name="Text">Plain text, never markup; `null` once deleted. Empty if the message has only files.</param>
    /// <param name="EditedAt">Of the last edit.</param>
    /// <param name="DeletedAt">The message keeps its place without its text.</param>
    /// <param name="ChangedIn">The version of the conversation in which it last changed.</param>
    /// <param name="CreatedAt">When it was written.</param>
    /// <param name="ThreadId">For a reply: the message whose thread it is in. Threads have one level.</param>
    /// <param name="Replies">For a message of the conversation: how many replies its thread has, deleted ones not counted.</param>
    /// <param name="LastReplyAt">When the newest reply that is not deleted was written.</param>
    /// <param name="Reactions">Each emoji once, in the order in which it was first put on the message. Empty once deleted.</param>
    /// <param name="Attachments">Files, in the order of their upload. Empty once deleted.</param>
    /// <param name="ContentRevision">Grows only with the text and the files, and on deletion. An edit names the one it began from.</param>
    public sealed record MessageItem(
        Guid Id, long Sequence, Person? Author, MessageKind Kind, string? Text, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt,
        DateTimeOffset? DeletedAt, long ChangedIn, Guid? ThreadId, int Replies, DateTimeOffset? LastReplyAt, IReadOnlyList<ReactionItem> Reactions,
        IReadOnlyList<AttachmentEndpoints.AttachmentItem> Attachments, long ContentRevision);

    /// <param name="Emoji">One emoji, with its modifiers.</param>
    /// <param name="Count">How many members put it there.</param>
    /// <param name="Mine">Whether the own user did.</param>
    /// <param name="Users">The IDs of the first of them, at most 10, in the order in which they reacted.</param>
    public sealed record ReactionItem(string Emoji, int Count, bool Mine, IReadOnlyList<Guid> Users);

    /// <param name="Messages">Oldest first; messages of the conversation, without replies.</param>
    /// <param name="Complete">`false` if there are older messages: ask with `before` the oldest sequence.</param>
    /// <param name="Position">Where the changes after this page begin, for `changes?after=`. Keep it as it is.</param>
    public sealed record MessagesAnswer(IReadOnlyList<MessageItem> Messages, bool Complete, string Position);

    /// <param name="Root">The message of the thread as it is now, with its count of replies. It is in no page.</param>
    /// <param name="Messages">Oldest first.</param>
    /// <param name="Complete">`false` if there are older replies: ask with `before` the oldest sequence.</param>
    /// <param name="Position">Where the changes after this page begin, for `changes?after=`.</param>
    public sealed record RepliesAnswer(MessageItem Root, IReadOnlyList<MessageItem> Messages, bool Complete, string Position);

    /// <param name="Messages">In the order of the changes: messages of the conversation and replies (with `threadId`), deleted
    /// ones as deleted. Replace what is known by ID.</param>
    /// <param name="Position">Ask from here next time.</param>
    /// <param name="HasMore">Ask again from `position` now.</param>
    /// <param name="Reset">The view is another one, for example after clearing on another device: drop the messages of the
    /// conversation and read the newest page again. `messages` is empty then.</param>
    /// <param name="VisibleAfter">Messages up to this sequence are not visible to the own user.</param>
    public sealed record ChangesAnswer(IReadOnlyList<MessageItem> Messages, string Position, bool HasMore, bool Reset, long VisibleAfter);

    /// <param name="User">Who.</param>
    /// <param name="Role">`owner` or `member`.</param>
    /// <param name="JoinedAt">Of this membership.</param>
    public sealed record MemberItem(Person User, MemberRole Role, DateTimeOffset JoinedAt);

    /// <param name="Id">Stays the same.</param>
    /// <param name="Kind">`direct` or `group`.</param>
    /// <param name="Name">Of a group; `null` if it has none.</param>
    /// <param name="CreatedAt">When it was created.</param>
    /// <param name="History">What new members of a group can read: `joined` (what is written after they join) or `all`.</param>
    /// <param name="Role">Of the own user.</param>
    /// <param name="Members">The earliest first, with the own user.</param>
    /// <param name="VisibleAfter">The own user sees the messages after this sequence.</param>
    /// <param name="ReadUpTo">The sequence up to which the own user has read.</param>
    /// <param name="LastSequence">Of the newest message; 0 before the first.</param>
    /// <param name="Version">Grows with every change.</param>
    public sealed record ConversationAnswer(
        Guid Id, ConversationKind Kind, string? Name, HistoryRule History, MemberRole Role, IReadOnlyList<MemberItem> Members,
        long VisibleAfter, long ReadUpTo, long LastSequence, long Version, DateTimeOffset CreatedAt);

    /// <param name="Kind">`direct` or `group`.</param>
    /// <param name="With">For `direct`: the other user. Their conversation is opened if it exists.</param>
    /// <param name="Name">For `group`: optional, 1 to 64 characters.</param>
    /// <param name="Members">For `group`: the other users; the own user becomes owner. At most 100 with it, unless the operator chose another limit.</param>
    /// <param name="History">For `group`: `joined` (the default) or `all`.</param>
    public sealed record CreateConversationRequest(
        ConversationKind? Kind, Guid? With = null, string? Name = null, Guid[]? Members = null, HistoryRule? History = null);

    /// <param name="Name">New name, or `""` to remove it. Left out: unchanged.</param>
    /// <param name="History">For later members. Left out: unchanged.</param>
    public sealed record ChangeConversationRequest(string? Name = null, HistoryRule? History = null);

    /// <param name="Users">To add. Who is a member already stays as they are.</param>
    public sealed record AddMembersRequest(Guid[]? Users);

    /// <param name="Role">`owner` or `member`.</param>
    public sealed record ChangeMemberRequest(MemberRole? Role);

    /// <param name="RequestId">Chosen by the client; the same when it repeats the request.</param>
    /// <param name="Text">Plain text, 1 to 4000 characters after trimming; with files it may be empty or left out.</param>
    /// <param name="ThreadId">To reply in the thread of this message of the conversation. Omit it for the conversation itself.</param>
    /// <param name="Attachments">IDs of own uploads in this conversation that were not sent yet.</param>
    public sealed record SendRequest(Guid? RequestId, string? Text = null, Guid? ThreadId = null, IReadOnlyList<Guid>? Attachments = null);

    /// <param name="ThreadId">Typing in the thread of this message; omit it for the conversation itself.</param>
    public sealed record TypingRequest(Guid? ThreadId = null);

    /// <param name="Text">Plain text, 1 to 4000 characters after trimming; may be empty while the message has files.</param>
    /// <param name="Attachments">All files of the message afterwards: those left out go, new IDs are own uploads in this
    /// conversation that were not sent yet. Omit it to keep the files.</param>
    /// <param name="ExpectedContentRevision">The `contentRevision` of the message that the edit began from. Required; if the message
    /// has changed since, the edit is refused with `edit-conflict` and the message as it is now.</param>
    public sealed record EditRequest(string? Text, IReadOnlyList<Guid>? Attachments = null, long? ExpectedContentRevision = null);

    /// <param name="Emoji">One emoji, with its modifiers, such as a skin tone.</param>
    /// <param name="On">`true` to put it on the message, `false` to take it away.</param>
    public sealed record ReactRequest(string? Emoji, bool? On);

    /// <param name="UpTo">The sequence of the newest message that the user has seen.</param>
    public sealed record ReadRequest(long? UpTo);

    /// <param name="UpTo">The sequence of the newest message that the user has seen: newer ones stay.</param>
    public sealed record ClearRequest(long? UpTo);

    internal static void MapConversationEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder conversations = api.MapGroup("/conversations").AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<Conversations>().IsOn
                ? await next(context).ConfigureAwait(false)
                : OwnAccountEndpoints.Off("Messages are switched off."));
        conversations.ProducesProblem(StatusCodes.Status403Forbidden);

        conversations.MapGet(string.Empty, ListAsync).WithName("Conversations").WithSummary("The conversations of the own user")
            .WithDescription("The most recently active first, in pages. After an event `conversations` or `sync`, load the first page again.")
            .Produces<ConversationsAnswer>().ProducesProblem(StatusCodes.Status400BadRequest);
        conversations.MapPost(string.Empty, CreateAsync).RequireRateLimiting(ClientLimits.Conversations)
            .WithName("CreateConversation").WithSummary("Open the conversation with another user, or create a group")
            .WithDescription("A pair of users has one direct conversation: asking again answers 200 with the same one.")
            .Produces<ConversationAnswer>(StatusCodes.Status201Created).NamesCreated("The address of the conversation.").Produces<ConversationAnswer>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
        conversations.MapGet("/{id:guid}", GetAsync).WithName("Conversation").WithSummary("A conversation with its members")
            .Produces<ConversationAnswer>().ProducesProblem(StatusCodes.Status404NotFound);
        conversations.MapPatch("/{id:guid}", ChangeAsync).WithName("ChangeConversation").WithSummary("Rename a group, or change its history rule")
            .WithDescription("Owners only. The history rule applies to members who join later.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapDelete("/{id:guid}", DeleteConversationAsync).WithName("DeleteConversation").WithSummary("Delete a conversation for everybody")
            .WithDescription("Owners of a group, or either member of a direct conversation. Its messages, threads and reactions go with it; "
                + "the members get an event `conversations`. A direct conversation can be opened again afterwards, empty.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapPut("/{id:guid}/cleared", ClearAsync).WithName("ClearConversation").WithSummary("Clear the history for the own user")
            .WithDescription("Messages up to `upTo` and their threads are no longer shown to the own user, on all devices, and count as read; "
                + "the other members keep them. It only moves forward. Afterwards `visibleAfter` of the conversation is raised.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        conversations.MapPost("/{id:guid}/members", AddMembersAsync).WithName("AddMembers").WithSummary("Add users to a group")
            .WithDescription("Owners only. New members see the messages that the history rule allows them.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapPatch("/{id:guid}/members/{user:guid}", ChangeMemberAsync).WithName("ChangeMember").WithSummary("Make a member owner, or an owner member")
            .WithDescription("Owners only. The last owner stays one.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapDelete("/{id:guid}/members/{user:guid}", RemoveMemberAsync).WithName("RemoveMember").WithSummary("Remove a member from a group, or leave it")
            .WithDescription("Owners remove others; everybody can remove themselves. Without owners, the longest member becomes owner; without "
                + "members, the conversation is deleted.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapGet("/{id:guid}/messages", MessagesAsync).WithName("Messages").WithSummary("Messages of a conversation, a page at a time")
            .WithDescription($"The newest page; with `before` the page before a sequence; `limit` up to {ConversationMessages.MaxPageSize}. Replies are "
                + $"in their threads. An answer stays below {AnswerBudget.Bytes / 1024 / 1024} MiB, with fewer messages if need be. Clients that "
                + "still ask with `since` or `thread` get `410 client-too-old`.")
            .Produces<MessagesAnswer>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone);
        conversations.MapGet("/{id:guid}/threads/{root:guid}/replies", RepliesAsync).WithName("Replies").WithSummary("Replies of a thread, a page at a time")
            .WithDescription("The newest page with the message of the thread as it is now; with `before` the page before a sequence.")
            .Produces<RepliesAnswer>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        conversations.MapGet("/{id:guid}/changes", ChangesAsync).WithName("MessageChanges").WithSummary("What changed after a position")
            .WithDescription("Every message and reply that changed after `after` (a `position` of an earlier answer): new, edited, deleted, "
                + $"with other reactions, files or counts of replies. `limit` up to {ConversationMessages.MaxChanges}, which is also the default. What "
                + "changed together comes together; with `hasMore` ask again at once. With `reset` begin again with the newest page.")
            .Produces<ChangesAnswer>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        conversations.MapPost("/{id:guid}/messages", SendAsync).RequireRateLimiting(ClientLimits.Messages)
            .WithName("SendMessage").WithSummary("Write a message")
            .WithDescription("Repeating the request ID with the same conversation, thread, text and files answers with the message as it is "
                + "now, also after an edit, and deleted after a deletion; anything else is `request-id-reused`. With `threadId` it is a reply: "
                + "it raises the count of replies of that message, and neither moves the conversation up nor counts as unread. Files are "
                + "uploaded first, then named in `attachments`.")
            .Produces<MessageItem>(StatusCodes.Status201Created).NamesCreated("The address of the message, to change or delete it.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        conversations.MapPatch("/{id:guid}/messages/{message:guid}", EditAsync).RequireRateLimiting(ClientLimits.Messages)
            .WithName("EditMessage").WithSummary("Change the text and the files of an own message")
            .WithDescription("With `attachments`, the message gets exactly these files: those left out are deleted, new ones are own uploads "
                + "not sent yet. Without it the files stay. The text may be empty while the message has files. `expectedContentRevision` is "
                + "required: an edit of a message that changed since is refused with `edit-conflict`, with the message as it is now in `message`.")
            .Produces<MessageItem>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
        conversations.MapDelete("/{id:guid}/messages/{message:guid}", DeleteAsync).WithName("DeleteMessage").WithSummary("Delete an own message")
            .WithDescription("It keeps its place without its text and its files.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        conversations.MapPut("/{id:guid}/messages/{message:guid}/reactions", ReactAsync).RequireRateLimiting(ClientLimits.Reactions)
            .WithName("React").WithSummary("Put an emoji on a message, or take it away")
            .WithDescription("Each member puts each emoji once on a message; repeating it changes nothing. Not on deleted messages. "
                + "Answers with the message.")
            .Produces<MessageItem>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
        conversations.MapPost("/{id:guid}/typing", TypingAsync).RequireRateLimiting(ClientLimits.Typing)
            .WithName("Typing").WithSummary("Tell the other members that the own user is typing")
            .WithDescription("Nothing is saved. Their event streams get a `typing` event with the IDs only. Repeat it every few seconds "
                + "while the user types.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        conversations.MapPut("/{id:guid}/read", ReadAsync).WithName("ReadConversation").WithSummary("Mark messages as read, on all devices")
            .WithDescription("It only moves forward.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        conversations.MapAttachmentEndpoints();
    }

    private static async Task<IResult> ListAsync(string? after, Conversations conversations, HttpContext context)
    {
        (DateTimeOffset, Guid)? before = null;
        if (after is not null)
        {
            if (ParseCursor(after) is not { } cursor)
            {
                return Invalid("This is not a value of `next`.");
            }

            before = cursor;
        }

        IReadOnlyList<ConversationSummary> page = await conversations.ListAsync(context.Device(), before, Conversations.ListSize, context.RequestAborted)
            .ConfigureAwait(false);
        string? next = page.Count == Conversations.ListSize
            ? string.Create(CultureInfo.InvariantCulture, $"{page[^1].ActiveAt.UtcTicks}_{page[^1].Id:N}")
            : null;
        return TypedResults.Ok(new ConversationsAnswer([.. page.Select(Item)], next));
    }

    private static async Task<IResult> CreateAsync(
        CreateConversationRequest? request, Conversations conversations, LinkGenerator links, HttpContext context)
    {
        SignedInDevice device = context.Device();
        switch (request)
        {
            case { Kind: ConversationKind.Direct, With: { } other, Name: null, Members: null, History: null }:
                (ConversationOutcome outcome, Guid id, bool created) = await conversations.OpenDirectAsync(device, other, context.RequestAborted)
                    .ConfigureAwait(false);
                if (outcome != ConversationOutcome.Done)
                {
                    return Refused(outcome);
                }

                ConversationDetails? direct = await conversations.GetAsync(device, id, context.RequestAborted).ConfigureAwait(false);
                return direct is null ? ConversationProblems.NotFound() : created ? TypedResults.Created(links.GetPathByName(context, "Conversation", new { id }), Answer(direct)) : TypedResults.Ok(Answer(direct));

            case { Kind: ConversationKind.Group, With: null }:
                string? name = null;
                if (request.Name is not null && (name = Names.Clean(request.Name)) is null)
                {
                    return InvalidName();
                }

                (ConversationOutcome made, Guid group) = await conversations.CreateGroupAsync(
                    device, name, request.History ?? HistoryRule.Joined, request.Members ?? [], context.RequestAborted).ConfigureAwait(false);
                if (made != ConversationOutcome.Done)
                {
                    return Refused(made);
                }

                ConversationDetails? details = await conversations.GetAsync(device, group, context.RequestAborted).ConfigureAwait(false);
                return details is null ? ConversationProblems.NotFound() : TypedResults.Created(links.GetPathByName(context, "Conversation", new { id = group }), Answer(details));

            default:
                return Invalid("Give `kind` with `with` for a direct conversation, or `kind` `group` with optional `name`, `members` and `history`.");
        }
    }

    private static async Task<IResult> GetAsync(Guid id, Conversations conversations, HttpContext context) =>
        await conversations.GetAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false) is { } details
            ? TypedResults.Ok(Answer(details))
            : ConversationProblems.NotFound();

    private static async Task<IResult> ChangeAsync(Guid id, ChangeConversationRequest? request, Conversations conversations, HttpContext context)
    {
        if (request is null || (request.Name is null && request.History is null))
        {
            return Invalid("Give `name` or `history`.");
        }

        string? name = request.Name;
        if (name is { Length: > 0 } && (name = Names.Clean(name)) is null)
        {
            return InvalidName();
        }

        return Done(await conversations.ChangeAsync(context.Device(), id, name, request.History, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> AddMembersAsync(Guid id, AddMembersRequest? request, Conversations conversations, HttpContext context) =>
        request?.Users is not { Length: > 0 } users
            ? Invalid("Give `users`.")
            : Done(await conversations.AddMembersAsync(context.Device(), id, users, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ChangeMemberAsync(Guid id, Guid user, ChangeMemberRequest? request, Conversations conversations, HttpContext context) =>
        request?.Role is not { } role
            ? Invalid("Give `role`.")
            : Done(await conversations.SetRoleAsync(context.Device(), id, user, role, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> RemoveMemberAsync(Guid id, Guid user, Conversations conversations, HttpContext context) =>
        Done(await conversations.RemoveMemberAsync(context.Device(), id, user, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> MessagesAsync(Guid id, long? before, int? limit, ConversationMessages messages, IOptions<JsonOptions> json, HttpContext context)
    {
        if (context.Request.Query.ContainsKey("since") || context.Request.Query.ContainsKey("thread"))
        {
            return Problems.Create(StatusCodes.Status410Gone, Problems.ClientTooOld, "Update Nexus.");
        }

        if (before <= 0 || limit is < 1 or > ConversationMessages.MaxPageSize)
        {
            return Invalid($"`before` is a sequence; `limit` from 1 to {ConversationMessages.MaxPageSize}.");
        }

        (ConversationOutcome outcome, MessagePage? page) = await messages
            .HistoryAsync(context.Device(), id, before, limit, context.RequestAborted).ConfigureAwait(false);
        if (page is null)
        {
            return Refused(outcome);
        }

        // Too large for one answer: the newest of the page, with the older ones still to load.
        (MessageItem[] kept, bool all) = AnswerBudget.Newest([.. page.Messages.Select(Item)], null, json.Value.SerializerOptions);
        return TypedResults.Ok(new MessagesAnswer(kept, all && page.Complete, page.Position.ToString()));
    }

    private static async Task<IResult> RepliesAsync(
        Guid id, Guid root, long? before, int? limit, ConversationMessages messages, IOptions<JsonOptions> json, HttpContext context)
    {
        if (before <= 0 || limit is < 1 or > ConversationMessages.MaxPageSize)
        {
            return Invalid($"`before` is a sequence; `limit` from 1 to {ConversationMessages.MaxPageSize}.");
        }

        (ConversationOutcome outcome, MessagePage? page) = await messages
            .RepliesAsync(context.Device(), id, root, before, limit, context.RequestAborted).ConfigureAwait(false);
        if (page?.Root is not { } shown)
        {
            return Refused(outcome);
        }

        MessageItem rootItem = Item(shown);
        (MessageItem[] kept, bool all) = AnswerBudget.Newest([.. page.Messages.Select(Item)], rootItem, json.Value.SerializerOptions);
        return TypedResults.Ok(new RepliesAnswer(rootItem, kept, all && page.Complete, page.Position.ToString()));
    }

    private static async Task<IResult> ChangesAsync(Guid id, string? after, int? limit, ConversationMessages messages, IOptions<JsonOptions> json, HttpContext context)
    {
        if (MessagePosition.Parse(after) is not { } position || limit is < 1 or > ConversationMessages.MaxChanges)
        {
            return Invalid($"Give `after`, a `position` of an earlier answer; `limit` from 1 to {ConversationMessages.MaxChanges}.");
        }

        (ConversationOutcome outcome, ChangePage? page) = await messages
            .ChangesAsync(context.Device(), id, position, limit, context.RequestAborted).ConfigureAwait(false);
        if (page is null)
        {
            return Refused(outcome);
        }

        // Too large for one answer: the oldest whole versions that fit, the rest in the next one.
        MessageItem[] items = [.. page.Messages.Select(Item)];
        int fit = AnswerBudget.OldestThatFit(items, json.Value.SerializerOptions);
        if (fit == items.Length)
        {
            return TypedResults.Ok(new ChangesAnswer(items, page.Position.ToString(), page.HasMore, page.Reset, page.VisibleAfter));
        }

        MessageItem[] whole = [.. items.Take(fit).Where(item => item.ChangedIn < items[fit].ChangedIn)];
        return TypedResults.Ok(whole.Length == 0
            ? new ChangesAnswer([], page.Position.ToString(), HasMore: false, Reset: true, page.VisibleAfter)
            : new ChangesAnswer(whole, new MessagePosition(whole[^1].ChangedIn, page.VisibleAfter).ToString(), HasMore: true, Reset: false, page.VisibleAfter));
    }

    private static async Task<IResult> SendAsync(
        Guid id, SendRequest? request, ConversationMessages messages, LinkGenerator links, HttpContext context)
    {
        Guid[] files = [.. (request?.Attachments ?? []).Distinct()];
        string? text = files.Length > 0 && string.IsNullOrWhiteSpace(request?.Text) ? string.Empty : MessageContent.CleanText(request?.Text);
        if (request is not { RequestId: { } requestId } || text is null)
        {
            return InvalidText();
        }

        (ConversationOutcome outcome, MessageView? message) = await messages
            .SendAsync(context.Device(), id, request.ThreadId, requestId, text, files, context.RequestAborted).ConfigureAwait(false);
        return outcome == ConversationOutcome.Done && message is not null
            ? TypedResults.Created(links.GetPathByName(context, "EditMessage", new { id, message = message.Id }), Item(message))
            : Refused(outcome);
    }

    private static async Task<IResult> EditAsync(Guid id, Guid message, EditRequest? request, ConversationMessages messages, HttpContext context)
    {
        Guid[]? files = request?.Attachments is { } given ? [.. given.Distinct()] : null;
        // Whether the message keeps files is known only there: an empty text is checked with them.
        string? text = string.IsNullOrWhiteSpace(request?.Text) ? string.Empty : MessageContent.CleanText(request.Text);
        if (text is null)
        {
            return InvalidText();
        }

        if (request?.ExpectedContentRevision is not { } expected)
        {
            return Problems.Create(StatusCodes.Status428PreconditionRequired, Problems.PreconditionRequired,
                "Give `expectedContentRevision`, the `contentRevision` that the edit began from.");
        }

        (ConversationOutcome outcome, MessageView? edited) = await messages.EditAsync(context.Device(), id, message, text, files, expected, context.RequestAborted)
            .ConfigureAwait(false);
        return (outcome, edited) switch
        {
            (ConversationOutcome.Done, { } done) => TypedResults.Ok(Item(done)),
            (ConversationOutcome.EditConflict, { } current) => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict, type: Problems.EditConflict, title: "The message was changed meanwhile.",
                extensions: new Dictionary<string, object?> { ["message"] = Item(current) }),
            _ => Refused(outcome),
        };
    }

    private static async Task<IResult> ReactAsync(Guid id, Guid message, ReactRequest? request, ConversationMessages messages, HttpContext context)
    {
        if (request?.On is not { } on || MessageContent.CleanEmoji(request.Emoji) is not { } emoji)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidReaction, "Give one `emoji` and `on`, true or false.");
        }

        (ConversationOutcome outcome, MessageView? changed) = await messages.ReactAsync(context.Device(), id, message, emoji, on, context.RequestAborted)
            .ConfigureAwait(false);
        return outcome == ConversationOutcome.Done && changed is not null ? TypedResults.Ok(Item(changed)) : Refused(outcome);
    }

    private static async Task<IResult> DeleteAsync(Guid id, Guid message, ConversationMessages messages, HttpContext context) =>
        Done(await messages.DeleteAsync(context.Device(), id, message, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> TypingAsync(Guid id, TypingRequest? request, ConversationMessages messages, HttpContext context) =>
        Done(await messages.TypingAsync(context.Device(), id, request?.ThreadId, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> DeleteConversationAsync(Guid id, Conversations conversations, HttpContext context) =>
        Done(await conversations.DeleteAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ClearAsync(Guid id, ClearRequest? request, Conversations conversations, HttpContext context) =>
        request?.UpTo is not ({ } upTo and >= 0)
            ? Invalid("Give `upTo`, a sequence.")
            : Done(await conversations.ClearAsync(context.Device(), id, upTo, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ReadAsync(Guid id, ReadRequest? request, Conversations conversations, HttpContext context) =>
        request?.UpTo is not ({ } upTo and >= 0)
            ? Invalid("Give `upTo`, a sequence.")
            : Done(await conversations.ReadAsync(context.Device(), id, upTo, context.RequestAborted).ConfigureAwait(false));

    private static ConversationItem Item(ConversationSummary summary) =>
        new(summary.Id, summary.Kind, summary.Name, summary.Others, summary.Members, summary.Role, summary.Last is { } last ? Item(last) : null,
            summary.Unread, summary.ReadUpTo, summary.Version, summary.ActiveAt);

    private static MessageItem Item(MessageView message) =>
        new(message.Id, message.Sequence, message.Author, message.Kind, message.Text, message.CreatedAt, message.EditedAt, message.DeletedAt,
            message.ChangedIn, message.ThreadId, message.Replies, message.LastReplyAt,
            [.. message.Reactions.Select(reaction => new ReactionItem(reaction.Emoji, reaction.Count, reaction.Mine, reaction.Users))],
            [.. message.Attachments.Select(AttachmentEndpoints.Item)], message.ContentRevision);

    private static ConversationAnswer Answer(ConversationDetails details) =>
        new(details.Id, details.Kind, details.Name, details.History, details.Role,
            [.. details.Members.Select(member => new MemberItem(member.Person, member.Role, member.JoinedAt))],
            details.VisibleAfter, details.ReadUpTo, details.LastSequence, details.Version, details.CreatedAt);

    private static (DateTimeOffset, Guid)? ParseCursor(string text)
    {
        string[] parts = text.Split('_');
        return parts.Length == 2
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks
            && Guid.TryParseExact(parts[1], "N", out Guid id)
            ? (new DateTimeOffset(ticks, TimeSpan.Zero), id)
            : null;
    }

    private static IResult Done(ConversationOutcome outcome) => outcome == ConversationOutcome.Done ? TypedResults.NoContent() : Refused(outcome);

    private static ProblemHttpResult Refused(ConversationOutcome outcome) => ConversationProblems.Refused(outcome);

    private static ProblemHttpResult Invalid(string detail) => Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidConversation, detail);

    private static ProblemHttpResult InvalidName() =>
        Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, $"The name needs 1 to {Conversation.MaxNameLength} visible characters.");

    private static ProblemHttpResult InvalidText() =>
        Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidMessage, $"Give `requestId` and a `text` of 1 to {Message.MaxTextLength} characters, without control characters; it may be empty with files.");
}
