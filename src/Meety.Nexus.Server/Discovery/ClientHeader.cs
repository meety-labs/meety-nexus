using System.Diagnostics;
using System.Text.RegularExpressions;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.Server.Discovery;

/// <summary><c>Nexus-Client: &lt;kind&gt;/&lt;version&gt; contract=&lt;major.minor&gt;</c>. Only logged and counted, by
/// kind and contract, never by person; nothing is refused because of it.</summary>
public static partial class ClientHeader
{
    public const string Name = "Nexus-Client";

    private static readonly string[] s_kinds = ["web", "desktop", "android", "ios"];

    /// <summary>What a request says about its client. Labels come from short, fixed lists.</summary>
    public readonly record struct Said(string Kind, string? Version, string Contract);

    public static Said Read(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            return new Said("none", null, "none");
        }

        if (Pattern().Match(header) is not { Success: true } match)
        {
            return new Said("other", null, "unknown");
        }

        string kind = match.Groups["kind"].Value;
        string contract = match.Groups["contract"].Success ? match.Groups["contract"].Value : string.Empty;
        return new Said(
            s_kinds.Contains(kind, StringComparer.Ordinal) ? kind : "other",
            match.Groups["version"].Value,
            ClientContract.Compare(contract) switch
            {
                0 => contract,
                < 0 => "older",
                > 0 => "newer",
                null => "unknown",
            });
    }

    /// <summary>For requests of the Client API, at the client entrance.</summary>
    internal static void UseClientHeader(this WebApplication app)
    {
        ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ClientHeader).FullName!);
        app.Use((context, next) =>
        {
            if (context.Entrance() == Entrance.Client && context.Request.Path.StartsWithSegments(ClientContract.Base, StringComparison.Ordinal))
            {
                Said said = Read(context.Request.Headers[Name].ToString());
                Metrics.ClientRequests.Add(1, new KeyValuePair<string, object?>("kind", said.Kind), new KeyValuePair<string, object?>("contract", said.Contract));
                if (Activity.Current is { } activity)
                {
                    activity.SetTag("nexus.client.kind", said.Kind);
                    activity.SetTag("nexus.client.version", said.Version);
                    activity.SetTag("nexus.client.contract", said.Contract);
                }

                // Once per connection, not per request.
                if (context.Request.Path.StartsWithSegments($"{ClientContract.Base}/events", StringComparison.Ordinal))
                {
                    StreamFrom(logger, said.Kind, said.Version ?? "-", said.Contract);
                }
            }

            return next(context);
        });
    }

    [GeneratedRegex(@"^(?<kind>[a-z][a-z0-9-]{0,31})/(?<version>[0-9A-Za-z.+-]{1,40})(?:\s+contract=(?<contract>[0-9]{1,4}\.[0-9]{1,4}))?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [LoggerMessage(EventId = 2041, Level = LogLevel.Information, Message = "Event stream from client {Kind} {Version}, contract {Contract}")]
    private static partial void StreamFrom(ILogger logger, string kind, string version, string contract);
}
