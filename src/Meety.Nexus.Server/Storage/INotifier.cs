namespace Meety.Nexus.Server.Storage;

/// <summary>Learns after the commit whose data has changed, and tells somebody else. It returns at
/// once and waits for nothing. Work that takes longer needs a queue of its own. Nothing that goes
/// wrong here changes the result of the change.</summary>
public interface INotifier
{
    /// <param name="revisions">The users whose calls have changed, each with the new revision. Two
    /// changes can arrive in the wrong order; the higher number is the newer one.</param>
    void Changed(IReadOnlyDictionary<Guid, long> revisions);

    /// <summary>These devices were removed. Whoever tells devices something has to stop telling them.</summary>
    void SignedOut(IReadOnlyCollection<Guid> devices)
    {
    }

    /// <summary>Something in the conversations of these users has changed: messages, members, names.</summary>
    void ConversationsChanged(IReadOnlyCollection<Guid> users)
    {
    }

    /// <summary>Somebody is typing in a conversation, or in a thread of it. Not saved, and only for these users.</summary>
    void Typing(Guid conversation, Guid user, Guid? thread, IReadOnlyCollection<Guid> users)
    {
    }

    /// <summary>Something may have changed, or <see cref="Changed"/> has failed. Whoever listens for
    /// these users has to look again.</summary>
    void Uncertain(IReadOnlyCollection<Guid> users);
}
