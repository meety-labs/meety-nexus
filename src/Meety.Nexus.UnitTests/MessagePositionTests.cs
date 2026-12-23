using Meety.Nexus.Server.Messaging;

namespace Meety.Nexus.UnitTests;

public sealed class MessagePositionTests
{
    [Fact]
    public void Position_ComesBackAsItWasGiven()
    {
        MessagePosition position = new(261, 12);
        Assert.Equal("261.12", position.ToString());
        Assert.Equal(position, MessagePosition.Parse(position.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("1.2.3")]
    [InlineData("-1.0")]
    [InlineData("1.x")]
    [InlineData(" 1.0")]
    [InlineData("1,0")]
    public void AnythingElse_IsNoPosition(string? text) => Assert.Null(MessagePosition.Parse(text));

    [Fact]
    public void Fingerprint_IsTheSameSend_WhateverTheOrderOfFiles()
    {
        Guid conversation = Guid.NewGuid();
        Guid[] files = [Guid.NewGuid(), Guid.NewGuid()];
        byte[] sent = ConversationMessages.Fingerprint(conversation, null, "Hi", files);
        Assert.Equal(sent, ConversationMessages.Fingerprint(conversation, null, "Hi", [files[1], files[0], files[1]]));
        Assert.Equal(32, sent.Length);
        Assert.NotEqual(sent, ConversationMessages.Fingerprint(conversation, Guid.NewGuid(), "Hi", files));
        Assert.NotEqual(sent, ConversationMessages.Fingerprint(conversation, null, "Hi!", files));
        Assert.NotEqual(sent, ConversationMessages.Fingerprint(conversation, null, "Hi", [files[0]]));
        Assert.NotEqual(sent, ConversationMessages.Fingerprint(Guid.NewGuid(), null, "Hi", files));
    }
}
