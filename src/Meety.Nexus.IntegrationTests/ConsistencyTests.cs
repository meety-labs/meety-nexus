using System.Net;
using System.Text.Json;

namespace Meety.Nexus.IntegrationTests;

/// <summary>After every kind of change, a device that follows a conversation by its changes knows the same as a
/// fresh read (<see cref="FollowedConversation"/>).</summary>
public sealed class ConsistencyTests(PostgresServer postgres)
{
    [Fact]
    public async Task MessagesEditsDeletionsReactionsAndReplies_ReachAFollower()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, scene.Bob, scene.Carol);
        Guid first = await SendAsync(scene.Alice, id, "One");
        FollowedConversation bob = await FollowedConversation.StartAsync(scene.Bob, id);

        Guid second = await SendAsync(scene.Carol, id, "Two");
        await bob.AssertSameAsFreshAsync();

        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/messages/{first}", new { text = "One, corrected", expectedContentRevision = 1 })).Status);
        await bob.AssertSameAsFreshAsync();

        foreach (Device device in (Device[])[scene.Carol, scene.Bob])
        {
            Assert.Equal(HttpStatusCode.OK, (await device.PutAsync($"/api/v1/conversations/{id}/messages/{first}/reactions", new { emoji = "👍", on = true })).Status);
        }

        await bob.AssertSameAsFreshAsync();
        Assert.Equal(HttpStatusCode.OK, (await scene.Carol.PutAsync($"/api/v1/conversations/{id}/messages/{first}/reactions", new { emoji = "👍", on = false })).Status);
        await bob.AssertSameAsFreshAsync();

        FollowedConversation thread = await FollowedConversation.StartAsync(scene.Bob, id, first);
        Guid reply = await SendAsync(scene.Carol, id, "A reply", thread: first);
        await bob.AssertSameAsFreshAsync(); // The root counts its replies.
        await thread.AssertSameAsFreshAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{id}/messages/{reply}")).Status);
        await bob.AssertSameAsFreshAsync();
        await thread.AssertSameAsFreshAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.DeleteAsync($"/api/v1/conversations/{id}/messages/{second}")).Status);
        await bob.AssertSameAsFreshAsync();

        // Carol leaves: her messages stay, with her name.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/members/{scene.Carol.User}")).Status);
        await bob.AssertSameAsFreshAsync();
        Assert.Equal(0, bob.Restarts);
    }

    [Fact]
    public async Task FilesSentAndTakenAwayInAnEdit_ReachAFollower()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await GroupAsync(scene.Alice, scene.Bob);
        FollowedConversation bob = await FollowedConversation.StartAsync(scene.Bob, id);

        Guid[] files = [await UploadAsync(scene.Alice, id, "a.txt"), await UploadAsync(scene.Alice, id, "b.txt")];
        Accounts.Answer sent = await scene.Alice.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text = "Files", attachments = files });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        Guid message = sent.Body.GetProperty("id").GetGuid();
        await bob.AssertSameAsFreshAsync();

        Guid added = await UploadAsync(scene.Alice, id, "c.txt");
        Accounts.Answer edited = await scene.Alice.PatchAsync($"/api/v1/conversations/{id}/messages/{message}", new { text = "Files", attachments = new[] { files[1], added }, expectedContentRevision = 1 });
        Assert.Equal(HttpStatusCode.OK, edited.Status);
        await bob.AssertSameAsFreshAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/conversations/{id}/messages/{message}")).Status);
        await bob.AssertSameAsFreshAsync();
    }

    private static async Task<Guid> GroupAsync(Device owner, params Device[] members)
    {
        Accounts.Answer created = await owner.PostAsync("/api/v1/conversations", new { kind = "group", name = "Team", members = members.Select(member => member.User).ToArray() });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        return created.Body.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> SendAsync(Device device, Guid id, string text, Guid? thread = null)
    {
        Accounts.Answer sent = await device.PostAsync($"/api/v1/conversations/{id}/messages", new { requestId = Guid.NewGuid(), text, threadId = thread });
        Assert.Equal(HttpStatusCode.Created, sent.Status);
        return sent.Body.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> UploadAsync(Device device, Guid id, string name)
    {
        Accounts.Answer uploaded = await device.UploadAsync(id, name, [1, 2, 3]);
        Assert.Equal(HttpStatusCode.Created, uploaded.Status);
        return uploaded.Body.GetProperty("id").GetGuid();
    }

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
}
