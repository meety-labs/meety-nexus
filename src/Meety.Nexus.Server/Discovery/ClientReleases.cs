namespace Meety.Nexus.Server.Discovery;

/// <summary>What the build says about the clients it was released and tested with. The release of a new contract
/// sets the versions of Desktop that work with it; until then nothing is said about them.</summary>
public static class ClientReleases
{
    public const string DesktopReleases = "https://github.com/russlank/meety-nexus-desktop/releases";

    /// <summary>The oldest Desktop that speaks <see cref="ClientContract.Oldest"/>. <c>null</c> until it is released.</summary>
    public static readonly ClientVersion? DesktopMinimum;

    /// <summary>The Desktop that this release was tested with. <c>null</c> until it is released.</summary>
    public static readonly ClientVersion? DesktopRecommended;

    /// <summary>The files of an official release of Desktop, as its release workflow names them.</summary>
    public static IReadOnlyList<DownloadOptions> DesktopDownloads(ClientVersion version)
    {
        string at = $"{DesktopReleases}/download/v{version}/";
        return
        [
            Download("windows-x64", "installer", $"{at}meety-nexus-desktop-setup-{version}-x64.exe"),
            Download("windows-arm64", "installer", $"{at}meety-nexus-desktop-setup-{version}-arm64.exe"),
            Download("linux-x64", "appimage", $"{at}meety-nexus-desktop-{version}-x86_64.AppImage"),
            Download("linux-arm64", "appimage", $"{at}meety-nexus-desktop-{version}-arm64.AppImage"),
            Download("linux-x64", "deb", $"{at}meety-nexus-desktop_{version}_amd64.deb"),
            Download("linux-arm64", "deb", $"{at}meety-nexus-desktop_{version}_arm64.deb"),
        ];
    }

    private static DownloadOptions Download(string platform, string kind, string url) => new() { Platform = platform, Kind = kind, Url = url };
}
