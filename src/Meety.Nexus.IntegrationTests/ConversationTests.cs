using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Conversations and their messages: who may see what, in which order, and what reaches the other devices.</summary>
public sealed class ConversationTests(PostgresServer postgres)
{
    [Fact]
    public async Task Direct_IsOnePerPair_AndBothWriteAndRead()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer opened = await DirectAsync(scene.Alice, scene.Bob);
        Assert.Equal(HttpStatusCode.Created, opened.Status);
        Guid id = opened.Body.GetProperty("id").GetGuid();
        Accounts.Answer again = await DirectAsync(scene.Bob, scene.Alice);
        Assert.Equal((HttpStatusCode.OK, id), (again.Status, again.Body.GetProperty("id").GetGuid()));
        Assert.Equal(["alice", "bob"], [.. again.Body.GetProperty("members").EnumerateArray()
            .Select(member => member.GetProperty("user").GetProperty("loginName").GetString()).Order()]); // Joined at the same moment.

        JsonElement sent = (await SendAsync(scene.Alice, id, "Hello Bob\r\nsecond line  ")).Body;
        Assert.Equal(("Hello Bob\nsecond line", 1L, "alice"), (sent.GetProperty("text").GetString(), sent.GetProperty("sequence").GetInt64(),
            sent.GetProperty("author").GetProperty("loginName").GetString()));

        JsonElement item = Assert.Single(await ListAsync(scene.Bob));
        Assert.Equal((id, 1, "Hello Bob\nsecond line"), (item.GetProperty("id").GetGuid(), item.GetProperty("unread").GetInt32(),
            item.GetProperty("last").GetProperty("text").GetString()));
        Assert.Equal("Alice Ahl", Assert.Single(item.GetProperty("others").EnumerateArray()).GetProperty("displayName").GetString());
        Assert.Equal(0, Assert.Single(await ListAsync(scene.Alice)).GetProperty("unread").GetInt32()); // Her own.

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/read", new { upTo = 99 })).Status);
        JsonElement read = Assert.Single(await ListAsync(scene.Bob));
        Assert.Equal((0, 1L), (read.GetProperty("unread").GetInt32(), read.GetProperty("readUpTo").GetInt64())); // Not past the newest.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/read", new { upTo = 0 })).Status);
        Assert.Equal(1L, Assert.Single(await ListAsync(scene.Bob)).GetProperty("readUpTo").GetInt64()); // Never back.

        Assert.Equal(Problems.DirectConversation, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/members", new { users = new[] { scene.Carol.User } })).Type);
        Assert.Equal(Problems.DirectConversation, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Alice.User}")).Type);
    }

