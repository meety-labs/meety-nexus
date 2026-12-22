using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Messaging;

/// <summary>Settings under <c>Nexus:Attachments</c>: files in messages. Where their bytes are kept is in <c>Nexus:Files</c>.</summary>
public sealed class AttachmentOptions
{
    public const string SectionName = "Nexus:Attachments";

    /// <summary>The largest any setting may allow.</summary>
    public const long HardMaxFileBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Off: no file can be uploaded or downloaded, and the clients hide them. Nothing is deleted.</summary>
    public bool Enabled { get; set; } = true;

    [Range(1, HardMaxFileBytes)]
    public long MaxFileBytes { get; set; } = 25L * 1024 * 1024;

    [Range(1, 50)]
    public int MaxPerMessage { get; set; } = 10;

    /// <summary>All files of one user together, sent or not.</summary>
    [Range(1, long.MaxValue)]
    public long QuotaPerUserBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>A file not sent with a message within this time is removed.</summary>
    [Range(1, 24 * 30)]
    public int UnsentHours { get; set; } = 24;

    /// <summary>An object in the store without a row is set aside only when it is older than this: an upload may be on its way.</summary>
    [Range(1, 24 * 30)]
    public int GraceHours { get; set; } = 24;

    /// <summary>What is set aside is deleted after this many days.</summary>
    [Range(1, 365)]
    public int QuarantineDays { get; set; } = 30;

    /// <summary>Every file is checked in the store within this many days.</summary>
    [Range(1, 90)]
    public int VerifyDays { get; set; } = 7;

    /// <summary>Uploads that one user can begin in a minute.</summary>
    [Range(1, 10_000)]
    public int UploadsPerMinute { get; set; } = 30;
}
