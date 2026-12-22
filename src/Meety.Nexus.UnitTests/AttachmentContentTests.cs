using Meety.Nexus.Server.Messaging;

namespace Meety.Nexus.UnitTests;

public sealed class AttachmentContentTests
{
    [Theory]
    [InlineData("photo.png", "photo.png")]
    [InlineData("C:\\Users\\me\\photo.png", "photo.png")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(" report .pdf. ", "report .pdf")]
    [InlineData("in\u0000voice\u202E.txt", "invoice.txt")]
    [InlineData("Cafe\u0301.txt", "Café.txt")]
    [InlineData("../", null)]
    [InlineData(" . ", null)]
    [InlineData(null, null)]
    public void Name_KeepsOnlyWhatIsSafeToShow(string? given, string? expected) => Assert.Equal(expected, AttachmentContent.CleanName(given));

    [Fact]
    public void LongName_IsCutBetweenWholeCharacters()
    {
        string name = new string('a', 254) + "👍🏽.txt";
        string clean = AttachmentContent.CleanName(name)!;
        Assert.True(clean.Length <= 255);
        Assert.Equal(new string('a', 254), clean); // The emoji with its skin tone does not fit whole.
    }

    [Fact]
    public void Pictures_AreKnownByTheirBytes_WithTheirSize()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 1, 0, 0, 0, 0, 200];
        Assert.Equal(new FileFacts("image/png", 256, 200), AttachmentContent.Inspect(png, "text/html"));

        byte[] gif = [.. "GIF89a"u8, 10, 0, 20, 0];
        Assert.Equal(new FileFacts("image/gif", 10, 20), AttachmentContent.Inspect(gif, null));

        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0, 30, 0, 40, 3];
        Assert.Equal(new FileFacts("image/jpeg", 40, 30), AttachmentContent.Inspect(jpeg, "image/png"));
    }

    [Fact]
    public void DeclaredPicture_ThatIsNone_IsNotShownAsOne()
    {
        FileFacts facts = AttachmentContent.Inspect("<svg onload=alert(1)>"u8, "image/svg+xml");
        Assert.Equal(AttachmentContent.Unknown, facts.ContentType);
        Assert.False(AttachmentContent.MayShowInline(facts.ContentType));
        Assert.False(AttachmentContent.MayShowInline("image/svg+xml"));
        Assert.True(AttachmentContent.MayShowInline("image/webp"));
    }

    [Theory]
    [InlineData("video/mp4", true)]
    [InlineData("audio/mpeg", true)]
    [InlineData("audio/ogg", true)]
    [InlineData("application/pdf", false)]
    [InlineData("text/html", false)]
    [InlineData("text/plain", false)]
    [InlineData("image/svg+xml", false)]
    [InlineData("video/x-msvideo", false)]
    public void SoundAndVideo_ThatBrowsersPlay_AreShown_NothingThatCouldRun(string contentType, bool shown) =>
        Assert.Equal(shown, AttachmentContent.MayShowInline(contentType));

    [Theory]
    [InlineData("%PDF-1.7", null, "application/pdf")]
    [InlineData("PK\u0003\u0004", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("%PDF-1.7", "image/png", "application/pdf")]
    [InlineData("hello", "text/plain", "text/plain")]
    [InlineData("hello", "not a type", "application/octet-stream")]
    [InlineData("hello", null, "application/octet-stream")]
    public void OtherFiles_KeepAWellFormedDeclaredType(string bytes, string? declared, string expected) =>
        Assert.Equal(expected, AttachmentContent.Inspect(System.Text.Encoding.Latin1.GetBytes(bytes), declared).ContentType);
}
