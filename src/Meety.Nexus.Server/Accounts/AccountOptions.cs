using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Settings under <c>Nexus:Accounts</c>.</summary>
public sealed class AccountOptions
{
    public const string SectionName = "Nexus:Accounts";

    /// <summary>How long a code from the operator is valid.</summary>
    [Range(1, 168)]
    public int CodeHours { get; set; } = 24;

    /// <summary>How long an invitation is valid unless the administrator chooses otherwise (at most 30 days).</summary>
    [Range(1, 720)]
    public int InvitationHours { get; set; } = 72;

    /// <summary>How long a code from an own device is valid. The other device is usually at hand.</summary>
    [Range(1, 60)]
    public int OwnCodeMinutes { get; set; } = 10;

    /// <summary>Codes that a user can create.</summary>
    [Range(1, 10_000)]
    public int CodesPerMinute { get; set; } = 10;

    /// <summary>Attempts to sign in a device, per address.</summary>
    [Range(1, 10_000)]
    public int EnrolmentsPerMinute { get; set; } = 10;

    /// <summary>Searches per user.</summary>
    [Range(1, 10_000)]
    public int SearchesPerMinute { get; set; } = 60;

    /// <summary>People who saved each other see whether the other one is connected, unless that user hides it.</summary>
    public bool Presence { get; set; } = true;
}