    [Fact]
    public async Task TwoOpenTheirConversation_AtTheSameMoment()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer[] answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(number =>
            number % 2 == 0 ? DirectAsync(scene.Alice, scene.Bob) : DirectAsync(scene.Bob, scene.Alice)));
        Assert.All(answers, answer => Assert.Contains(answer.Status, (HttpStatusCode[])[HttpStatusCode.Created, HttpStatusCode.OK]));
        Assert.Single(answers.Select(answer => answer.Body.GetProperty("id").GetGuid()).Distinct());
        Assert.Equal((1L, 2L), (await scene.CountAsync("conversations"), await scene.CountAsync("conversation_members")));
        Assert.Equal(Problems.UserNotFound, (await DirectAsync(scene.Alice, scene.Alice)).Type);
    }

    [Fact]
    public async Task Strangers_LearnNothing_NotEvenThatItExists()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, "Secret plans", scene.Bob);
        Guid message = (await SendAsync(scene.Alice, id, "Only for Bob")).Body.GetProperty("id").GetGuid();
        Assert.Empty(await ListAsync(scene.Carol));

        foreach (Guid conversation in (Guid[])[id, Guid.NewGuid()])
        {
            string at = $"/api/v1/conversations/{conversation}";
            Accounts.Answer[] answers =
            [
                await scene.Carol.GetAsync(at),
                await scene.Carol.GetAsync($"{at}/messages"),
                await scene.Carol.GetAsync($"{at}/changes?after=0.0"),
                await scene.Carol.GetAsync($"{at}/threads/{message}/replies"),
                await scene.Carol.PostAsync($"{at}/typing", new { }),
                await scene.Carol.PostAsync($"{at}/messages", new { requestId = Guid.NewGuid(), text = "Hi" }),
                await scene.Carol.PatchAsync($"{at}/messages/{message}", new { text = "Changed", expectedContentRevision = 1 }),
                await scene.Carol.DeleteAsync($"{at}/messages/{message}"),
                await scene.Carol.PutAsync($"{at}/messages/{message}/reactions", new { emoji = "👍", on = true }),
                await scene.Carol.PutAsync($"{at}/read", new { upTo = 1 }),
                await scene.Carol.PatchAsync(at, new { name = "Mine" }),
                await scene.Carol.PostAsync($"{at}/members", new { users = new[] { scene.Carol.User } }),
                await scene.Carol.PatchAsync($"{at}/members/{scene.Carol.User}", new { role = "owner" }),
                await scene.Carol.DeleteAsync($"{at}/members/{scene.Bob.User}"),
            ];
            Assert.All(answers, answer => Assert.Equal((HttpStatusCode.NotFound, Problems.ConversationNotFound), (answer.Status, answer.Type)));
        }

        // A message of another conversation is not found through one's own.
        Guid own = await GroupAsync(scene.Carol, null, scene.Alice);
        Assert.Equal(Problems.MessageNotFound, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{own}/messages/{message}")).Type);
        Assert.Equal("Only for Bob", (await MessagesAsync(scene.Bob, id))[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task NewMembers_SeeOnlyWhatTheRuleAllows_AlsoWhenTheyComeBack()
    {
        await using Scene scene = await SceneAsync();
        Device dave = await scene.SignInAsync("dave");
        Guid id = await GroupAsync(scene.Alice, "Team", scene.Bob);
        await SendAsync(scene.Alice, id, "Before Carol");
        await SendAsync(scene.Bob, id, "Also before Carol");

        await AddAsync(scene.Alice, id, scene.Carol);
        Assert.Empty(await MessagesAsync(scene.Carol, id));
        JsonElement summary = Assert.Single(await ListAsync(scene.Carol));
        Assert.Equal((JsonValueKind.Null, 0), (summary.GetProperty("last").ValueKind, summary.GetProperty("unread").GetInt32()));
        Assert.Equal(2L, (await scene.Carol.GetAsync($"/api/v1/conversations/{id}")).Body.GetProperty("visibleAfter").GetInt64());
        Assert.Empty((await ChangesAsync(scene.Carol, id, "0.2")).GetProperty("messages").EnumerateArray());

        await SendAsync(scene.Alice, id, "Welcome Carol");
        Assert.Equal(["Welcome Carol"], await TextsAsync(scene.Carol, id));
        Assert.Equal(1, Assert.Single(await ListAsync(scene.Carol)).GetProperty("unread").GetInt32());

        // The rule applies to later members only.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}", new { history = "all" })).Status);
        Assert.Equal(["Welcome Carol"], await TextsAsync(scene.Carol, id));
        await AddAsync(scene.Alice, id, dave);
        Assert.Equal(["Before Carol", "Also before Carol", "Welcome Carol"], await TextsAsync(dave, id));

        // Leaving ends it; coming back is joining again.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Carol.User}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Carol.GetAsync($"/api/v1/conversations/{id}/messages")).Status);
        Assert.Empty(await ListAsync(scene.Carol));
        await scene.Alice.PatchAsync($"/api/v1/conversations/{id}", new { history = "joined" });
        await AddAsync(scene.Alice, id, scene.Carol);
        Assert.Empty(await MessagesAsync(scene.Carol, id));
    }

    [Fact]
    public async Task Sending_IsIdempotent_AndInOneOrder()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        Guid request = Guid.NewGuid();
        Accounts.Answer first = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Once" });
        Accounts.Answer repeated = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Once" });
        Assert.Equal(HttpStatusCode.Created, repeated.Status);
        Assert.Equal(first.Body.GetProperty("id").GetGuid(), repeated.Body.GetProperty("id").GetGuid());
        Accounts.Answer other = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Twice" });
        Assert.Equal((HttpStatusCode.Conflict, Problems.RequestIdReused), (other.Status, other.Type));
        Guid once = first.Body.GetProperty("id").GetGuid();
        Accounts.Answer asReply = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Once", threadId = once });
        Assert.Equal(Problems.RequestIdReused, asReply.Type);

        // A repeat is the same send also after an edit and a deletion: the answer is the message as it is now.
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/messages/{once}", new { text = "Once more", expectedContentRevision = 1 })).Status);
        Accounts.Answer afterEdit = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Once" });
        Assert.Equal((HttpStatusCode.Created, once, "Once more", 2L), (afterEdit.Status, afterEdit.Body.GetProperty("id").GetGuid(),
            afterEdit.Body.GetProperty("text").GetString(), afterEdit.Body.GetProperty("contentRevision").GetInt64()));
        Assert.Equal(Problems.RequestIdReused, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Once more" })).Type);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{once}")).Status);
        Accounts.Answer gone = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = request, text = "Once" });
        Assert.Equal((HttpStatusCode.Created, false, 3L), (gone.Status, gone.Body.GetProperty("deletedAt").ValueKind == JsonValueKind.Null,
            gone.Body.GetProperty("contentRevision").GetInt64()));
        Assert.Equal(1L, await scene.CountAsync("messages"));

        foreach (string? text in (string?[])[null, "", "   ", new string('x', 4001), "bell\a"])
        {
            Accounts.Answer refused = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text });
            Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidMessage), (refused.Status, refused.Type));
        }

        Accounts.Answer[] sent = await Task.WhenAll(Enumerable.Range(0, 20).Select(number =>
            SendAsync(number % 2 == 0 ? scene.Alice : scene.Bob, id, $"Message {number}")));
        Assert.All(sent, answer => Assert.Equal(HttpStatusCode.Created, answer.Status));
        long[] sequences = [.. (await MessagesAsync(scene.Bob, id)).Select(message => message.GetProperty("sequence").GetInt64())];
        Assert.Equal([.. Enumerable.Range(1, 21).Select(number => (long)number)], sequences);
        Assert.Equal(21L, await scene.CountAsync("messages"));
    }

    [Fact]
    public async Task Changes_IncludeEditsAndDeletions_OfOldMessages()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        List<Guid> messages = [];
        foreach (string text in (string[])["One", "Two", "Three"])
        {
            messages.Add((await SendAsync(scene.Alice, id, text)).Body.GetProperty("id").GetGuid()); // One after another: in this order.
        }

        JsonElement page = (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body;
        string position = page.GetProperty("position").GetString()!;
        Guid first = page.GetProperty("messages")[0].GetProperty("id").GetGuid();
        Guid second = page.GetProperty("messages")[1].GetProperty("id").GetGuid();
        string at = $"/api/v1/conversations/{id}/messages/{first}";

        Accounts.Answer foreign = await scene.Bob.PatchAsync(at, new { text = "Bob's", expectedContentRevision = 1 });
        Assert.Equal((HttpStatusCode.Conflict, Problems.NotTheAuthor), (foreign.Status, foreign.Type));
        Accounts.Answer unsure = await scene.Alice.PatchAsync(at, new { text = "One, corrected" });
        Assert.Equal(((HttpStatusCode)428, Problems.PreconditionRequired), (unsure.Status, unsure.Type));
        Accounts.Answer nothing = await scene.Alice.PatchAsync(at, new { text = "One, corrected", expectedContentRevision = (long?)null });
        Assert.Equal(((HttpStatusCode)428, Problems.PreconditionRequired), (nothing.Status, nothing.Type));
        Accounts.Answer edited = await scene.Alice.PatchAsync(at, new { text = "One, corrected", expectedContentRevision = 1 });
        Assert.Equal((HttpStatusCode.OK, 2L), (edited.Status, edited.Body.GetProperty("contentRevision").GetInt64()));
        Assert.NotEqual(JsonValueKind.Null, edited.Body.GetProperty("editedAt").ValueKind);

        // An edit that began before the other one is refused with the message as it is now.
        Accounts.Answer late = await scene.Alice.PatchAsync(at, new { text = "One, again", expectedContentRevision = 1 });
        Assert.Equal((HttpStatusCode.Conflict, Problems.EditConflict, "One, corrected", 2L), (late.Status, late.Type,
            late.Body.GetProperty("message").GetProperty("text").GetString(), late.Body.GetProperty("message").GetProperty("contentRevision").GetInt64()));
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.PatchAsync(at, new { text = "One, corrected", expectedContentRevision = 2 })).Status); // The same text: no change.

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{second}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{second}")).Status);
        Assert.Equal(Problems.MessageNotFound, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/messages/{second}", new { text = "Back", expectedContentRevision = 2 })).Type);

        JsonElement changes = await ChangesAsync(scene.Bob, id, position);
        Assert.Equal((false, false), (changes.GetProperty("hasMore").GetBoolean(), changes.GetProperty("reset").GetBoolean()));
        JsonElement[] changed = [.. changes.GetProperty("messages").EnumerateArray()];
        Assert.Equal([first, second], [.. changed.Select(message => message.GetProperty("id").GetGuid())]);
        Assert.Equal("One, corrected", changed[0].GetProperty("text").GetString());
        Assert.Equal((JsonValueKind.Null, 2L), (changed[1].GetProperty("text").ValueKind, changed[1].GetProperty("contentRevision").GetInt64()));
        Assert.NotEqual(JsonValueKind.Null, changed[1].GetProperty("deletedAt").ValueKind);
        Assert.Empty((await ChangesAsync(scene.Bob, id, changes.GetProperty("position").GetString()!)).GetProperty("messages").EnumerateArray());
        Assert.Contains(messages[2], (await MessagesAsync(scene.Bob, id)).Select(message => message.GetProperty("id").GetGuid()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(101)]
    public async Task Thread_ComesWithItsRoot_WhateverThePage(int replies)
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        Guid root = (await SendAsync(scene.Alice, id, "Root")).Body.GetProperty("id").GetGuid();
        await PostgresServer.ExecuteAsync(scene.Connection, $"""
            INSERT INTO messages (id, conversation_id, sequence, author_id, request_id, kind, text, created_at, changed_in, replies, thread_id)
            SELECT gen_random_uuid(), '{id}', n + 1, '{scene.Bob.User}', gen_random_uuid(), 'text', 'Reply ' || n, now(), n + 2, 0, '{root}'
            FROM generate_series(1, {replies}) AS n;
            UPDATE messages SET replies = {replies}, changed_in = {replies + 2} WHERE id = '{root}';
            UPDATE conversations SET last_sequence = {replies + 1}, version = {replies + 2} WHERE id = '{id}';
            """);
        string at = $"/api/v1/conversations/{id}/threads/{root}/replies";

        JsonElement newest = (await scene.Bob.GetAsync(at)).Body;
        Assert.Equal((root, replies), (newest.GetProperty("root").GetProperty("id").GetGuid(), newest.GetProperty("root").GetProperty("replies").GetInt32()));
        Guid[] shown = [.. newest.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("id").GetGuid())];
        Assert.Equal((Math.Min(replies, 50), false), (shown.Length, shown.Contains(root)));
        Assert.Equal(replies <= 50, newest.GetProperty("complete").GetBoolean());
        Assert.Equal($"{replies + 2}.0", newest.GetProperty("position").GetString());

        Assert.Empty((await ChangesAsync(scene.Bob, id, newest.GetProperty("position").GetString()!)).GetProperty("messages").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{root}")).Status);
        JsonElement deleted = (await scene.Bob.GetAsync(at)).Body.GetProperty("root");
        Assert.Equal((JsonValueKind.Null, false), (deleted.GetProperty("text").ValueKind, deleted.GetProperty("deletedAt").ValueKind == JsonValueKind.Null));
    }

    [Fact]
    public async Task LongHistory_ComesInPages_AndTooManyChangesSayStartAgain()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        await PostgresServer.ExecuteAsync(scene.Connection, $"""
            INSERT INTO messages (id, conversation_id, sequence, author_id, request_id, kind, text, created_at, changed_in, replies)
            SELECT gen_random_uuid(), '{id}', n, '{scene.Alice.User}', gen_random_uuid(), 'text', 'Message ' || n, now(), n + 1, 0
            FROM generate_series(1, 260) AS n;
            UPDATE conversations SET last_sequence = 260, version = 261 WHERE id = '{id}';
            """);

        JsonElement newest = (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body;
        Assert.False(newest.GetProperty("complete").GetBoolean());
        Assert.Equal((211L, 260L), (newest.GetProperty("messages")[0].GetProperty("sequence").GetInt64(), newest.GetProperty("messages")[49].GetProperty("sequence").GetInt64()));
        List<long> seen = [.. newest.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("sequence").GetInt64())];
        JsonElement page = newest;
        while (!page.GetProperty("complete").GetBoolean())
        {
            long before = page.GetProperty("messages")[0].GetProperty("sequence").GetInt64();
            page = (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages?before={before}&limit=100")).Body;
            seen.InsertRange(0, page.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("sequence").GetInt64()));
        }

        Assert.Equal([.. Enumerable.Range(1, 260).Select(number => (long)number)], seen);
        JsonElement many = await ChangesAsync(scene.Bob, id, "0.0");
        Assert.Equal((true, 200, "201.0"), (many.GetProperty("hasMore").GetBoolean(), many.GetProperty("messages").GetArrayLength(), many.GetProperty("position").GetString()));
        JsonElement rest = await ChangesAsync(scene.Bob, id, "201.0");
        Assert.Equal((false, 60, "261.0"), (rest.GetProperty("hasMore").GetBoolean(), rest.GetProperty("messages").GetArrayLength(), rest.GetProperty("position").GetString()));

        // Another floor or a version from the future: the view is another one.
        foreach (string other in (string[])["0.5", "262.0"])
        {
            JsonElement reset = await ChangesAsync(scene.Bob, id, other);
            Assert.Equal((true, 0, "261.0"), (reset.GetProperty("reset").GetBoolean(), reset.GetProperty("messages").GetArrayLength(), reset.GetProperty("position").GetString()));
        }

        foreach (string wrong in (string[])["changes", "changes?after=1", "changes?after=1.x", "changes?after=1.0&limit=201"])
        {
            Assert.Equal(Problems.InvalidConversation, (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/{wrong}")).Type);
        }

        Accounts.Answer old = await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages?since=1");
        Assert.Equal((HttpStatusCode.Gone, Problems.ClientTooOld), (old.Status, old.Type));
        Assert.Equal("/.well-known/meety-nexus", old.Body.GetProperty("discovery").GetString());
        Assert.Equal(Problems.InvalidConversation, (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages?limit=500")).Type);
    }

    [Fact]
    public async Task WhatChangedTogether_ComesTogether()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        await PostgresServer.ExecuteAsync(scene.Connection, $"""
            INSERT INTO messages (id, conversation_id, sequence, author_id, request_id, kind, text, created_at, changed_in, replies)
            SELECT gen_random_uuid(), '{id}', n, '{scene.Alice.User}', gen_random_uuid(), 'text', 'Message ' || n, now(), CASE WHEN n <= 3 THEN 2 ELSE 3 END, 0
            FROM generate_series(1, 5) AS n;
            UPDATE conversations SET last_sequence = 5, version = 3 WHERE id = '{id}';
            """);

        JsonElement cut = await ChangesAsync(scene.Bob, id, "0.0&limit=4");
        Assert.Equal((3, true, "2.0"), (cut.GetProperty("messages").GetArrayLength(), cut.GetProperty("hasMore").GetBoolean(), cut.GetProperty("position").GetString()));
        JsonElement tooFew = await ChangesAsync(scene.Bob, id, "0.0&limit=2");
        Assert.Equal((0, true), (tooFew.GetProperty("messages").GetArrayLength(), tooFew.GetProperty("reset").GetBoolean()));
        JsonElement whole = await ChangesAsync(scene.Bob, id, "0.0&limit=5");
        Assert.Equal((5, false, "3.0"), (whole.GetProperty("messages").GetArrayLength(), whole.GetProperty("hasMore").GetBoolean(), whole.GetProperty("position").GetString()));
    }

    /// <summary>An emoji is two characters and twelve bytes in JSON: 200 messages of 4000 would be 4.8 MB, more than the desktop app takes.</summary>
    [Fact]
    public async Task EscapedText_NeverMakesAnAnswerTooLarge_AndNothingIsLost()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        await PostgresServer.ExecuteAsync(scene.Connection, $"""
            INSERT INTO messages (id, conversation_id, sequence, author_id, request_id, kind, text, created_at, changed_in, replies)
            SELECT gen_random_uuid(), '{id}', n, '{scene.Alice.User}', gen_random_uuid(), 'text', repeat('😀', 2000), now(), n + 1, 0
            FROM generate_series(1, 200) AS n;
            UPDATE conversations SET last_sequence = 200, version = 201 WHERE id = '{id}';
            """);

        List<long> seen = [];
        JsonElement page;
        string at = $"/api/v1/conversations/{id}/messages?limit=100";
        do
        {
            page = (await scene.Bob.GetAsync(at)).Body;
            Assert.InRange(page.GetRawText().Length, 1, 2 * 1024 * 1024 + 1024);
            JsonElement messages = page.GetProperty("messages");
            Assert.InRange(messages.GetArrayLength(), 1, 99);
            seen.InsertRange(0, messages.EnumerateArray().Select(message => message.GetProperty("sequence").GetInt64()));
            at = $"/api/v1/conversations/{id}/messages?limit=100&before={seen[0]}";
        }
        while (!page.GetProperty("complete").GetBoolean());

        Assert.Equal([.. Enumerable.Range(1, 200).Select(number => (long)number)], seen);

        // Changes that do not fit come in more answers, each below the budget.
        List<long> changed = [];
        string position = "0.0";
        JsonElement changes;
        do
        {
            changes = await ChangesAsync(scene.Bob, id, position);
            Assert.InRange(changes.GetRawText().Length, 1, 2 * 1024 * 1024 + 1024);
            Assert.InRange(changes.GetProperty("messages").GetArrayLength(), 1, 99);
            changed.AddRange(changes.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("sequence").GetInt64()));
            position = changes.GetProperty("position").GetString()!;
        }
        while (changes.GetProperty("hasMore").GetBoolean());

        Assert.Equal([.. Enumerable.Range(1, 200).Select(number => (long)number)], changed);
    }

    [Fact]
    public async Task Owners_ManageTheGroup_AndItOutlivesThem()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, "Club", scene.Bob);
        Assert.Equal(Problems.OwnersOnly, (await scene.Bob.PostAsync($"/api/v1/conversations/{id}/members", new { users = new[] { scene.Carol.User } })).Type);
        Assert.Equal(Problems.OwnersOnly, (await scene.Bob.PatchAsync($"/api/v1/conversations/{id}", new { name = "Bob's club" })).Type);
        Assert.Equal(Problems.OwnersOnly, (await scene.Bob.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Alice.User}")).Type);
        Assert.Equal(Problems.OwnersOnly, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/members/{scene.Alice.User}", new { role = "member" })).Type);
        Assert.Equal(Problems.UserNotFound, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/members", new { users = new[] { Guid.NewGuid() } })).Type);

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}", new { name = "" })).Status);
        Assert.Equal(JsonValueKind.Null, (await scene.Bob.GetAsync($"/api/v1/conversations/{id}")).Body.GetProperty("name").ValueKind);
        await AddAsync(scene.Alice, id, scene.Carol);

        // The last owner leaves: who has been in it longest takes over.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Alice.User}")).Status);
        Assert.Equal("owner", (await scene.Bob.GetAsync($"/api/v1/conversations/{id}")).Body.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PatchAsync($"/api/v1/conversations/{id}/members/{scene.Carol.User}", new { role = "owner" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Bob.User}")).Status);
        await SendAsync(scene.Carol, id, "Alone");
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Carol.User}")).Status);
        Assert.Equal((0L, 0L), (await scene.CountAsync("conversations"), await scene.CountAsync("messages"))); // Nobody can read it any more.
    }

    [Fact]
    public async Task Members_AreToldWhichConversationToLookAt_WithoutContent()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        string named = $"conversations {{\"ids\":[\"{id}\"]}}";
        await using Listener bob = await scene.Bob.ListenAsync();
        await using Listener carol = await scene.Carol.ListenAsync(); // Both have had their "sync".

        await SendAsync(scene.Alice, id, "Psst");
        Assert.Equal(named, await bob.NextAsync());

        await AddAsync(scene.Alice, id, scene.Carol);
        Assert.Equal(named, await carol.NextAsync()); // Only now: before, she was not a member.
        Assert.Equal(named, await bob.NextAsync());

        await using Listener alice = await scene.Alice.ListenAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/read", new { upTo = 1 })).Status);
        Assert.Equal(named, await bob.NextAsync()); // The other devices of the reader; nobody else.
        await SendAsync(scene.Carol, id, "Hello");
        Assert.Equal(named, await alice.NextAsync());
    }

    [Fact]
    public async Task Threads_HaveOneLevel_AndCountTheirReplies_WithoutMovingTheConversation()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, "Trip", scene.Bob);
        Guid root = (await SendAsync(scene.Alice, id, "Where to?")).Body.GetProperty("id").GetGuid();
        string before = (await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("position").GetString()!;
        Guid yes = (await ReplyAsync(scene.Bob, id, root, "The sea")).Body.GetProperty("id").GetGuid();
        Accounts.Answer reply = await ReplyAsync(scene.Alice, id, root, "Yes!");
        Assert.Equal(root, reply.Body.GetProperty("threadId").GetGuid());

        // The conversation shows the message with its count; the replies are in its thread.
        JsonElement shown = Assert.Single(await MessagesAsync(scene.Alice, id));
        Assert.Equal((root, 2), (shown.GetProperty("id").GetGuid(), shown.GetProperty("replies").GetInt32()));
        Assert.NotEqual(JsonValueKind.Null, shown.GetProperty("lastReplyAt").ValueKind);
        Assert.Equal(["Where to?", "The sea", "Yes!"], await ThreadAsync(scene.Alice, id, root));
        JsonElement[] changed = [.. (await ChangesAsync(scene.Alice, id, before)).GetProperty("messages").EnumerateArray()];
        // Replies too, each message once, as it is now: in the order of the changes.
        Assert.Equal([yes, root, reply.Body.GetProperty("id").GetGuid()], changed.Select(message => message.GetProperty("id").GetGuid()));
        JsonElement count = Assert.Single(changed, message => message.GetProperty("threadId").ValueKind == JsonValueKind.Null); // The count is a change of the message.
        Assert.Equal((root, 2), (count.GetProperty("id").GetGuid(), count.GetProperty("replies").GetInt32()));
        Assert.Equal(2, changed.Count(message => message.GetProperty("threadId").ValueKind != JsonValueKind.Null));

        // Replies are no news of the conversation: not unread, not the newest message.
        JsonElement item = Assert.Single(await ListAsync(scene.Alice));
        Assert.Equal((0, "Where to?"), (item.GetProperty("unread").GetInt32(), item.GetProperty("last").GetProperty("text").GetString()));

        // One level, in the own conversation only.
        Assert.Equal(Problems.NestedThread, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages",
            new { requestId = Guid.NewGuid(), text = "Deeper", threadId = yes })).Type);
        Assert.Equal(Problems.MessageNotFound, (await scene.Alice.GetAsync($"/api/v1/conversations/{id}/threads/{yes}/replies")).Type);
        Guid other = await GroupAsync(scene.Alice, null, scene.Carol);
        Assert.Equal(Problems.MessageNotFound, (await scene.Alice.PostAsync($"/api/v1/conversations/{other}/messages",
            new { requestId = Guid.NewGuid(), text = "Elsewhere", threadId = root })).Type);

        // A deleted reply is no longer counted.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.DeleteAsync($"/api/v1/conversations/{id}/messages/{yes}")).Status);
        Assert.Equal(1, Assert.Single(await MessagesAsync(scene.Bob, id)).GetProperty("replies").GetInt32());

        // Who joins later does not see the old thread, as they do not see its message.
        await AddAsync(scene.Alice, id, scene.Carol);
        Assert.Equal(Problems.MessageNotFound, (await scene.Carol.GetAsync($"/api/v1/conversations/{id}/threads/{root}/replies")).Type);
        Assert.Equal(Problems.MessageNotFound, (await scene.Carol.PostAsync($"/api/v1/conversations/{id}/messages",
            new { requestId = Guid.NewGuid(), text = "Me too", threadId = root })).Type);
    }

    [Fact]
    public async Task Reactions_AreOncePerMemberAndEmoji_AndChangeTheMessage()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, "Lunch", scene.Bob, scene.Carol);
        Guid message = (await SendAsync(scene.Alice, id, "Pizza?")).Body.GetProperty("id").GetGuid();
        string before = (await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("position").GetString()!;
        string at = $"/api/v1/conversations/{id}/messages/{message}/reactions";

        Accounts.Answer answer = await scene.Bob.PutAsync(at, new { emoji = "👍", on = true });
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        await scene.Bob.PutAsync(at, new { emoji = "👍", on = true }); // Once is enough.
        await scene.Carol.PutAsync(at, new { emoji = "👍🏽", on = true }); // Another skin tone is another emoji.
        await scene.Carol.PutAsync(at, new { emoji = "👍", on = true });
        await scene.Carol.PutAsync(at, new { emoji = "👨‍👩‍👧", on = true });

        // As Bob sees them: in the order they were first put there, with who put them.
        JsonElement shown = Assert.Single((await ChangesAsync(scene.Bob, id, before))
            .GetProperty("messages").EnumerateArray()); // A reaction is a change of the message.
        JsonElement[] reactions = [.. shown.GetProperty("reactions").EnumerateArray()];
        Assert.Equal(["👍", "👍🏽", "👨‍👩‍👧"], reactions.Select(reaction => reaction.GetProperty("emoji").GetString()));
        Assert.Equal((2, true), (reactions[0].GetProperty("count").GetInt32(), reactions[0].GetProperty("mine").GetBoolean()));
        Assert.Equal([scene.Bob.User, scene.Carol.User], reactions[0].GetProperty("users").EnumerateArray().Select(user => user.GetGuid()));
        Assert.False(reactions[1].GetProperty("mine").GetBoolean());

        // Taken away, also twice; reactions are not news of the conversation.
        await scene.Bob.PutAsync(at, new { emoji = "👍", on = false });
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.PutAsync(at, new { emoji = "👍", on = false })).Status);
        JsonElement first = (await MessagesAsync(scene.Alice, id))[0].GetProperty("reactions")[0];
        Assert.Equal((1, false), (first.GetProperty("count").GetInt32(), first.GetProperty("mine").GetBoolean()));
        Assert.Equal(0, Assert.Single(await ListAsync(scene.Alice)).GetProperty("unread").GetInt32());

        // One emoji, nothing else.
        foreach (string? emoji in (string?[])[null, "", "ok", "👍👍", "<b>", "a\u20E3", "👍 ", string.Concat(Enumerable.Repeat("😀", 20))])
        {
            Assert.Equal(Problems.InvalidReaction, (await scene.Bob.PutAsync(at, new { emoji, on = true })).Type);
        }

        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.PutAsync(at, new { emoji = "1️⃣", on = true })).Status);
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.PutAsync(at, new { emoji = "🇸🇪", on = true })).Status);
        Assert.Equal(Problems.InvalidReaction, (await scene.Bob.PutAsync(at, new { emoji = "👍" })).Type);

        // At most so many different emoji on a message; the known ones can still be added.
        string[] more = ["😀", "😃", "😄", "😁", "😆", "😅", "🤣", "😂", "🙂", "🙃", "😉", "😊", "😇", "🥰", "😍"];
        foreach (string emoji in more)
        {
            Assert.Equal(HttpStatusCode.OK, (await scene.Alice.PutAsync(at, new { emoji, on = true })).Status);
        }

        Assert.Equal(Problems.TooManyReactions, (await scene.Alice.PutAsync(at, new { emoji = "🤩", on = true })).Type);
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.PutAsync(at, new { emoji = "👍", on = true })).Status);

        // A deleted message has none, and gets none.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{message}")).Status);
        Assert.Empty((await MessagesAsync(scene.Bob, id))[0].GetProperty("reactions").EnumerateArray());
        Assert.Equal(0L, await scene.CountAsync("reactions"));
        Assert.Equal(Problems.MessageNotFound, (await scene.Bob.PutAsync(at, new { emoji = "👍", on = true })).Type);
    }

    [Fact]
    public async Task Typing_ReachesTheOtherMembers_WithIdsOnly()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, "Secret", scene.Bob);
        Guid root = (await SendAsync(scene.Alice, id, "Hm")).Body.GetProperty("id").GetGuid();
        await using Listener bob = await scene.Bob.ListenAsync(); // After the message: its event is not for this stream.

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/typing", new { })).Status);
        Assert.Equal($"typing {{\"conversation\":\"{id}\",\"user\":\"{scene.Alice.User}\",\"thread\":null}}", await bob.NextAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/typing", new { threadId = root })).Status);
        Assert.Equal($"typing {{\"conversation\":\"{id}\",\"user\":\"{scene.Alice.User}\",\"thread\":\"{root}\"}}", await bob.NextAsync());
        Assert.Equal(1L, await scene.CountAsync("messages")); // Nothing saved.
    }

    [Fact]
    public async Task Typing_InAThread_NeedsAMessageThatTheMemberCanSee()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, "Later", scene.Bob);
        Guid before = (await SendAsync(scene.Alice, id, "Before Carol")).Body.GetProperty("id").GetGuid();
        await AddAsync(scene.Alice, id, scene.Carol); // History "joined": Carol does not see the message.

        Accounts.Answer typing = await scene.Carol.PostAsync($"/api/v1/conversations/{id}/typing", new { threadId = before });
        Assert.Equal((HttpStatusCode.NotFound, Problems.MessageNotFound), (typing.Status, typing.Type));
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.PostAsync($"/api/v1/conversations/{id}/typing", new { })).Status);
    }

    [Fact]
    public async Task Deleting_IsForOwnersOfAGroup_AndEitherOfTwo_AndTakesEverything()
    {
        await using Scene scene = await SceneAsync();
        Guid group = await GroupAsync(scene.Alice, "Club", scene.Bob);
        Guid root = (await SendAsync(scene.Alice, group, "Agenda")).Body.GetProperty("id").GetGuid();
        await ReplyAsync(scene.Bob, group, root, "Item one");
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.PutAsync($"/api/v1/conversations/{group}/messages/{root}/reactions", new { emoji = "👍", on = true })).Status);
        Assert.Equal(Problems.OwnersOnly, (await scene.Bob.DeleteAsync($"/api/v1/conversations/{group}")).Type);
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{group}")).Status); // A stranger.

        await using Listener bob = await scene.Bob.ListenAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{group}")).Status);
        Assert.Equal($"conversations {{\"ids\":[\"{group}\"]}}", await bob.NextAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Bob.GetAsync($"/api/v1/conversations/{group}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{group}")).Status); // Gone already.

        Guid direct = (await DirectAsync(scene.Alice, scene.Bob)).Body.GetProperty("id").GetGuid();
        await SendAsync(scene.Alice, direct, "Hi");
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.DeleteAsync($"/api/v1/conversations/{direct}")).Status); // Not only the opener.
        Assert.Empty(await ListAsync(scene.Alice));
        Assert.Equal((0L, 0L, 0L, 0L), (await scene.CountAsync("conversations"), await scene.CountAsync("conversation_members"),
            await scene.CountAsync("messages"), await scene.CountAsync("reactions")));

        Accounts.Answer again = await DirectAsync(scene.Alice, scene.Bob); // The pair can begin anew.
        Assert.Equal(HttpStatusCode.Created, again.Status);
        Assert.NotEqual(direct, again.Body.GetProperty("id").GetGuid());
        Assert.Empty(await MessagesAsync(scene.Alice, again.Body.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task Clearing_HidesTheHistoryForTheOwnUserOnly_UpToWhatTheySaw()
    {
        await using Scene scene = await SceneAsync();
        Guid id = (await DirectAsync(scene.Alice, scene.Bob)).Body.GetProperty("id").GetGuid();
        Guid root = (await SendAsync(scene.Alice, id, "One")).Body.GetProperty("id").GetGuid();
        await ReplyAsync(scene.Bob, id, root, "Reply"); // Sequence 2, in the thread of one.
        await SendAsync(scene.Alice, id, "Two"); // 3: Bob has seen it.
        await SendAsync(scene.Alice, id, "Three"); // 4: it comes while Bob clears.

        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/cleared", new { })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/cleared", new { upTo = 3 })).Status);
        Assert.Equal(["Three"], await TextsAsync(scene.Bob, id));
        Assert.Equal(["One", "Two", "Three"], await TextsAsync(scene.Alice, id)); // Hers stay.
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Bob.GetAsync($"/api/v1/conversations/{id}/threads/{root}/replies")).Status);
        Accounts.Answer reply = await scene.Bob.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Late", threadId = root });
        Assert.Equal(Problems.MessageNotFound, reply.Type);

        JsonElement details = (await scene.Bob.GetAsync($"/api/v1/conversations/{id}")).Body;
        Assert.Equal(3L, details.GetProperty("visibleAfter").GetInt64());
        JsonElement item = Assert.Single(await ListAsync(scene.Bob));
        Assert.Equal((1, "Three"), (item.GetProperty("unread").GetInt32(), item.GetProperty("last").GetProperty("text").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/cleared", new { upTo = 1 })).Status);
        Assert.Equal(["Three"], await TextsAsync(scene.Bob, id)); // Never back.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/conversations/{id}/cleared", new { upTo = 99 })).Status);
        Assert.Empty(await TextsAsync(scene.Bob, id)); // Not past the newest:
        await SendAsync(scene.Alice, id, "Four");
        Assert.Equal(["Four"], await TextsAsync(scene.Bob, id));
        JsonElement cleared = Assert.Single(await ListAsync(scene.Bob));
        Assert.Equal((1, 4L), (cleared.GetProperty("unread").GetInt32(), cleared.GetProperty("readUpTo").GetInt64()));
        Assert.Equal(HttpStatusCode.NotFound, (await scene.Carol.PutAsync($"/api/v1/conversations/{id}/cleared", new { upTo = 4 })).Status);
    }

    /// <summary>A thread whose message was cleared away stays away: its new replies are in no changes and no news, and
    /// repeating a send that was cleared since neither shows its text nor sends it again.</summary>
    [Fact]
    public async Task ClearedThread_StaysAway_InChangesNewsAndRepeatedSends()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob);
        Guid root = (await SendAsync(scene.Alice, id, "One")).Body.GetProperty("id").GetGuid();
        Guid requestId = Guid.NewGuid();
        object repeated = new { requestId, text = "Two" };
        Assert.Equal(HttpStatusCode.Created, (await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", repeated)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PutAsync($"/api/v1/conversations/{id}/cleared", new { upTo = 2 })).Status);
        string position = (await scene.Alice.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("position").GetString()!;

        await ReplyAsync(scene.Bob, id, root, "Hidden reply");
        Guid visible = (await SendAsync(scene.Bob, id, "Three")).Body.GetProperty("id").GetGuid();

        JsonElement changes = await ChangesAsync(scene.Alice, id, position);
        Assert.Equal([visible], [.. changes.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("id").GetGuid())]);
        JsonElement news = Assert.Single((await scene.Alice.GetAsync("/api/v1/devices/current/news")).Body.GetProperty("conversations").EnumerateArray());
        Assert.Equal(1, news.GetProperty("count").GetInt32()); // "Three" only.

        Accounts.Answer again = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", repeated);
        Assert.Equal((HttpStatusCode.NotFound, Problems.MessageNotFound), (again.Status, again.Type));
        Assert.Equal(["Three"], await TextsAsync(scene.Alice, id));
        Assert.Equal(3, (await MessagesAsync(scene.Bob, id)).Length); // Nothing was sent twice.
    }

    [Fact]
    public async Task SwitchedOff_NothingCanBeReadOrWritten()
    {
        await using Scene scene = await Scene.CreateAsync(
            await postgres.CreateDatabaseAsync(), arguments: ["--Nexus:Messages:Enabled=false"]);
        Accounts.Answer list = await scene.Alice.GetAsync("/api/v1/conversations");
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), (list.Status, list.Type));
        Assert.Equal(Problems.SwitchedOff, (await DirectAsync(scene.Alice, scene.Bob)).Type);
        Assert.False((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("messages").GetBoolean());
    }

    [Fact]
    public async Task DeletedUsers_LeaveTheirMessages_AsRemovedUser()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, null, scene.Bob, scene.Carol);
        await SendAsync(scene.Bob, id, "Bye");
        Assert.True((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("messages").GetBoolean());
        Assert.Equal(0, (await scene.Server.CommandAsync("user", "delete", "bob", "--yes")).ExitCode);

        JsonElement message = Assert.Single(await MessagesAsync(scene.Alice, id));
        Assert.Equal(("Bye", "Removed user"), (message.GetProperty("text").GetString(), message.GetProperty("author").GetProperty("displayName").GetString()));
        Assert.Equal(2, (await scene.Alice.GetAsync($"/api/v1/conversations/{id}")).Body.GetProperty("members").GetArrayLength());
    }

    private static Task<Accounts.Answer> DirectAsync(Device device, Device other) =>
        device.PostAsync("/api/v1/conversations", new { kind = "direct", with = other.User });

    private static async Task<Guid> GroupAsync(Device owner, string? name, params Device[] members)
    {
        Accounts.Answer created = await owner.PostAsync("/api/v1/conversations", new { kind = "group", name, members = members.Select(member => member.User).ToArray() });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        return created.Body.GetProperty("id").GetGuid();
    }

    private static async Task AddAsync(Device owner, Guid id, Device user) =>
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/conversations/{id}/members", new { users = new[] { user.User } })).Status);

    private static async Task<Accounts.Answer> SendAsync(Device device, Guid id, string text)
    {
        Accounts.Answer sent = await device.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        return sent;
    }

    private static async Task<Accounts.Answer> ReplyAsync(Device device, Guid id, Guid root, string text)
    {
        Accounts.Answer sent = await device.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text, threadId = root });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        return sent;
    }

    /// <summary>The text of the message of the thread, then of its replies.</summary>
    private static async Task<string?[]> ThreadAsync(Device device, Guid id, Guid root)
    {
        JsonElement page = (await device.GetAsync($"/api/v1/conversations/{id}/threads/{root}/replies")).Body;
        return [page.GetProperty("root").GetProperty("text").GetString(), .. page.GetProperty("messages").EnumerateArray()
            .Select(message => message.GetProperty("text").GetString())];
    }

    private static async Task<JsonElement> ChangesAsync(Device device, Guid id, string after)
    {
        Accounts.Answer answer = await device.GetAsync($"/api/v1/conversations/{id}/changes?after={after}");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Body;
    }

    private static async Task<JsonElement[]> ListAsync(Device device) =>
        [.. (await device.GetAsync("/api/v1/conversations")).Body.GetProperty("conversations").EnumerateArray()];

    private static async Task<JsonElement[]> MessagesAsync(Device device, Guid id) =>
        [.. (await device.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray()];

    private static async Task<string?[]> TextsAsync(Device device, Guid id) =>
        [.. (await MessagesAsync(device, id)).Select(message => message.GetProperty("text").GetString())];

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
}
