namespace Meety.Nexus.Server.Messaging;

/// <summary>Passes on that somebody is typing. Nothing is saved, and nothing waits: a notice that does not arrive is
/// followed by the next one within seconds.</summary>
public interface ITypingNotices
{
    /// <summary>Somebody is typing in a conversation, or in a thread of it; only <paramref name="users"/> learn of it.</summary>
    void Typing(Guid conversation, Guid user, Guid? thread, IReadOnlyCollection<Guid> users);
}
