using System.Text.Json;
using System.Text.RegularExpressions;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Discovery;

namespace Meety.Nexus.UnitTests;

/// <summary>The discovery document keeps its promise: format 1 only grows. The published shape is
/// <c>doc/api/discovery-v1.schema.json</c>; a field that goes away or changes its type fails here.</summary>
public sealed class DiscoveryTests
{
    private static readonly ComponentIdentity Identity = new("server", "Meety Nexus", "0.5.0", "6c7f2b4501", "main", "https://github.com/russlank/meety-nexus");

    [Fact]
    public void Document_HasTheShapeOfFormat1_AndEveryFieldOfIt()
    {
        using JsonDocument schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "doc", "api", "discovery-v1.schema.json")));
        using JsonDocument document = JsonDocument.Parse(DiscoveryAnswer.Serialize(DiscoveryDocument.Of(Identity, "https://nexus.example.com", Full())));
        List<string> problems = [];

        new Schema(schema.RootElement, problems).Check(document.RootElement, "$", everyField: true);

        Assert.Empty(problems);
    }

    [Fact]
    public void Document_WithNothingSet_HasTheShapeOfFormat1()
    {
        using JsonDocument schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "doc", "api", "discovery-v1.schema.json")));
        using JsonDocument document = JsonDocument.Parse(DiscoveryAnswer.Serialize(DiscoveryDocument.Of(Identity with { Commit = null, RepositoryUrl = null }, "http://127.0.0.1:8090", new DiscoveryOptions())));
        List<string> problems = [];

        new Schema(schema.RootElement, problems).Check(document.RootElement, "$", everyField: false);

        Assert.Empty(problems);
        Assert.Equal(("meety-nexus", 1, "http://127.0.0.1:8090/"), (document.RootElement.GetProperty("product").GetString(), document.RootElement.GetProperty("format").GetInt32(), document.RootElement.GetProperty("clients").GetProperty("web").GetProperty("url").GetString()));
        Assert.False(document.RootElement.TryGetProperty("installation", out _));
    }

    [Fact]
    public void Document_WithEverythingAnOperatorMaySet_StaysFarBelowItsLimit()
    {
        DiscoveryOptions most = Full();
        most.InstallationName = new string('N', DiscoveryOptionsValidator.MaxNameLength);
        string longest = "https://mirror.example.com/" + new string('u', DiscoveryOptionsValidator.MaxUrlLength - 27);
        most.Desktop.Releases = longest;
        most.Desktop.Downloads.Clear();
        for (int index = 0; index < DiscoveryOptionsValidator.MaxDownloads; index++)
        {
            most.Desktop.Downloads.Add(new DownloadOptions { Platform = new string('p', 32), Kind = new string('k', 32), Url = longest, Sha256 = new string('a', 64) });
        }

        Assert.Empty(new DiscoveryOptionsValidator().Validate(null, most).Failures ?? []);
        Assert.InRange(DiscoveryAnswer.Serialize(DiscoveryDocument.Of(Identity, "https://nexus.example.com", most)).Length, 1, DiscoveryAnswer.MaxBytes);
    }

    [Fact]
    public void Operator_RecommendsAndAddsFiles_ButCannotLowerTheMinimum()
    {
        DiscoveryOptions options = new() { Desktop = { Minimum = "0.0.1", Recommended = "0.3.1" } };
        options.Desktop.Downloads.Add(new DownloadOptions { Platform = "windows-x64", Kind = "installer", Url = "/files/setup.exe", Sha256 = new string('A', 64) });

        DiscoveryDocument.DesktopPart desktop = DiscoveryDocument.Of(Identity, "https://nexus.example.com", options).Clients.Desktop!;

        Assert.Equal((ClientReleases.DesktopMinimum ?? new ClientVersion(0, 0, 1)).ToString(), desktop.Minimum);
        Assert.Equal("0.3.1", desktop.Recommended);
        Assert.Equal(ClientReleases.DesktopReleases, desktop.Releases);
        Assert.Equal(("/files/setup.exe", new string('a', 64)), (desktop.Downloads[0].Url, desktop.Downloads[0].Sha256));
        Assert.Equal(1 + ClientReleases.DesktopDownloads(new ClientVersion(0, 3, 1)).Count, desktop.Downloads.Count);
        Assert.Contains(desktop.Downloads, download => download.Url == $"{ClientReleases.DesktopReleases}/download/v0.3.1/meety-nexus-desktop-setup-0.3.1-x64.exe");
    }

    [Fact]
    public void Operator_WithoutTheOfficialReleases_NamesOnlyOwnFiles()
    {
        DiscoveryOptions options = new() { Desktop = { Official = false, Recommended = "0.3.1", Releases = "https://mirror.example.com/desktop" } };

        DiscoveryDocument.DesktopPart desktop = DiscoveryDocument.Of(Identity, "https://nexus.example.com", options).Clients.Desktop!;

        Assert.Equal("https://mirror.example.com/desktop", desktop.Releases);
        Assert.Empty(desktop.Downloads);
        // What the build needs is said also without the official files.
        DiscoveryDocument.DesktopPart bare = DiscoveryDocument.Of(Identity, "https://nexus.example.com", new DiscoveryOptions { Desktop = { Official = false } }).Clients.Desktop!;
        Assert.Equal((ClientReleases.DesktopMinimum?.ToString(), null, 0), (bare.Minimum, bare.Releases, bare.Downloads.Count));
    }

    [Theory]
    [InlineData("http://mirror.example.com/a.exe")]
    [InlineData("//mirror.example.com/a.exe")]
    [InlineData("file:///tmp/a.exe")]
    [InlineData("https://user:secret@mirror.example.com/a.exe")]
    [InlineData("https://mirror.example.com/a b.exe")]
    [InlineData("")]
    public void Download_ThatIsNoSafeAddress_IsRefused(string url)
    {
        DiscoveryOptions options = new();
        options.Desktop.Downloads.Add(new DownloadOptions { Platform = "linux-x64", Kind = "deb", Url = url });

        Assert.True(new DiscoveryOptionsValidator().Validate(null, options).Failed);
    }

    [Theory]
    [InlineData("1.2", "1.2.3")]
    [InlineData("1.2.3", "1.2")]
    [InlineData("01.2.3", "")]
    [InlineData("0.3.0", "0.2.9")]
    public void Versions_ThatAreWrongOrBackwards_AreRefused(string minimum, string recommended)
    {
        Assert.True(new DiscoveryOptionsValidator().Validate(null, new DiscoveryOptions { Desktop = { Minimum = minimum, Recommended = recommended } }).Failed);
    }

    [Theory]
    [InlineData(null, "none", null, "none")]
    [InlineData("desktop/0.2.0 contract=0.5", "desktop", "0.2.0", "0.5")]
    [InlineData("web/0.5.0-dev+abc contract=0.5", "web", "0.5.0-dev+abc", "0.5")]
    [InlineData("desktop/0.1.9 contract=0.4", "desktop", "0.1.9", "older")]
    [InlineData("android/1.0.0 contract=7.12", "android", "1.0.0", "newer")]
    [InlineData("toaster/1.0.0", "other", "1.0.0", "unknown")]
    [InlineData("Alice's phone", "other", null, "unknown")]
    public void ClientHeader_IsReadIntoShortFixedLists(string? header, string kind, string? version, string contract)
    {
        Assert.Equal(new ClientHeader.Said(kind, version, contract), ClientHeader.Read(header));
    }

    /// <summary>The web client and the client package name the same contract as the server.</summary>
    [Fact]
    public void Contract_OfTheWebClient_IsTheServersOne()
    {
        string source = File.ReadAllText(Path.Combine(Root(), "src", "Meety.Nexus.Web", "src", "protocol", "discovery.ts"));
        Assert.Equal(ClientContract.Current, Regex.Match(source, @"export const contract = '([0-9.]+)'").Groups[1].Value);
        Assert.Equal(0, ClientContract.Compare(ClientContract.Oldest));
        // The server is never older than the contract it speaks: its major.minor is the contract or newer.
        int[] server = [.. ComponentIdentity.Current.Version.Split('.', '-').Take(2).Select(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture))];
        int[] contract = [.. ClientContract.Current.Split('.').Select(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture))];
        Assert.True(server[0] > contract[0] || (server[0] == contract[0] && server[1] >= contract[1]), $"{ComponentIdentity.Current.Version} is older than contract {ClientContract.Current}");
        Assert.Equal(0, ClientContract.Compare(ClientContract.Current));
    }

    private static DiscoveryOptions Full()
    {
        DiscoveryOptions options = new() { InstallationName = "Example", Desktop = { Minimum = "0.2.0", Recommended = "0.2.1" } };
        options.Desktop.Downloads.Add(new DownloadOptions { Platform = "windows-x64", Kind = "installer", Url = "https://mirror.example.com/setup.exe", Sha256 = new string('b', 64) });
        return options;
    }

    private static string Root()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "doc", "api")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests do not run inside the repository.");
    }

    /// <summary>The part of JSON Schema that the published schema uses: type, const, required, properties,
    /// additionalProperties, items, pattern, maxLength and local $ref. With <c>everyField</c>, every property that the
    /// schema names must be there too, except the reserved kinds of clients.</summary>
    private sealed class Schema(JsonElement root, List<string> problems)
    {
        private static readonly string[] Reserved = ["$.clients.android", "$.clients.ios"];

        public void Check(JsonElement value, string at, bool everyField) => Check(root, value, at, everyField);

        private void Check(JsonElement schema, JsonElement value, string at, bool everyField)
        {
            if (schema.TryGetProperty("$ref", out JsonElement reference))
            {
                Check(root.GetProperty("$defs").GetProperty(reference.GetString()!["#/$defs/".Length..]), value, at, everyField);
                return;
            }

            if (schema.TryGetProperty("const", out JsonElement constant) && constant.GetRawText() != value.GetRawText())
            {
                problems.Add($"{at} is {value.GetRawText()}, not {constant.GetRawText()}");
            }

            if (schema.TryGetProperty("type", out JsonElement type) && !Is(type.GetString()!, value))
            {
                problems.Add($"{at} is no {type.GetString()}");
                return;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                string text = value.GetString()!;
                if (schema.TryGetProperty("pattern", out JsonElement pattern) && !Regex.IsMatch(text, pattern.GetString()!))
                {
                    problems.Add($"{at} does not match {pattern.GetString()}");
                }

                if (schema.TryGetProperty("maxLength", out JsonElement most) && text.Length > most.GetInt32())
                {
                    problems.Add($"{at} is longer than {most.GetInt32()}");
                }
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                string[] required = schema.TryGetProperty("required", out JsonElement names) ? [.. names.EnumerateArray().Select(name => name.GetString()!)] : [];
                foreach (string name in required.Where(name => !value.TryGetProperty(name, out _)))
                {
                    problems.Add($"{at}.{name} is missing");
                }

                JsonProperty[] properties = schema.TryGetProperty("properties", out JsonElement named) ? [.. named.EnumerateObject()] : [];
                foreach (JsonProperty property in properties)
                {
                    string inner = $"{at}.{property.Name}";
                    if (value.TryGetProperty(property.Name, out JsonElement field))
                    {
                        Check(property.Value, field, inner, everyField);
                    }
                    else if (everyField && !Reserved.Contains(inner, StringComparer.Ordinal))
                    {
                        problems.Add($"{inner} is not produced");
                    }
                }

                if (schema.TryGetProperty("additionalProperties", out JsonElement others) && others.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty property in value.EnumerateObject())
                    {
                        Check(others, property.Value, $"{at}.{property.Name}", everyField);
                    }
                }
            }

            if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out JsonElement items))
            {
                int index = 0;
                foreach (JsonElement item in value.EnumerateArray())
                {
                    // Every field once: the first item is the operator's, with all of them.
                    Check(items, item, $"{at}[{index}]", everyField && index == 0);
                    index++;
                }
            }
        }

        private static bool Is(string type, JsonElement value) => type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            _ => throw new InvalidOperationException($"The schema uses the type {type}, which this check does not know."),
        };
    }
}
