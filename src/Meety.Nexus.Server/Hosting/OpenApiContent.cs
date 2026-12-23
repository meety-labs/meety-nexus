using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Meety.Nexus.Server.Hosting;

/// <summary>What the generator of the descriptions cannot see: raw bytes, ranges and the address of what was made.
/// Without a schema a body is any bytes (OpenAPI 3.1, working with binary data).</summary>
internal static class OpenApiContent
{
    /// <summary>The body is the file itself, of any type.</summary>
    public static RouteHandlerBuilder AcceptsBytes(this RouteHandlerBuilder endpoint, string description) =>
        endpoint.Accepts<Stream>("*/*").AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Description = description,
                Content = new Dictionary<string, OpenApiMediaType> { ["*/*"] = new() },
            };
            return Task.CompletedTask;
        });

    /// <summary>The answer is the file with its own type; ranges and the entity tag work as in HTTP.</summary>
    public static RouteHandlerBuilder ProducesBytes(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(Header("Range", "One range of bytes, for example `bytes=0-1023`."));
            operation.Parameters.Add(Header("If-Range", "The entity tag: the range only if the file is still this one."));
            operation.Parameters.Add(Header("If-None-Match", "The entity tag that the client has: then 304 without the bytes."));
            operation.Responses ??= [];
            operation.Responses["200"] = Bytes("The whole file.", "ETag", "Accept-Ranges", "Content-Disposition");
            operation.Responses["206"] = Bytes("The asked range.", "ETag", "Content-Range", "Content-Disposition");
            operation.Responses["304"] = new OpenApiResponse { Description = "The client has this file already." };
            operation.Responses["416"] = new OpenApiResponse
            {
                Description = "The range is outside the file.",
                Headers = new Dictionary<string, IOpenApiHeader> { ["Content-Range"] = Text("`bytes */` and the size.") },
            };
            return Task.CompletedTask;
        });

    /// <summary>The 201 answer names what was made in <c>Location</c>, from the root of the server.</summary>
    public static RouteHandlerBuilder NamesCreated(this RouteHandlerBuilder endpoint, string what) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (operation.Responses?.TryGetValue("201", out IOpenApiResponse? created) == true && created is OpenApiResponse response)
            {
                response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                response.Headers["Location"] = new OpenApiHeader
                {
                    Description = what,
                    Required = true,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" },
                };
            }

            return Task.CompletedTask;
        });

    private static OpenApiParameter Header(string name, string description) =>
        new() { Name = name, In = ParameterLocation.Header, Description = description, Schema = new OpenApiSchema { Type = JsonSchemaType.String } };

    private static OpenApiResponse Bytes(string description, params string[] headers) => new()
    {
        Description = description,
        Content = new Dictionary<string, OpenApiMediaType> { ["*/*"] = new() },
        Headers = headers.ToDictionary(name => name, name => (IOpenApiHeader)Text(null)),
    };

    private static OpenApiHeader Text(string? description) => new() { Description = description, Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
}
