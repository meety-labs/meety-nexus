using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Meety.Nexus.Server.AdminApi;
using Meety.Nexus.Server.ClientApi;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Meety.Nexus.IntegrationTests;

public sealed class ApiDescriptionTests(PostgresServer postgres)
{
    /// <summary>Other programs rely on these files, and the types of the web applications come from them.
    /// After a wanted change, run the tests with NEXUS_UPDATE_DESCRIPTIONS=1 and look at the difference.</summary>
    [Theory]
    [InlineData(ClientApiDescription.Name, "client-openapi-v1.json")]
    [InlineData(AdminApiDescription.Name, "admin-openapi-v1.json")]
    public async Task Description_IsThePublishedOne(string name, string fileName)
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync());
        OpenApiDocument document = await server.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>(name)
            .GetOpenApiDocumentAsync(TestContext.Current.CancellationToken);
        await using StringWriter text = new(CultureInfo.InvariantCulture) { NewLine = "\n" };
        document.SerializeAsV31(new OpenApiJsonWriter(text));
        string description = text.ToString().ReplaceLineEndings("\n").TrimEnd() + "\n";

        string file = Path.Combine(Root(), "doc", "api", fileName);
        if (Environment.GetEnvironmentVariable("NEXUS_UPDATE_DESCRIPTIONS") == "1")
        {
            await File.WriteAllTextAsync(file, description, TestContext.Current.CancellationToken);
        }

        Assert.Equal((await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), description);
    }

    /// <summary>The description names each shape by its type name alone. Two types with one name would silently become
    /// one shape, and the types of the web applications would be wrong for one of them.</summary>
    [Fact]
    public void Shapes_HaveUniqueNames()
    {
        string[] twice = [.. typeof(AccountEndpoints).Assembly.GetTypes()
            .Where(type => type.IsNestedPublic && type.Namespace is "Meety.Nexus.Server.ClientApi" or "Meety.Nexus.Server.AdminApi")
            .GroupBy(type => (type.Namespace, type.Name)).Where(group => group.Count() > 1)
            .Select(group => string.Join(", ", group.Select(type => type.FullName)))];
        Assert.Empty(twice);
    }

    /// <summary>People read the guides, not the descriptions. So a new request or problem has to be explained there.</summary>
    [Theory]
    [InlineData("client-openapi-v1.json", "client-api.md", "/api/v1")]
    [InlineData("admin-openapi-v1.json", "admin-api.md", "/admin/v1")]
    public async Task Guide_ExplainsEveryRequest(string fileName, string guideName, string start)
    {
        string documents = Path.Combine(Root(), "doc");
        string guide = await File.ReadAllTextAsync(Path.Combine(documents, guideName), TestContext.Current.CancellationToken);
        using JsonDocument description = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(documents, "api", fileName), TestContext.Current.CancellationToken));

        IEnumerable<string> requests = description.RootElement.GetProperty("paths").EnumerateObject().SelectMany(path =>
            path.Value.EnumerateObject().Select(request => $"`{request.Name.ToUpperInvariant()} {path.Name[start.Length..]}"));

        Assert.DoesNotContain(requests, request => !guide.Contains(request + "`", StringComparison.Ordinal) && !guide.Contains(request + "?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Guides_ExplainEveryProblem()
    {
        string documents = Path.Combine(Root(), "doc");
        string guides = await File.ReadAllTextAsync(Path.Combine(documents, "client-api.md"), TestContext.Current.CancellationToken)
            + await File.ReadAllTextAsync(Path.Combine(documents, "admin-api.md"), TestContext.Current.CancellationToken);

        IEnumerable<string> problems = typeof(Problems).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => ((string)field.GetRawConstantValue()!).Split(':')[^1]);

        Assert.DoesNotContain(problems, problem => !guides.Contains($"`{problem}`", StringComparison.Ordinal));
    }

    /// <summary>What the generator does not see by itself: where a made thing is, files as raw bytes, a send with files only.</summary>
    [Fact]
    public async Task Description_SaysWhereWhatWasMadeIs_AndThatFilesAreBytes()
    {
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(Root(), "doc", "api", "client-openapi-v1.json"), TestContext.Current.CancellationToken));
        JsonElement paths = document.RootElement.GetProperty("paths");
        foreach ((string route, string method) in new[]
        {
            ("/api/v1/conversations", "post"), ("/api/v1/conversations/{id}/messages", "post"), ("/api/v1/conversations/{id}/attachments", "post"),
        })
        {
            JsonElement created = paths.GetProperty(route).GetProperty(method).GetProperty("responses").GetProperty("201");
            Assert.True(created.GetProperty("headers").TryGetProperty("Location", out _), $"{method} {route}");
        }

        JsonElement upload = paths.GetProperty("/api/v1/conversations/{id}/attachments").GetProperty("post").GetProperty("requestBody").GetProperty("content");
        Assert.False(Assert.Single(upload.EnumerateObject()).Value.TryGetProperty("schema", out _));
        JsonElement download = paths.GetProperty("/api/v1/conversations/{id}/attachments/{attachment}").GetProperty("get");
        foreach (string status in new[] { "200", "206", "304", "416" })
        {
            Assert.True(download.GetProperty("responses").TryGetProperty(status, out _), status);
        }

        Assert.Equal(["If-None-Match", "If-Range", "Range"], download.GetProperty("parameters").EnumerateArray()
            .Where(parameter => parameter.GetProperty("in").GetString() == "header").Select(parameter => parameter.GetProperty("name").GetString()).Order());
        Assert.DoesNotContain("text", document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("SendRequest")
            .GetProperty("required").EnumerateArray().Select(name => name.GetString()));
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
}
