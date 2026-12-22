using System.Net;
using System.Text.Json;

namespace Meety.Nexus.IntegrationTests;

/// <summary>
/// What a device knows of a conversation when it follows it as the clients do: one full read, then only the changes
/// since the version it has (<c>?since=</c>), within what the member may see (<c>visibleAfter</c>). After an
/// operation, <see cref="AssertSameAsFreshAsync"/> compares this copy with a fresh full read: a difference is a change
/// that other devices would never learn.
/// </summary>
/// <remarks>Every operation that changes members, messages, reactions or files should leave the two equal, also
/// when an administrator or a background job made the change.</remarks>
internal sealed class FollowedConversation
{
    private readonly Device _device;
    private readonly Guid _id;
    private readonly Guid? _thread;
    private Dictionary<Guid, string> _messages = [];
    private long _version;

    private FollowedConversation(Device device, Guid id, Guid? thread)
    {
        _device = device;
        _id = id;
        _thread = thread;
    }

    /// <summary>How often the server said that there were too many changes, so that the copy was read again.</summary>
    public int Restarts { get; private set; }

    /// <summary>Starts to follow the conversation, or one thread of it, with a full read.</summary>
    public static async Task<FollowedConversation> StartAsync(Device device, Guid id, Guid? thread = null)
    {
        FollowedConversation followed = new(device, id, thread);
        (followed._messages, followed._version) = await followed.ReadAllAsync();
        return followed;
    }

    /// <summary>Takes in the changes since the version it has, as a client does after an event.</summary>
    public async Task CatchUpAsync()
    {
        JsonElement page = await GetAsync($"since={_version}");
        if (!page.GetProperty("complete").GetBoolean())
        {
            // Too many changes: a client starts again from a full read.
            Restarts++;
            (_messages, _version) = await ReadAllAsync();
            return;
        }

        foreach (JsonElement message in page.GetProperty("messages").EnumerateArray())
        {
            _messages[message.GetProperty("id").GetGuid()] = message.GetRawText();
        }

        _version = page.GetProperty("version").GetInt64();
        long floor = await VisibleAfterAsync();
        _messages = _messages.Where(pair => SequenceOf(pair.Value) > floor).ToDictionary();
    }

    /// <summary>Catches up, then fails with every message that differs from a fresh full read.</summary>
    public async Task AssertSameAsFreshAsync()
    {
        await CatchUpAsync();
        (Dictionary<Guid, string> fresh, _) = await ReadAllAsync();
        string[] differences =
        [
            .. fresh.Keys.Union(_messages.Keys)
                .Where(key => !fresh.TryGetValue(key, out string? now) || !_messages.TryGetValue(key, out string? known) || now != known)
                .Select(key => $"{key}:\n  followed {_messages.GetValueOrDefault(key) ?? "(missing)"}\n  fresh    {fresh.GetValueOrDefault(key) ?? "(missing)"}"),
        ];
        Assert.True(differences.Length == 0, $"The followed copy differs from a fresh read in {differences.Length} message(s):\n{string.Join('\n', differences)}");
    }

    /// <summary>All pages, from the newest back to the first. The version is that of the first page: changes after
    /// it come with the next catch-up.</summary>
    private async Task<(Dictionary<Guid, string> Messages, long Version)> ReadAllAsync()
    {
        Dictionary<Guid, string> messages = [];
        JsonElement page = await GetAsync("limit=100");
        long version = page.GetProperty("version").GetInt64();
        for (; ; )
        {
            JsonElement[] rows = [.. page.GetProperty("messages").EnumerateArray()];
            foreach (JsonElement message in rows)
            {
                messages[message.GetProperty("id").GetGuid()] = message.GetRawText();
            }

            if (page.GetProperty("complete").GetBoolean() || rows.Length == 0)
            {
                return (messages, version);
            }

            page = await GetAsync($"before={rows[0].GetProperty("sequence").GetInt64()}&limit=100");
        }
    }

    private async Task<JsonElement> GetAsync(string query)
    {
        string thread = _thread is { } root ? $"&thread={root}" : string.Empty;
        Accounts.Answer answer = await _device.GetAsync($"/api/v1/conversations/{_id}/messages?{query}{thread}");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Body;
    }

    private async Task<long> VisibleAfterAsync()
    {
        Accounts.Answer details = await _device.GetAsync($"/api/v1/conversations/{_id}");
        Assert.Equal(HttpStatusCode.OK, details.Status);
        return details.Body.GetProperty("visibleAfter").GetInt64();
    }

    private static long SequenceOf(string message)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        return document.RootElement.GetProperty("sequence").GetInt64();
    }
}
