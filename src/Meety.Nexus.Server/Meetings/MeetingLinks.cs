namespace Meety.Nexus.Server.Meetings;

/// <summary>Checks the links that Meety answers with, before anybody gets them.</summary>
public static class MeetingLinks
{
    /// <summary>Where Meety's page enters a meeting with an admission.</summary>
    public const string JoinPath = "/join";

    private const int MaxLength = 2048;

    /// <summary>Whether a planned meeting's link leads to the configured Meety. It compares the parts and not the
    /// text: <c>https://meet.example.com.evil.org</c> and <c>https://meet.example.com@evil.org</c>
    /// begin like the right address.</summary>
    /// <param name="meety">Its address for people.</param>
    /// <param name="link">What Meety calls the link to the meeting.</param>
    /// <param name="key">The key of the meeting. Meety promises that it is the last part of the link, so a
    /// link to another page is noticed. What stands before it is Meety's own business.</param>
    public static bool LeadsTo(Uri meety, string? link, string? key) =>
        IsOnMeety(meety, link, out Uri? address) && key is { Length: > 0 } && address.AbsolutePath.Split('/')[^1] == key;

    /// <summary>Whether a link is an admission to Meety's page: its own address, the path of the page, and the sealed
    /// admission after <c>#</c>, which browsers send to no server.</summary>
    public static bool IsAdmission(Uri meety, string? link) =>
        IsOnMeety(meety, link, out Uri? address) && address.AbsolutePath == JoinPath && address.Query.Length == 0 && address.Fragment.Length > 1;

    private static bool IsOnMeety(Uri meety, string? link, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? address)
    {
        ArgumentNullException.ThrowIfNull(meety);
        address = null;

        // Browsers leave out some of these characters or read them differently.
        return link is { Length: > 0 and <= MaxLength }
            && link.All(character => character is > ' ' and <= '~' and not '\\')
            && Uri.TryCreate(link, UriKind.Absolute, out address)
            && address.Scheme == meety.Scheme
            && string.Equals(address.IdnHost, meety.IdnHost, StringComparison.OrdinalIgnoreCase)
            && address.Port == meety.Port
            && address.UserInfo.Length == 0;
    }
}
