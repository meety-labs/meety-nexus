using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.UnitTests;

public sealed class MeetingLinksTests
{
    [Theory]
    [InlineData("https://meet.test", "https://meet.test/conference/abc")]
    [InlineData("https://meet.test", "https://meet.test/conference/abc?launch=1#x")]
    [InlineData("https://meet.test", "https://MEET.test:443/conference/abc")]
    [InlineData("https://meet.test:8443", "https://meet.test:8443/conference/abc")]
    [InlineData("http://127.0.0.1:5184", "http://127.0.0.1:5184/conference/abc")]
    public void LeadsTo_ItsOwnMeety(string meety, string link) => Assert.True(MeetingLinks.LeadsTo(new Uri(meety), link, "abc"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("/conference/abc")]
    [InlineData("//meet.test/conference/abc")]
    [InlineData("http://meet.test/conference/abc")]
    [InlineData("http://meet.test:443/conference/abc")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://other.test/conference/abc")]
    [InlineData("https://sub.meet.test/conference/abc")]
    [InlineData("https://meet.test.evil.test/conference/abc")]
    [InlineData("https://meet.test./conference/abc")]
    [InlineData("https://meet.test:8443/conference/abc")]
    [InlineData("https://meet.test@evil.test/conference/abc")]
    [InlineData("https://meet.test:443@evil.test/conference/abc")]
    [InlineData("https://somebody@meet.test/conference/abc")]
    [InlineData("https://evil.test\\@meet.test/conference/abc")]
    [InlineData("https://meet.test\\.evil.test/conference/abc")]
    [InlineData(" https://meet.test/conference/abc")]
    [InlineData("https://meet.test/conference/\tabc")]
    [InlineData("https://meet.test/conference/abc\n")]
    [InlineData("https://m\u0435et.test/conference/abc")] // a Cyrillic letter
    [InlineData("https://meet.test")] // Meety, but not this meeting
    [InlineData("https://meet.test/conference/other")]
    [InlineData("https://meet.test/conference/abc/")]
    [InlineData("https://meet.test/elsewhere?to=/conference/abc")]
    [InlineData("https://meet.test/elsewhere#/conference/abc")]
    [InlineData("https://meet.test/conference/ABC")]
    public void LeadsTo_SomewhereElse_IsNoticed(string? link) => Assert.False(MeetingLinks.LeadsTo(new Uri("https://meet.test"), link, "abc"));

    [Fact]
    public void LeadsTo_HasALimitedLength()
    {
        const string Start = "https://meet.test/";
        string key = new('a', 2048 - Start.Length);
        Assert.True(MeetingLinks.LeadsTo(new Uri("https://meet.test"), Start + key, key));
        Assert.False(MeetingLinks.LeadsTo(new Uri("https://meet.test"), $"{Start}{key}a", $"{key}a"));
    }

    [Theory]
    [InlineData("https://meet.test", "https://meet.test/join#sealed")]
    [InlineData("https://meet.test", "https://MEET.test:443/join#a")]
    [InlineData("http://127.0.0.1:5184", "http://127.0.0.1:5184/join#sealed")]
    public void IsAdmission_ToItsOwnMeety(string meety, string link) => Assert.True(MeetingLinks.IsAdmission(new Uri(meety), link));

    [Theory]
    [InlineData(null)]
    [InlineData("https://meet.test/join")]
    [InlineData("https://meet.test/join#")]
    [InlineData("https://meet.test/join?x=1#sealed")]
    [InlineData("https://meet.test/join/#sealed")]
    [InlineData("https://meet.test/conference/abc#sealed")]
    [InlineData("https://other.test/join#sealed")]
    [InlineData("https://meet.test@evil.test/join#sealed")]
    [InlineData("http://meet.test/join#sealed")]
    [InlineData("https://meet.test/join#seal ed")]
    public void IsAdmission_ElsewhereOrWithoutAdmission_IsNoticed(string? link) => Assert.False(MeetingLinks.IsAdmission(new Uri("https://meet.test"), link));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void LeadsTo_WithoutKey_IsNoMeeting(string? key) =>
        Assert.False(MeetingLinks.LeadsTo(new Uri("https://meet.test"), "https://meet.test/conference/", key));

    [Theory]
    [InlineData("https://meet.test", "", true)]
    [InlineData("https://meet.test:8443/", "http://meety:8080", true)]
    [InlineData("http://localhost:5184", "", true)]
    [InlineData("http://127.0.0.1:5184", "", true)]
    [InlineData("", "", false)]
    [InlineData("meet.test", "", false)]
    [InlineData("http://meet.test", "", false)]
    [InlineData("ftp://meet.test", "", false)]
    [InlineData("https://meet.test/path", "", false)]
    [InlineData("https://meet.test/?a=b", "", false)]
    [InlineData("https://somebody@meet.test", "", false)]
    [InlineData("https://meet.test", "meety:8080", false)]
    [InlineData("https://meet.test", "http://meety:8080/path", false)]
    public void Settings_AreAddressesOnly(string publicUrl, string apiUrl, bool valid) =>
        Assert.Equal(valid, Validate(new MeetyOptions { PublicUrl = publicUrl, ApiUrl = apiUrl, ApiKey = "key" }).Succeeded);

    [Theory]
    [InlineData("")]
    [InlineData("secret value")]
    [InlineData("secret\n")]
    public void Settings_UnusableKey_IsNamedWithoutItsValue(string key)
    {
        ValidateOptionsResult result = Validate(new MeetyOptions { PublicUrl = "https://meet.test", ApiKey = key });
        Assert.Contains("Nexus:Meety:ApiKey", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("0123456789abcdef0123456789abcdef", "1", true)]
    [InlineData("0123456789abcdef0123456789abcdef", "", false)]
    [InlineData("", "1", false)]
    [InlineData("0123456789abcdef0123456789abcde", "1", false)]
    [InlineData("0123456789abcdef 123456789abcdef", "1", false)]
    [InlineData("0123456789abcdef0123456789abcdef", "k-1", false)]
    [InlineData("0123456789abcdef0123456789abcdef", "123456789012345678901234567890123", false)]
    public void Settings_NotificationSecret_ComesWithAKeyId(string secret, string keyId, bool valid)
    {
        ValidateOptionsResult result = Validate(new MeetyOptions
        {
            PublicUrl = "https://meet.test",
            ApiKey = "key",
            NotificationSecret = secret,
            NotificationKeyId = keyId,
        });
        Assert.Equal(valid, result.Succeeded);
        Assert.DoesNotContain("0123456789", result.FailureMessage ?? string.Empty, StringComparison.Ordinal);
    }

    private static ValidateOptionsResult Validate(MeetyOptions options) => new MeetyOptionsValidator().Validate(null, options);
}
