using System.Globalization;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Where a client stands in the changes of one conversation: the version it has seen and the floor of its view
/// (<see cref="Storage.ConversationMember.VisibleAfter"/>). Clients keep it as an opaque text. A floor that has moved
/// since means that the client's messages are no longer the view: it begins again.</summary>
public readonly record struct MessagePosition(long Version, long Floor)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Version}.{Floor}");

    /// <returns><c>null</c> if it is no position.</returns>
    public static MessagePosition? Parse(string? text)
    {
        string[] parts = (text ?? string.Empty).Split('.');
        return parts.Length == 2
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long version)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long floor)
            ? new MessagePosition(version, floor)
            : null;
    }
}
