using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.IntegrationTests;

/// <summary>An administrator deletes an account: the conversations go on without it, and every device that follows them
/// learns what changed.</summary>
public sealed class DeletedAccountTests(PostgresServer postgres)
{
    [Fact]
    public async Task LastOwner_LeavesAllMembersAsOwners_AndFollowersSeeARemovedUser()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, scene.Bob, scene.Carol);
        await SendAsync(scene.Alice, id, "From Alice");
        FollowedConversation bob = await FollowedConversation.StartAsync(scene.Bob, id);
        await DeleteAsync(scene, "alice");

        Assert.Equal(new Dictionary<Guid, string> { [scene.Bob.User] = "owner", [scene.Carol.User] = "owner" }, await RolesAsync(scene.Bob, id));
        await bob.AssertSameAsFreshAsync();
        JsonElement message = Assert.Single((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray());
        JsonElement author = message.GetProperty("author");
        Assert.Equal((scene.Alice.User, "Removed user", "", true), (author.GetProperty("id").GetGuid(), author.GetProperty("displayName").GetString(),
            author.GetProperty("loginName").GetString(), author.GetProperty("removed").GetBoolean()));
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.PatchAsync($"/api/v1/conversations/{id}", new { name = "Ours now" })).Status);
    }

    [Fact]
    public async Task OneOfSeveralOwners_OrAMember_ChangesNoRoles()
    {
        await using Scene scene = await SceneAsync();
        Device dave = await scene.SignInAsync("dave");
        Guid id = await GroupAsync(scene.Alice, scene.Bob, scene.Carol, dave);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/members/{scene.Bob.User}", new { role = "owner" })).Status);
        await SendAsync(scene.Carol, id, "From Carol");
        FollowedConversation bob = await FollowedConversation.StartAsync(scene.Bob, id);

        await DeleteAsync(scene, "alice");
        await DeleteAsync(scene, "carol");

        Assert.Equal(new Dictionary<Guid, string> { [scene.Bob.User] = "owner", [dave.User] = "member" }, await RolesAsync(scene.Bob, id));
        await bob.AssertSameAsFreshAsync();
    }

    [Fact]
    public async Task UserWithOnlyReactions_LeavesThem_AndFollowersLearnTheName()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, scene.Bob, scene.Carol);
        Guid message = await SendAsync(scene.Alice, id, "Like it");
        Assert.Equal(HttpStatusCode.OK, (await scene.Carol.PutAsync($"/api/v1/conversations/{id}/messages/{message}/reactions", new { emoji = "👍", on = true })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Carol.User}")).Status);
        FollowedConversation bob = await FollowedConversation.StartAsync(scene.Bob, id);

        await DeleteAsync(scene, "carol"); // No longer a member: only the reaction ties her to the conversation.

        await bob.AssertSameAsFreshAsync();
        JsonElement shown = Assert.Single((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray());
        JsonElement reaction = Assert.Single(shown.GetProperty("reactions").EnumerateArray());
        Assert.Equal(scene.Carol.User, Assert.Single(reaction.GetProperty("users").EnumerateArray()).GetGuid());
    }

    [Fact]
    public async Task LastAccount_TakesTheConversationAlong()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer direct = await scene.Alice.PostAsync("/api/v1/conversations", new { kind = "direct", with = scene.Bob.User });
        Guid id = direct.Body.GetProperty("id").GetGuid();
        Guid hello = await SendAsync(scene.Alice, id, "Hello");
        FollowedConversation alice = await FollowedConversation.StartAsync(scene.Alice, id);

        await DeleteAsync(scene, "bob");
        await alice.AssertSameAsFreshAsync(); // The direct conversation stays for the one who is left, to read.
        Assert.Equal(1L, await scene.CountAsync("conversations"));
        JsonElement other = Assert.Single((await scene.Alice.GetAsync("/api/v1/conversations")).Body.GetProperty("conversations").EnumerateArray())
            .GetProperty("others")[0];
        Assert.Equal((scene.Bob.User, true), (other.GetProperty("id").GetGuid(), other.GetProperty("removed").GetBoolean()));
        Accounts.Answer refused = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Still there?" });
        Assert.Equal((HttpStatusCode.Conflict, Problems.PersonRemoved), (refused.Status, refused.Type));
        string message = $"/api/v1/conversations/{id}/messages/{hello}";
        Accounts.Answer edit = await scene.Alice.PatchAsync(message, new { text = "Hello?", expectedContentRevision = 1 });
        Accounts.Answer react = await scene.Alice.PutAsync($"{message}/reactions", new { emoji = "👍", on = true });
        Assert.Equal((HttpStatusCode.Conflict, Problems.PersonRemoved), (edit.Status, edit.Type));
        Assert.Equal((HttpStatusCode.Conflict, Problems.PersonRemoved), (react.Status, react.Type));
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync(message)).Status); // The own history stays the user's.
        await alice.AssertSameAsFreshAsync();

        await DeleteAsync(scene, "alice");
        Assert.Equal((0L, 0L), (await scene.CountAsync("conversations"), await scene.CountAsync("messages")));
        string status = (await scene.Server.CommandAsync("status")).Output;
        Assert.Contains("0 groups, 0 direct conversations", status, StringComparison.Ordinal);
        Assert.Contains("2 removed", status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletionWhileAnotherOwnerLeaves_LeavesAnOwner()
    {
        await using Scene scene = await SceneAsync();
        Device dave = await scene.SignInAsync("dave");
        Guid id = await GroupAsync(scene.Alice, scene.Bob, scene.Carol, dave);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/members/{scene.Bob.User}", new { role = "owner" })).Status);
        FollowedConversation carol = await FollowedConversation.StartAsync(scene.Carol, id);

        Task<(int ExitCode, string Output, string Error)> deleted = scene.Server.CommandAsync("user", "delete", "alice", "--yes");
        Accounts.Answer left = await scene.Bob.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Bob.User}");
        Assert.Equal(0, (await deleted).ExitCode);
        Assert.Equal(HttpStatusCode.NoContent, left.Status);

        Dictionary<Guid, string> roles = await RolesAsync(scene.Carol, id);
        Assert.Equal(new[] { scene.Carol.User, dave.User }.Order(), roles.Keys.Order());
        Assert.Contains("owner", roles.Values);
        await carol.AssertSameAsFreshAsync();
    }

    [Fact]
    public async Task ManyConversationsAtOnce_AreNoListButLookAtAll()
    {
        await using Scene scene = await SceneAsync();
        for (int number = 0; number < 17; number++)
        {
            await GroupAsync(scene.Alice, scene.Bob);
        }

        await using Listener bob = await scene.Bob.ListenAsync();
        await DeleteAsync(scene, "alice");
        Assert.Equal("conversations {}", await bob.NextAsync()); // More than 16: the event names none.
    }

    [Fact]
    public async Task RemovedAccount_KeepsNothingPersonal_AndNobodyFindsOrReachesIt()
    {
        await using Scene scene = await SceneAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"/api/v1/directory/{scene.Alice.User}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PutAsync($"/api/v1/directory/{scene.Bob.User}")).Status);
        Guid id = await GroupAsync(scene.Bob, scene.Alice);
        await SendAsync(scene.Alice, id, "Hi");
        await DeleteAsync(scene, "alice");

        Assert.Equal(1L, await PostgresServer.ReadAsync<long>(scene.Connection,
            $"SELECT count(*) FROM users WHERE id = '{scene.Alice.User}' AND login_name = '' AND display_name = 'Removed user' AND email IS NULL AND picture IS NULL AND removed_at IS NOT NULL"));
        foreach (string table in new[] { "devices", "user_settings", "directory" })
        {
            string column = table == "directory" ? "owner_id" : "user_id";
            Assert.Equal(0L, await PostgresServer.ReadAsync<long>(scene.Connection, $"SELECT count(*) FROM {table} WHERE {column} = '{scene.Alice.User}'"));
        }

        Assert.Empty((await scene.Bob.GetAsync("/api/v1/directory")).Body.GetProperty("users").EnumerateArray());
        Assert.Empty((await scene.Bob.GetAsync("/api/v1/users?search=alice")).Body.GetProperty("users").EnumerateArray());
        Assert.Equal(Problems.UserNotFound, (await scene.Bob.PostAsync("/api/v1/conversations", new { kind = "direct", with = scene.Alice.User })).Type);
        Assert.Equal(Problems.UserNotFound, (await scene.Bob.PostAsync($"/api/v1/conversations/{id}/members", new { users = new[] { scene.Alice.User } })).Type);
        Assert.NotEqual(HttpStatusCode.Created, (await scene.Bob.CallAsync(scene.Alice)).Status);
        Assert.Equal(1, (await scene.Bob.GetAsync($"/api/v1/conversations/{id}")).Body.GetProperty("members").GetArrayLength());
        Assert.DoesNotContain("alice", (await scene.Server.CommandAsync("user", "list")).Output, StringComparison.Ordinal);
        Assert.NotEqual(0, (await scene.Server.CommandAsync("user", "delete", "alice", "--yes")).ExitCode);

        // The login is free again: a new account, not the old one.
        Device again = await scene.SignInAsync("alice");
        Assert.NotEqual(scene.Alice.User, again.User);
        Assert.Equal(scene.Alice.User, Assert.Single((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages")
            .EnumerateArray()).GetProperty("author").GetProperty("id").GetGuid());
    }

    /// <summary>Accounts deleted before they stayed left messages without an author: those get one shared deleted account.</summary>
    [Fact]
    public async Task Update_GivesMessagesWithoutAuthorOneRemovedUser()
    {
        Scene scene = await SceneAsync();
        string connection = scene.Connection;
        Guid id = await GroupAsync(scene.Alice, scene.Bob);
        await SendAsync(scene.Alice, id, "From before");
        await scene.DisposeAsync();
        await PostgresServer.ExecuteAsync(connection, """
            UPDATE messages SET author_id = NULL;
            ALTER TABLE users DROP COLUMN removed_at;
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_RemovedAccounts';
            """);

        Assert.Equal(ExitCodes.Stopped, await NexusServer.RunAsync(["migrate", $"--Nexus:Database:ConnectionString={connection}"]));
        Assert.Equal(User.FormerlyDeleted, await PostgresServer.ReadAsync<Guid>(connection, "SELECT author_id FROM messages"));
        Assert.Equal("Removed user", await PostgresServer.ReadAsync<string>(connection, $"SELECT display_name FROM users WHERE id = '{User.FormerlyDeleted}' AND removed_at IS NOT NULL"));
    }

    private static async Task DeleteAsync(Scene scene, string login) =>
        Assert.Equal(0, (await scene.Server.CommandAsync("user", "delete", login, "--yes")).ExitCode);

    private static async Task<Dictionary<Guid, string>> RolesAsync(Device device, Guid id) =>
        (await device.GetAsync($"/api/v1/conversations/{id}")).Body.GetProperty("members").EnumerateArray()
            .ToDictionary(member => member.GetProperty("user").GetProperty("id").GetGuid(), member => member.GetProperty("role").GetString()!);

    private static async Task<Guid> GroupAsync(Device owner, params Device[] members)
    {
        Accounts.Answer created = await owner.PostAsync("/api/v1/conversations", new { kind = "group", name = "Team", members = members.Select(member => member.User).ToArray() });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        return created.Body.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SendAsync(Device device, Guid id, string text)
    {
        Accounts.Answer sent = await device.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        return sent.Body.GetProperty("id").GetGuid();
    }

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
}
