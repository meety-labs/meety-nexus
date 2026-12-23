using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Hands out the two web applications, each only at its own entrance, and the headers that keep
/// foreign content away from them. Without the built files, as in development, there are no pages.</summary>
internal static class Pages
{
    public const string ClientFolder = "client";
    public const string AdminFolder = "admin";

    /// <summary>Only own files. Camera and microphone belong to Meety, so Nexus gives them up. The manifest lets
    /// browsers install the client as an application.</summary>
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    private const string PermissionsPolicy = "camera=(), microphone=(), display-capture=(), geolocation=(), payment=(), usb=()";

    /// <summary>Files of users: shown, never run, whatever they contain, and only on own pages.</summary>
    private const string FilePolicy = "default-src 'none'; img-src 'self'; media-src 'self'; style-src 'unsafe-inline'; sandbox; frame-ancestors 'none'";

    private static readonly object s_caching = new();
    private static readonly object s_file = new();

    /// <summary>For every answer, also errors.</summary>
    public static void UseResponseHeaders(this WebApplication app)
    {
        // Not validated yet: wrong settings stop the server later, with a message.
        string client = app.Configuration[$"{NexusOptions.SectionName}:{nameof(NexusOptions.PublicBaseUrl)}"] ?? string.Empty;
        string admin = app.Configuration[$"{AdminOptions.SectionName}:{nameof(AdminOptions.PublicBaseUrl)}"] ?? string.Empty;
        app.Use((context, next) =>
        {
            // A proxy ends HTTPS, so the request does not show it. The configured address does.
            bool https = (context.Entrance() == Entrance.Admin ? admin : client).StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            context.Response.OnStarting(() =>
            {
                IHeaderDictionary headers = context.Response.Headers;

                // It can contain a code, a token or somebody's name, unless it is a file or a picture.
                headers.CacheControl = context.Items[s_caching] as string ?? "no-store";
                if (context.Items.ContainsKey(s_file))
                {
                    headers.ContentSecurityPolicy = FilePolicy;
                    headers["Cross-Origin-Resource-Policy"] = "same-origin";
                }
                else
                {
                    headers.ContentSecurityPolicy = ContentSecurityPolicy;
                }

                headers["Permissions-Policy"] = PermissionsPolicy;
                headers["Referrer-Policy"] = "no-referrer";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                if (https)
                {
                    headers.StrictTransportSecurity = "max-age=31536000";
                }

                return Task.CompletedTask;
            });
            return next(context);
        });
    }

    /// <summary>For an answer whose address changes with its content. Only the browser of this person may keep it.</summary>
    public static void Keep(HttpContext context) => context.Items[s_caching] = "private, max-age=604800, immutable";

    /// <summary>For an answer that is the same for everyone, so caches on the way may keep it.</summary>
    public static void Share(HttpContext context, int seconds) =>
        context.Items[s_caching] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"public, max-age={seconds}");

    /// <summary>For an answer with a file that a user uploaded.</summary>
    public static void File(HttpContext context) => context.Items[s_file] = true;

    public static void UsePages(this WebApplication app)
    {
        Hand(app, Entrance.Client, ClientFolder);
        Hand(app, Entrance.Admin, AdminFolder);
    }

    private static void Hand(WebApplication app, Entrance entrance, string folder)
    {
        IFileProvider files = app.Environment.WebRootFileProvider;
        if (!files.GetFileInfo($"{folder}/index.html").Exists)
        {
            return;
        }

        app.UseWhen(context => context.Entrance() == entrance, pages =>
        {
            pages.Use((context, next) =>
            {
                if (context.Request.Path == "/")
                {
                    context.Request.Path = "/index.html";
                }

                return next(context);
            });
            pages.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new Subfolder(files, folder),

                // The names of the files in "assets" change with their content. The page itself is asked for again.
                OnPrepareResponse = file => file.Context.Items[s_caching] =
                    file.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache",
            });
        });
    }

    private sealed class Subfolder(IFileProvider files, string folder) : IFileProvider
    {
        public IDirectoryContents GetDirectoryContents(string subpath) => files.GetDirectoryContents(folder + subpath);

        public IFileInfo GetFileInfo(string subpath) => files.GetFileInfo(folder + subpath);

        public IChangeToken Watch(string filter) => files.Watch(folder + filter);
    }
}
