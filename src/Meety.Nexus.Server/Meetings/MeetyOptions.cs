using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Settings under <c>Nexus:Meety</c>: where meetings come from.</summary>
public sealed class MeetyOptions
{
    public const string SectionName = "Nexus:Meety";

    /// <summary>Address of Meety as people open it. Links to meetings must have it.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>Address for the requests of this server, for example inside a container network.
    /// Empty: the public one.</summary>
    public string ApiUrl { get; set; } = string.Empty;

    /// <summary>A key of Meety's integration API.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>The secret with which Meety signs its notifications. Empty: Nexus takes none, and reconciles only.</summary>
    public string NotificationSecret { get; set; } = string.Empty;

    /// <summary>The key id that Meety names with the signature; only notifications with it are taken.</summary>
    public string NotificationKeyId { get; set; } = string.Empty;

    internal bool TakesNotifications => NotificationSecret.Length > 0;

    internal Uri PublicAddress => new(PublicUrl);

    internal Uri ApiAddress => new(string.IsNullOrWhiteSpace(ApiUrl) ? PublicUrl : ApiUrl);
}

public sealed class MeetyOptionsValidator : IValidateOptions<MeetyOptions>
{
    private const int MinimumSecretLength = 32;

    public ValidateOptionsResult Validate(string? name, MeetyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];
        if (!IsAddress(options.PublicUrl, out Uri? address))
        {
            failures.Add($"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)} must be Meety's address without a path, like https://meet.example.com.");
        }
        else if (address.Scheme != "https" && !address.IsLoopback)
        {
            failures.Add($"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)} must use https, except on this machine (127.0.0.1 or localhost).");
        }

        if (!string.IsNullOrWhiteSpace(options.ApiUrl) && !IsAddress(options.ApiUrl, out _))
        {
            failures.Add($"{MeetyOptions.SectionName}:{nameof(MeetyOptions.ApiUrl)} must be an address without a path, like http://meety:8080, or empty.");
        }

        // The value itself is never named, also not a wrong one.
        if (options.ApiKey.Length == 0 || options.ApiKey.Any(character => character is <= ' ' or > '~'))
        {
            failures.Add($"{MeetyOptions.SectionName}:{nameof(MeetyOptions.ApiKey)} must be a key of Meety's integration API.");
        }

        if (options.NotificationSecret.Length > 0
            && (options.NotificationSecret.Length < MinimumSecretLength || options.NotificationSecret.Any(character => character is <= ' ' or > '~')))
        {
            failures.Add($"{MeetyOptions.SectionName}:{nameof(MeetyOptions.NotificationSecret)} must be Meety's notification secret, at least {MinimumSecretLength} characters, or empty.");
        }

        if (options.NotificationSecret.Length > 0 != options.NotificationKeyId.Length > 0
            || options.NotificationKeyId.Length > 32 || !options.NotificationKeyId.All(char.IsAsciiLetterOrDigit))
        {
            failures.Add($"{MeetyOptions.SectionName}:{nameof(MeetyOptions.NotificationKeyId)} must be Meety's notification key id, 1 to 32 letters or digits, set together with the secret.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsAddress(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? address) =>
        Uri.TryCreate(text, UriKind.Absolute, out address) && address.Scheme is "http" or "https"
        && address.PathAndQuery == "/" && address.Fragment.Length == 0 && address.UserInfo.Length == 0;
}
