namespace Meety.Nexus.Server.Files;

public static class FileStoreRegistration
{
    public static void AddFileStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FileStoreOptions>().Bind(configuration.GetSection(FileStoreOptions.SectionName)).ValidateDataAnnotations()
            .Validate(store => Path.IsPathFullyQualified(store.Folder), $"{FileStoreOptions.SectionName}:{nameof(FileStoreOptions.Folder)} must be an absolute path.");

        // One kind of store so far; another one is chosen here by FileStoreOptions.Store.
        services.AddSingleton<IFileStore, FolderFileStore>();
    }
}
