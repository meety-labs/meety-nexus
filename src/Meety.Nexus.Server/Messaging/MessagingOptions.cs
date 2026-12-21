using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Settings under <c>Nexus:Messages</c>: conversations between users.</summary>
public sealed class MessagingOptions
{
    public const string SectionName = "Nexus:Messages";

    /// <summary>Off: no conversations can be read or written, and the clients hide them. Nothing is deleted.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Members of a group, with its owners.</summary>
    [Range(2, 1000)]
    public int MaxMembers { get; set; } = 100;

    /// <summary>Messages that one user can send in a minute, in all conversations together.</summary>
    [Range(1, 10_000)]
    public int MessagesPerMinute { get; set; } = 60;

    /// <summary>Conversations that one user can create in an hour.</summary>
    [Range(1, 10_000)]
    public int ConversationsPerHour { get; set; } = 30;
}
