using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Discovery;

/// <summary>Settings under <c>Nexus:Discovery</c>: what the discovery document says beyond the build.</summary>
public sealed class DiscoveryOptions
{
    public const string SectionName = "Nexus:Discovery";

    /// <summary>What the operator calls this installation, shown when a server is added. Empty: not said.</summary>
    public string InstallationName { get; set; } = string.Empty;

    public DesktopOptions Desktop { get; set; } = new();
}

/// <summary>Settings under <c>Nexus:Discovery:Desktop</c>.</summary>
public sealed class DesktopOptions
{
    /// <summary>Older versions of Desktop are told to update. Never below what the build needs.</summary>
    public string Minimum { get; set; } = string.Empty;

    /// <summary>Older versions get a quiet notice. Empty: what the build names.</summary>
    public string Recommended { get; set; } = string.Empty;

    /// <summary>Whether the official public release page and its downloads are named too.</summary>
    public bool Official { get; set; } = true;

    /// <summary>Own page with the releases, instead of the official one.</summary>
    public string Releases { get; set; } = string.Empty;

    /// <summary>Own files, named before the official ones; for mirrors and installations without internet.</summary>
    public IList<DownloadOptions> Downloads { get; } = [];
}

public sealed class DownloadOptions
{
    /// <summary>Such as <c>windows-x64</c> or <c>linux-arm64</c>.</summary>
    public string Platform { get; set; } = string.Empty;

    /// <summary>Such as <c>installer</c>, <c>appimage</c> or <c>deb</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>SHA-256 of the file in hexadecimal, if known.</summary>
    public string Sha256 { get; set; } = string.Empty;
}

public sealed partial class DiscoveryOptionsValidator : IValidateOptions<DiscoveryOptions>
{
    /// <summary>Keeps the document far below its 16 KiB.</summary>
    public const int MaxDownloads = 12;

    public const int MaxUrlLength = 500;
    public const int MaxNameLength = 80;

    private const string Section = DiscoveryOptions.SectionName;

    public ValidateOptionsResult Validate(string? name, DiscoveryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];
        if (options.InstallationName.Length > MaxNameLength || options.InstallationName.Any(char.IsControl))
        {
            problems.Add($"{Section}:InstallationName has at most {MaxNameLength} characters, on one line.");
        }

        DesktopOptions desktop = options.Desktop;
        foreach ((string setting, string value) in new[] { ("Minimum", desktop.Minimum), ("Recommended", desktop.Recommended) })
        {
            if (value.Length > 0 && ClientVersion.Parse(value) is null)
            {
                problems.Add($"{Section}:Desktop:{setting} is a version like 1.2.3.");
            }
        }

        if (ClientVersion.Parse(desktop.Minimum) is { } minimum && ClientVersion.Parse(desktop.Recommended) is { } recommended && recommended < minimum)
        {
            problems.Add($"{Section}:Desktop:Recommended is not below Minimum.");
        }

        if (desktop.Releases.Length > 0 && !IsAddress(desktop.Releases))
        {
            problems.Add($"{Section}:Desktop:Releases is an https address, or a path below the server's address.");
        }

        if (desktop.Downloads.Count > MaxDownloads)
        {
            problems.Add($"{Section}:Desktop:Downloads has at most {MaxDownloads} files.");
        }

        for (int index = 0; index < desktop.Downloads.Count; index++)
        {
            DownloadOptions download = desktop.Downloads[index];
            string setting = $"{Section}:Desktop:Downloads:{index}";
            if (!Word().IsMatch(download.Platform) || !Word().IsMatch(download.Kind))
            {
                problems.Add($"{setting}: Platform and Kind are short lowercase words with hyphens, like windows-x64 and installer.");
            }

            if (!IsAddress(download.Url))
            {
                problems.Add($"{setting}:Url is an https address, or a path below the server's address.");
            }

            if (download.Sha256.Length > 0 && !Sha256().IsMatch(download.Sha256))
            {
                problems.Add($"{setting}:Sha256 has 64 hexadecimal digits.");
            }
        }

        return problems.Count > 0 ? ValidateOptionsResult.Fail(problems) : ValidateOptionsResult.Success;
    }

    /// <summary>Clients open nothing else: no plain http, no other schemes.</summary>
    internal static bool IsAddress(string value) =>
        value.Length is > 0 and <= MaxUrlLength && !value.Any(char.IsWhiteSpace)
        && (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal)
            || Uri.TryCreate(value, UriKind.Absolute, out Uri? address) && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256();
}
