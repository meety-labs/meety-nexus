using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Settings directly under <c>Nexus</c>.</summary>
public sealed class NexusOptions
{
    public const string SectionName = "Nexus";

    /// <summary>Address of the communication client as browsers use it, without a path.</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;
}

public sealed class NexusOptionsValidator : IValidateOptions<NexusOptions>
{
    private const string Setting = NexusOptions.SectionName + ":" + nameof(NexusOptions.PublicBaseUrl);

    public ValidateOptionsResult Validate(string? name, NexusOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return (string.IsNullOrWhiteSpace(options.PublicBaseUrl) ? $"{Setting} is missing." : Origins.Problem(Setting, options.PublicBaseUrl)) is { } problem
            ? ValidateOptionsResult.Fail(problem)
            : ValidateOptionsResult.Success;
    }
}

/// <summary>Addresses of the applications, in the form in which browsers name them as the origin of a
/// request.</summary>
internal static class Origins
{
    /// <returns>What is wrong with the setting, or <c>null</c>.</returns>
    public static string? Problem(string setting, string value) =>
        !Uri.TryCreate(value, UriKind.Absolute, out Uri? address)
        || address.Scheme is not ("http" or "https")
        || address.PathAndQuery != "/" || address.Fragment.Length > 0 || address.UserInfo.Length > 0
            ? $"{setting} must be an address without a path, like https://nexus.example.com."
            // Browsers keep the sign-in only on HTTPS and on this machine.
            : address.Scheme == "https" || address.IsLoopback
                ? null
                : $"{setting} must use https, except on this machine (127.0.0.1 or localhost).";

    public static string Of(string address)
    {
        Uri uri = new(address);
        string host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}";
    }
}

/// <summary>The address of the communication client.</summary>
public sealed class PublicAddress(IOptions<NexusOptions> options)
{
    public string Origin { get; } = Origins.Of(options.Value.PublicBaseUrl);

    /// <summary>Opens the communication client with the code filled in. Browsers do not send the part after #
    /// to servers.</summary>
    public string SignInLink(string code) => $"{Origin}/#code={code}";

    /// <summary>Opens the communication client with a form to make an account. Browsers do not send the part after # to servers.</summary>
    public string InvitationLink(string code) => $"{Origin}/#invite={code}";
}

/// <summary>The address of Nexus Admin, if it is switched on.</summary>
public sealed class AdminAddress(IOptions<AdminOptions> options)
{
    public string? Origin { get; } = string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl) ? null : Origins.Of(options.Value.PublicBaseUrl);

    /// <summary>Opens Nexus Admin to set a password.</summary>
    public string? SetupLink(string code) => Origin is null ? null : $"{Origin}/#setup={code}";
}
