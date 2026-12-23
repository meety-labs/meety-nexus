using System.Net;
using System.Text.Json;

namespace Meety.Nexus.IntegrationTests;

/// <summary>
/// What a device knows of a conversation when it follows it as the clients do: one full read, then only the changes
/// after the position it has (<c>changes?after=</c>), within what the member may see (<c>visibleAfter</c>). After an
/// operation, <see cref="AssertSameAsFreshAsync"/> compares this copy with a fresh full read: a difference is a change
/// that other devices would never learn.
/// </summary>
/// <remarks>Every operation that changes members, messages, reactions or files should leave the two equal, also
/// when an administrator or a background job made the change. A thread is followed as its message and its replies.</remarks>
internal sealed class FollowedConversation
{
    private readonly Device _device;
    private readonly Guid _id;
    private readonly Guid? _thread;
    private Dictionary<Guid, string> _messages = [];
    private string _position = string.Empty;

    private FollowedConversation(Device device, Guid id, Guid? thread)
    {
        _device = device;
        _id = id;
        _thread = thread;
    }

    /// <summary>How often the server said that the view is another one, so that the copy was read again.</summary>
    public int Restarts { get; private set; }

    /// <summary>Starts to follow the conversation, or one thread of it, with a full read.</summary>
    public static async Task<FollowedConversation> StartAsync(Device device, Guid id, Guid? thread = null)
    {
        FollowedConversation followed = new(device, id, thread);
        (followed._messages, followed._position) = await followed.ReadAllAsync();
        return followed;
    }

    /// <summary>Takes in the changes after the position it has, as a client does after an event.</summary>
    public async Task CatchUpAsync()
    {
        JsonElement page;
        do
        {
            page = await GetAsync($"changes?after={_position}");
            if (page.GetProperty("reset").GetBoolean())
            {
                Restarts++;
                (_messages, _position) = await ReadAllAsync();
                return;
            }

            foreach (JsonElement message in page.GetProperty("messages").EnumerateArray().Where(Belongs))
            {
                _messages[message.GetProperty("id").GetGuid()] = message.GetRawText();
            }

            _position = page.GetProperty("position").GetString()!;
        }
        while (page.GetProperty("hasMore").GetBoolean());

        long floor = page.GetProperty("visibleAfter").GetInt64();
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

    /// <summary>Messages of the conversation, or the message of the thread and its replies.</summary>
    private bool Belongs(JsonElement message)
    {
        Guid? thread = message.GetProperty("threadId").ValueKind == JsonValueKind.Null ? null : message.GetProperty("threadId").GetGuid();
        return _thread is { } root ? thread == root || message.GetProperty("id").GetGuid() == root : thread is null;
    }

    /// <summary>All pages, from the newest back to the first. The position is that of the first page: changes after
    /// it come with the next catch-up.</summary>
    private async Task<(Dictionary<Guid, string> Messages, string Position)> ReadAllAsync()
    {
        Dictionary<Guid, string> messages = [];
        string pages = _thread is { } root ? $"threads/{root}/replies" : "messages";
        JsonElement page = await GetAsync($"{pages}?limit=100");
        string position = page.GetProperty("position").GetString()!;
        if (page.TryGetProperty("root", out JsonElement first))
        {
            messages[first.GetProperty("id").GetGuid()] = first.GetRawText();
        }

        for (; ; )
        {
            JsonElement[] rows = [.. page.GetProperty("messages").EnumerateArray()];
            foreach (JsonElement message in rows)
            {
                messages[message.GetProperty("id").GetGuid()] = message.GetRawText();
            }

            if (page.GetProperty("complete").GetBoolean() || rows.Length == 0)
            {
                return (messages, position);
            }

            page = await GetAsync($"{pages}?before={rows[0].GetProperty("sequence").GetInt64()}&limit=100");
        }
    }

    private async Task<JsonElement> GetAsync(string query)
    {
        Accounts.Answer answer = await _device.GetAsync($"/api/v1/conversations/{_id}/{query}");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        return answer.Body;
    }

    private static long SequenceOf(string message)
    {
        using JsonDocument document = JsonDocument.Parse(message);
        return document.RootElement.GetProperty("sequence").GetInt64();
    }
}
