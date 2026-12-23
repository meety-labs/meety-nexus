namespace Meety.Nexus.Server.Storage;

/// <summary>What was done. Stored and shown as words, so existing names stay as they are.</summary>
public enum AuditAction
{
    SignIn,
    Confirm,
    Setup,
    ChangePassword,
    CreateAdministrator,
    ResetAdministrator,
    RemoveAdministrator,
    CreateUser,
    ChangeUser,
    DisableUser,
    EnableUser,
    DeleteUser,
    CreateCode,
    WithdrawCode,
    RemoveDevice,
    RemoveAllDevices,
    RevokeAll,
    Cleanup,
    RenewKeys,
    ChangeEmail,
    RemovePicture,
    CreateInvitation,
    WithdrawInvitation,

    /// <summary>Somebody has made an account with an invitation. There is no administrator.</summary>
    Register,

    /// <summary>Files checked in the store by hand.</summary>
    VerifyFiles,

    /// <summary>Objects without records set aside in the file store by hand.</summary>
    SweepFiles,

    /// <summary>A job begun by hand has ended; <see cref="AuditRecord.Count"/> says how many it did.</summary>
    JobDone,

    /// <summary>A job begun by hand has failed or was stopped, for example by a restart.</summary>
    JobFailed,

    /// <summary>Objects set aside put back by hand.</summary>
    RestoreFiles,

    /// <summary>Objects set aside deleted by hand.</summary>
    EmptyQuarantine,

    /// <summary>The defaults of the installation changed.</summary>
    ChangeSettings,
}

/// <summary>Who did what, when, and about whom. Contains IDs instead of names, and never a code, a token
/// or a password. Nobody changes a record.</summary>
public sealed class AuditRecord
{
    public long Id { get; init; }

    public required DateTimeOffset At { get; init; }

    public required AuditAction Action { get; init; }

    /// <summary><c>false</c>: refused. Only for attempts to sign in.</summary>
    public required bool Succeeded { get; init; }

    /// <summary>Missing for the command line on the server, and for strangers.</summary>
    public Guid? AdministratorId { get; init; }

    /// <summary>From the command line on the server.</summary>
    public required bool Local { get; init; }

    public Guid? UserId { get; init; }

    /// <summary>The device, or the administrator, that this is about.</summary>
    public Guid? SubjectId { get; init; }

    /// <summary>How many there were, for actions about many.</summary>
    public int? Count { get; init; }
}
