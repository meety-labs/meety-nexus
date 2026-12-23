using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Discovery;

/// <summary>Format 1 of <c>/.well-known/meety-nexus</c>. Its fields keep their names and meanings in every release
/// and every generation of the API; new fields may come. The published shape is
/// <c>doc/api/discovery-v1.schema.json</c>.</summary>
public sealed record DiscoveryDocument(
    int Format,
    string Product,
    DiscoveryDocument.ServerPart Server,
    DiscoveryDocument.InstallationPart? Installation,
    DiscoveryDocument.ApisPart Apis,
    DiscoveryDocument.ClientsPart Clients,
    IReadOnlyDictionary<string, string> Links)
{
    public const string Path = "/.well-known/meety-nexus";
    public const string ProductName = "meety-nexus";

    public sealed record ServerPart(string Version, string? Commit);

    public sealed record InstallationPart(string Name);

    public sealed record ApisPart(ClientApiPart Client);

    /// <param name="Base">Path below the server's address.</param>
    /// <param name="Contract">What the server speaks, as <c>major.minor</c>.</param>
    /// <param name="Oldest">The oldest contract that still works with it.</param>
    public sealed record ClientApiPart(string Base, string Contract, string Oldest);

    public sealed record ClientsPart(WebPart Web, DesktopPart? Desktop);

    public sealed record WebPart(string Url);

    public sealed record DesktopPart(string? Minimum, string? Recommended, string? Releases, IReadOnlyList<DownloadPart> Downloads);

    public sealed record DownloadPart(string Platform, string Kind, string Url, string? Sha256);

    /// <summary>What the build says, with what the operator set.</summary>
    public static DiscoveryDocument Of(ComponentIdentity identity, string publicOrigin, DiscoveryOptions options)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(options);
        Dictionary<string, string> links = [];
        if (identity.RepositoryUrl is { } repository && DiscoveryOptionsValidator.IsAddress(repository))
        {
            // A release has its tag; a build between releases points to the newest guide.
            string at = identity.Version.Contains('-', StringComparison.Ordinal) ? "main" : $"v{identity.Version}";
            links["guide"] = $"{repository.TrimEnd('/')}/blob/{at}/doc/client-api.md";
        }

        return new DiscoveryDocument(
            1,
            ProductName,
            new ServerPart(identity.Version, identity.Commit),
            options.InstallationName.Length > 0 ? new InstallationPart(options.InstallationName) : null,
            new ApisPart(new ClientApiPart(ClientContract.Base, ClientContract.Current, ClientContract.Oldest)),
            new ClientsPart(new WebPart($"{publicOrigin}/"), Desktop(options.Desktop)),
            links);
    }

    private static DesktopPart? Desktop(DesktopOptions options)
    {
        ClientVersion? minimum = Highest(ClientReleases.DesktopMinimum, ClientVersion.Parse(options.Minimum));
        ClientVersion? recommended = Highest(ClientVersion.Parse(options.Recommended) ?? ClientReleases.DesktopRecommended, minimum);
        List<DownloadPart> downloads = [.. options.Downloads.Select(Part)];
        if (options.Official && recommended is { } version)
        {
            downloads.AddRange(ClientReleases.DesktopDownloads(version).Select(Part));
        }

        string? releases = options.Releases.Length > 0 ? options.Releases : options.Official ? ClientReleases.DesktopReleases : null;
        return minimum is null && recommended is null && releases is null && downloads.Count == 0
            ? null
            : new DesktopPart(minimum?.ToString(), recommended?.ToString(), releases, downloads);

        static DownloadPart Part(DownloadOptions download) =>
            new(download.Platform, download.Kind, download.Url, download.Sha256.Length > 0 ? download.Sha256.ToLowerInvariant() : null);
    }

    private static ClientVersion? Highest(ClientVersion? left, ClientVersion? right) =>
        left is { } a && right is { } b ? ClientVersion.Max(a, b) : left ?? right;
}

/// <summary>The document as it is sent, made once: it changes only with the build and the settings.</summary>
public sealed class DiscoveryAnswer(IOptions<DiscoveryOptions> options, PublicAddress address)
{
    public const int MaxBytes = 16 * 1024;

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Lazy<(byte[] Body, string ETag)> _answer = new(() =>
    {
        DiscoveryDocument document = DiscoveryDocument.Of(ComponentIdentity.Current, address.Origin, options.Value);
        byte[] body = Serialize(document);
        return (body, $"\"{Convert.ToHexStringLower(SHA256.HashData(body).AsSpan(0, 12))}\"");
    });

    public byte[] Body => _answer.Value.Body;

    public string ETag => _answer.Value.ETag;

    internal static byte[] Serialize(DiscoveryDocument document) => JsonSerializer.SerializeToUtf8Bytes(document, s_json);
}
