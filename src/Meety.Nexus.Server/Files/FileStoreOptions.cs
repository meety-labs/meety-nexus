using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Files;

public enum FileStoreKind
{
    /// <summary>A folder, usually a volume of its own.</summary>
    Folder,
}

/// <summary>Settings under <c>Nexus:Files</c>: where the bytes of files are kept.</summary>
public sealed class FileStoreOptions
{
    public const string SectionName = "Nexus:Files";

    public FileStoreKind Store { get; set; } = FileStoreKind.Folder;

    /// <summary>For <see cref="FileStoreKind.Folder"/>: an absolute path that the server may write.</summary>
    [Required]
    public string Folder { get; set; } = "/var/lib/nexus/files";

    /// <summary>Uploads are refused when less than this would be free afterwards.</summary>
    [Range(0, long.MaxValue)]
    public long MinFreeBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>The same as a share of the whole volume; the larger of the two counts.</summary>
    [Range(0, 50)]
    public int MinFreePercent { get; set; } = 5;
}
