using System.Net;
using System.Text.Json;

namespace Meety.Nexus.IntegrationTests;

/// <summary>An administrator deletes an account: the conversations go on without it, and every device that follows them
/// learns what changed.</summary>
public sealed class DeletedAccountTests(PostgresServer postgres)
{
    [Fact]
    public async Task LastOwner_LeavesAllMembersAsOwners_AndFollowersLoseTheName()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, scene.Bob, scene.Carol);
        await SendAsync(scene.Alice, id, "From Alice");
        FollowedConversation bob = await FollowedConversation.StartAsync(scene.Bob, id);
        await DeleteAsync(scene, "alice");

        Assert.Equal(new Dictionary<Guid, string> { [scene.Bob.User] = "owner", [scene.Carol.User] = "owner" }, await RolesAsync(scene.Bob, id));
        await bob.AssertSameAsFreshAsync();
        JsonElement message = Assert.Single((await scene.Bob.GetAsync($"/api/v1/conversations/{id}/messages")).Body.GetProperty("messages").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, message.GetProperty("author").ValueKind);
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
    public async Task UserWithOnlyReactions_TakesThemAlong_AndFollowersLearnIt()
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
        Assert.Empty(shown.GetProperty("reactions").EnumerateArray());
    }

    [Fact]
    public async Task LastAccount_TakesTheConversationAlong()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer direct = await scene.Alice.PostAsync("/api/v1/conversations", new { kind = "direct", with = scene.Bob.User });
        Guid id = direct.Body.GetProperty("id").GetGuid();
        await SendAsync(scene.Alice, id, "Hello");
        FollowedConversation alice = await FollowedConversation.StartAsync(scene.Alice, id);

        await DeleteAsync(scene, "bob");
        await alice.AssertSameAsFreshAsync(); // The direct conversation stays for the one who is left.
        Assert.Equal(1L, await scene.CountAsync("conversations"));

        await DeleteAsync(scene, "alice");
        Assert.Equal((0L, 0L), (await scene.CountAsync("conversations"), await scene.CountAsync("messages")));
        Assert.Contains("0 groups, 0 direct conversations", (await scene.Server.CommandAsync("status")).Output, StringComparison.Ordinal);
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
