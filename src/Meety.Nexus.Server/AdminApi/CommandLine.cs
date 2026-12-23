using System.Globalization;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Messaging;
using Microsoft.AspNetCore.Mvc;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Commands for the operator. They ask the running server through the local socket, so every
/// rule and lock applies to them as well.</summary>
public static class CommandLine
{
    private static readonly TimeSpan JobPoll = TimeSpan.FromMilliseconds(500);

    private const string Usage = """
        Usage:
          user create <login name> [--name <display name>] [--email <address>]
          user list [<part of a name>]
          user edit <login name> [--login <new login name>] [--name <new display name>] [--email <address>]
                           --email "" removes the address
          user disable <login name>
          user enable <login name>
          user delete <login name> --yes
          code create <login name>
          code withdraw <login name>
          invitation create [--email <address>] [--hours <hours>] [--note <whom it is for>]
          invitation list
          invitation withdraw <invitation ID>
          device list <login name>
          device remove <login name> <device ID>
          device remove <login name> --all
          admin create <name>
          admin list
          admin reset <name>
          admin remove <name>
          status
          mail test <address>
          revoke-all --yes
          cleanup [--yes]
          keys renew --yes
          files            files in messages, their store and its checks
          files verify [--lost]
          files sweep [--yes [--force]]
                           without --yes only counts what would be set aside
          files quarantine restore
          files quarantine empty --yes
          migrate          updates the tables; no server may be running
        """;

    /// <returns>0, or 1 with a message on <paramref name="error"/>.</returns>
    public static async Task<int> RunAsync(string[] args, string socketPath, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        using HttpClient server = Connect(socketPath);
        try
        {
            await RunAsync(new Server(server), args, output).ConfigureAwait(false);
            return ExitCodes.Stopped;
        }
        catch (CommandException refused)
        {
            await error.WriteLineAsync(refused.Message).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            await error.WriteLineAsync($"No answer from a running server at {socketPath}.").ConfigureAwait(false);
        }

        return ExitCodes.Unexpected;
    }

    private static Task RunAsync(Server server, string[] args, TextWriter output) => args switch
    {
        ["user", "create", string login, .. string[] more] when Read(more, "--name", "--email") is { } values =>
            CreateUserAsync(server, new(login, values.GetValueOrDefault("--name"), values.GetValueOrDefault("--email")), output),
        ["user", "list"] => ListUsersAsync(server, null, output),
        ["user", "list", string text] => ListUsersAsync(server, text, output),
        ["user", "edit", string login, .. { Length: > 0 } more] when Read(more, "--login", "--name", "--email") is { } values =>
            EditAsync(server, login, new(values.GetValueOrDefault("--login"), values.GetValueOrDefault("--name"), Email: values.GetValueOrDefault("--email")), output),
        ["user", "disable", string login] => DisableAsync(server, login, true, output),
        ["user", "enable", string login] => DisableAsync(server, login, false, output),
        ["user", "delete", string login] => ExplainDeletionAsync(server, login),
        ["user", "delete", string login, "--yes"] => DeleteUserAsync(server, login, output),
        ["code", "create", string login] => CreateCodeAsync(server, login, output),
        ["code", "withdraw", string login] => WithdrawCodeAsync(server, login, output),
        ["invitation", "create", .. string[] more] when Read(more, "--email", "--hours", "--note") is { } values =>
            CreateInvitationAsync(server, values, output),
        ["invitation", "list"] => ListInvitationsAsync(server, output),
        ["invitation", "withdraw", string id] => WithdrawInvitationAsync(server, id, output),
        ["device", "list", string login] => ListDevicesAsync(server, login, output),
        ["device", "remove", string login, "--all"] => RemoveDevicesAsync(server, login, output),
        ["device", "remove", string login, string device] => RemoveDeviceAsync(server, login, device, output),
        ["admin", "create", string name] => CreateAdministratorAsync(server, name, output),
        ["admin", "list"] => ListAdministratorsAsync(server, output),
        ["admin", "reset", string name] => ResetAdministratorAsync(server, name, output),
        ["admin", "remove", string name] => RemoveAdministratorAsync(server, name, output),
        ["status"] => ShowStatusAsync(server, output),
        ["mail", "test", string address] => TestMailAsync(server, address, output),
        ["revoke-all"] => throw new CommandException("This signs out all devices of all users, withdraws all codes and ends all calls. Everybody needs a new code. Repeat it with --yes."),
        ["revoke-all", "--yes"] => RevokeAllAsync(server, output),
        ["cleanup"] => ShowLeftoversAsync(server, output),
        ["cleanup", "--yes"] => CleanUpAsync(server, output),
        ["keys", "renew"] => throw new CommandException("This makes new encryption keys and ends the present calls. Their meetings go on, and everybody stays signed in. Repeat it with --yes."),
        ["keys", "renew", "--yes"] => RenewKeysAsync(server, output),
        ["files"] => ShowFilesAsync(server, output),
        ["files", "verify"] => VerifyFilesAsync(server, false, output),
        ["files", "verify", "--lost"] => VerifyFilesAsync(server, true, output),
        ["files", "sweep"] => SweepFilesAsync(server, dryRun: true, force: false, output),
        ["files", "sweep", "--yes"] => SweepFilesAsync(server, dryRun: false, force: false, output),
        ["files", "sweep", "--yes", "--force"] => SweepFilesAsync(server, dryRun: false, force: true, output),
        ["files", "quarantine", "restore"] => RestoreFilesAsync(server, output),
        ["files", "quarantine", "empty"] => throw new CommandException("This deletes everything that is set aside, at once. Repeat it with --yes."),
        ["files", "quarantine", "empty", "--yes"] => EmptyQuarantineAsync(server, output),
        ["help"] => output.WriteLineAsync(Usage),
        _ => throw new CommandException(Usage),
    };

    /// <returns>The values by option, or <c>null</c> if it is something else.</returns>
    private static Dictionary<string, string>? Read(string[] options, params ReadOnlySpan<string> known)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        for (int i = 0; i < options.Length; i += 2)
        {
            if (i + 1 == options.Length || !known.Contains(options[i]) || !values.TryAdd(options[i], options[i + 1]))
            {
                return null;
            }
        }

        return values;
    }

    private static async Task CreateUserAsync(Server server, UserEndpoints.CreateUserRequest request, TextWriter output)
    {
        UserInfo user = await server.SendAsync<UserInfo>(HttpMethod.Post, "users", request).ConfigureAwait(false);
        await output.WriteLineAsync($"Created {user.LoginName} ({user.DisplayName}).").ConfigureAwait(false);
    }

    private static async Task ListUsersAsync(Server server, string? text, TextWriter output)
    {
        string? after = null;
        do
        {
            UserEndpoints.UsersAnswer page = await server.SendAsync<UserEndpoints.UsersAnswer>(HttpMethod.Get, "users?"
                + (text is null ? null : $"search={Uri.EscapeDataString(text)}&") + (after is null ? null : $"after={Uri.EscapeDataString(after)}")).ConfigureAwait(false);
            foreach (UserInfo user in page.Users)
            {
                string state = user.Disabled ? "disabled" : $"{user.Devices} devices, {user.Connected} connected{(user.CodeExpiresAt is null ? null : ", unused code")}";
                await output.WriteLineAsync($"{user.LoginName,-32}  {user.DisplayName}  ({state})").ConfigureAwait(false);
            }

            after = page.More ? page.Users[^1].LoginName : null;
        }
        while (after is not null);
    }

    private static async Task EditAsync(Server server, string login, UserEndpoints.ChangeUserRequest change, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        user = await server.SendAsync<UserInfo>(HttpMethod.Patch, $"users/{user.Id}", change).ConfigureAwait(false);
        await output.WriteLineAsync($"Now {user.LoginName} ({user.DisplayName}){(user.Email is null ? null : $", {user.Email}")}.").ConfigureAwait(false);
    }

    private static async Task DisableAsync(Server server, string login, bool disabled, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Patch, $"users/{user.Id}", new UserEndpoints.ChangeUserRequest(Disabled: disabled)).ConfigureAwait(false);
        await output.WriteLineAsync(disabled
            ? $"Disabled {user.LoginName}. All devices are signed out."
            : $"Enabled {user.LoginName}. To sign in again: code create {user.LoginName}").ConfigureAwait(false);
    }

    private static async Task ExplainDeletionAsync(Server server, string login)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        throw new CommandException(
            $"This deletes {user.LoginName} ({user.DisplayName}) with {user.Devices} devices, the personal directory and the settings. It cannot be undone. Repeat it with --yes.");
    }

    private static async Task DeleteUserAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"users/{user.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"Deleted {user.LoginName}.").ConfigureAwait(false);
    }

    private static async Task CreateCodeAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        UserEndpoints.CodeAnswer code = await server.SendAsync<UserEndpoints.CodeAnswer>(HttpMethod.Post, $"users/{user.Id}/code").ConfigureAwait(false);
        await output.WriteLineAsync($"""
            Code for {user.LoginName}: {code.Code}
            Or open:  {code.Url}
            Works once, until {Text(code.ExpiresAt)}. Earlier codes no longer work.
            """).ConfigureAwait(false);
    }

    private static async Task WithdrawCodeAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"users/{user.Id}/code").ConfigureAwait(false);
        await output.WriteLineAsync($"{user.LoginName} has no unused code any more.").ConfigureAwait(false);
    }

    private static async Task CreateInvitationAsync(Server server, Dictionary<string, string> values, TextWriter output)
    {
        DateTimeOffset? expiresAt = null;
        if (values.TryGetValue("--hours", out string? hours))
        {
            expiresAt = int.TryParse(hours, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count is > 0 and <= 720
                ? DateTimeOffset.UtcNow.AddHours(count)
                : throw new CommandException("--hours is a whole number from 1 to 720.");
        }

        InvitationEndpoints.NewInvitationAnswer created = await server.SendAsync<InvitationEndpoints.NewInvitationAnswer>(HttpMethod.Post, "invitations",
            new InvitationEndpoints.CreateInvitationRequest(expiresAt, values.GetValueOrDefault("--email"), values.GetValueOrDefault("--note"))).ConfigureAwait(false);
        await output.WriteLineAsync($"""
            Invitation: {created.Code}
            Or open:    {created.Url}
            Works once, until {Text(created.Invitation.ExpiresAt)}.{(created.Invitation.Email is { } email ? $" A mail with the link goes to {email}." : null)}
            """).ConfigureAwait(false);
    }

    private static async Task ListInvitationsAsync(Server server, TextWriter output)
    {
        foreach (InvitationInfo invitation in (await server.SendAsync<InvitationEndpoints.InvitationsAnswer>(HttpMethod.Get, "invitations").ConfigureAwait(false)).Invitations)
        {
            string state = invitation.State switch
            {
                InvitationState.Open => $"open until {Text(invitation.ExpiresAt)}",
                InvitationState.Used => $"used by {invitation.LoginName ?? "a deleted user"}",
                InvitationState.Expired => "expired",
                _ => "withdrawn",
            };
            string about = string.Join(", ", new[] { invitation.Email, invitation.Note }.Where(text => text is not null));
            await output.WriteLineAsync($"{invitation.Id}  {Text(invitation.CreatedAt)}  {state}{(about.Length > 0 ? $"  ({about})" : null)}").ConfigureAwait(false);
        }
    }

    private static async Task WithdrawInvitationAsync(Server server, string id, TextWriter output)
    {
        if (!Guid.TryParse(id, out Guid invitation))
        {
            throw new CommandException("An invitation ID looks like 0f8fad5b-d9cb-469f-a165-70867728950e: invitation list shows them.");
        }

        await server.SendAsync(HttpMethod.Delete, $"invitations/{invitation}").ConfigureAwait(false);
        await output.WriteLineAsync("The invitation no longer works.").ConfigureAwait(false);
    }

    private static async Task ListDevicesAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        foreach (DeviceInfo device in (await server.SendAsync<UserEndpoints.UserDevicesAnswer>(HttpMethod.Get, $"users/{user.Id}/devices").ConfigureAwait(false)).Devices)
        {
            string contact = device.Connected ? "connected" : $"last contact {Text(device.LastContactAt)}";
            await output.WriteLineAsync($"{device.Id}  {device.Name}  (signed in {Text(device.EnrolledAt)}, {contact})").ConfigureAwait(false);
        }
    }

    private static async Task RemoveDevicesAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        int removed = (await server.SendAsync<UserEndpoints.RemovedAnswer>(HttpMethod.Delete, $"users/{user.Id}/devices").ConfigureAwait(false)).Removed;
        await output.WriteLineAsync($"Signed out {removed} devices of {user.LoginName}.").ConfigureAwait(false);
    }

    private static async Task RemoveDeviceAsync(Server server, string login, string device, TextWriter output)
    {
        if (!Guid.TryParse(device, out Guid id))
        {
            throw new CommandException($"Name the device by its ID, see: device list {login}");
        }

        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"users/{user.Id}/devices/{id}").ConfigureAwait(false);
        await output.WriteLineAsync($"Signed out the device of {user.LoginName}.").ConfigureAwait(false);
    }

    private static async Task CreateAdministratorAsync(Server server, string name, TextWriter output) =>
        await WriteLinkAsync(
            await server.SendAsync<AdministratorEndpoints.SetupLinkAnswer>(HttpMethod.Post, "administrators", new AdministratorEndpoints.CreateAdministratorRequest(name)).ConfigureAwait(false),
            output).ConfigureAwait(false);

    private static async Task ListAdministratorsAsync(Server server, TextWriter output)
    {
        foreach (AdministratorInfo administrator in await server.AdministratorsAsync().ConfigureAwait(false))
        {
            string state = administrator.SetupExpiresAt is { } until ? $"setup link until {Text(until)}" : administrator.Ready ? "ready" : "no password, use admin reset";
            await output.WriteLineAsync($"{administrator.Name,-32}  ({state})").ConfigureAwait(false);
        }
    }

    private static async Task ResetAdministratorAsync(Server server, string name, TextWriter output)
    {
        AdministratorInfo administrator = await server.FindAdministratorAsync(name).ConfigureAwait(false);
        await WriteLinkAsync(
            await server.SendAsync<AdministratorEndpoints.SetupLinkAnswer>(HttpMethod.Post, $"administrators/{administrator.Id}/reset").ConfigureAwait(false), output).ConfigureAwait(false);
    }

    private static async Task RemoveAdministratorAsync(Server server, string name, TextWriter output)
    {
        AdministratorInfo administrator = await server.FindAdministratorAsync(name).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"administrators/{administrator.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"Removed the administrator {administrator.Name}.").ConfigureAwait(false);
    }

    private static async Task ShowStatusAsync(Server server, TextWriter output)
    {
        const string Unknown = "not available";
        Status status = await server.SendAsync<Status>(HttpMethod.Get, "status").ConfigureAwait(false);
        string meety = status.Meety is not { } known ? Unknown
            : !known.Reachable ? "does not answer"
            : $"answers, version {known.Version ?? "unknown"}{(known.UpdateTo is { } needed ? $" (TOO OLD, update to {needed})" : string.Empty)}, integration API {known.IntegrationApi switch { true => "on", false => "off", _ => "unknown" }}";
        string mail = !status.Mail.On ? "off"
            : (status.Mail.LastSentAt is { } sent ? $"last sent {Text(sent)}" : "nothing sent yet")
                + (status.Mail.LastFailure is { } failed ? $", last problem {Text(failed.At)}: {Describe(failed.Failure)}" : null);
        await output.WriteLineAsync($"""
            Nexus     {status.Server.Version} ({status.Server.Commit ?? "unknown commit"}), since {Text(status.Server.StartedAt)}, {(status.Server.Ready ? "ready" : "NOT READY")}
            Database  {(status.Database is { } database ? $"PostgreSQL {database.Version}, {database.SizeBytes / 1_000_000} MB, {database.Connections} of {database.MaxConnections} connections" : Unknown)}
            Accounts  {(status.Accounts is { } accounts ? $"{accounts.Users} users, {accounts.DisabledUsers} disabled, {accounts.Devices} devices, {accounts.ConnectedDevices} connected, {accounts.RemovedUsers} removed" : Unknown)}
            Calls     {(status.Calls is { } calls ? $"{calls.CurrentCount} now, {calls.LastDay.Sum(outcome => outcome.Count)} in the last 24 hours" : Unknown)}
            Meety     {meety}
            Mail      {mail}
            Messages  {(status.Conversations is { } conversations ? $"{conversations.Groups} groups, {conversations.Direct} direct conversations{Left(conversations)}" : Unknown)}
            """).ConfigureAwait(false);
    }

    private static string Left(ConversationStatus conversations) =>
        conversations is { GroupsWithoutOwner: 0, WithoutMembers: 0 } ? string.Empty
            : $"; LEFT BY DELETED ACCOUNTS: {conversations.GroupsWithoutOwner} groups without owner, {conversations.WithoutMembers} without members";

    private static async Task ShowFilesAsync(Server server, TextWriter output)
    {
        FileStatus files = await server.SendAsync<FileStatus>(HttpMethod.Get, "files").ConfigureAwait(false);
        string store = !files.Enabled ? "switched off"
            : files.Available ? $"in use{(files.Space is { } space ? $", {Size(space.FreeBytes)} free of {Size(space.TotalBytes)}" : null)}"
            : $"NOT AVAILABLE: {files.Problem}";
        string states = files.States.Count == 0 ? "none"
            : string.Join(", ", files.States.Select(state => $"{state.Count} {state.State.ToString().ToLowerInvariant()} ({Size(state.Bytes)})"));
        SweepRecord sweep = files.Sweep;
        string swept = sweep.Last is not { } last || sweep.SweptAt is not { } at ? "never"
            : $"{Text(at)}: {last.Listed} objects, {last.Orphans} without a record, {last.Moved} set aside{(last.Tripped ? ", STOPPED: too many" : null)}";
        string? waiting = sweep.PausedSince is { } paused
            ? $"{Environment.NewLine}            WAITING since {Text(paused)}: look with 'files sweep', then 'files sweep --yes'"
            : null;
        string quarantine = files.Quarantine is { } aside
            ? $"{aside.Count} objects ({Size(aside.Bytes)}){(aside.OldestAt is { } oldest ? $", oldest set aside {Text(oldest)}" : null)}"
            : "not known";
        await output.WriteLineAsync($"""
            Store       {store}
            Files       {states}
            Checked     {files.Unchecked} not within {files.Settings.VerifyDays} days{(files.OldestCheckAt is { } checkedAt ? $", oldest check {Text(checkedAt)}" : null)}
            Sweep       {swept}{waiting}
            Quarantine  {quarantine}, deleted after {files.Settings.QuarantineDays} days
            """).ConfigureAwait(false);
        foreach (FileUser user in files.TopUsers)
        {
            await output.WriteLineAsync($"  {user.LoginName,-24} {user.Files,6} files {Size(user.Bytes),10}").ConfigureAwait(false);
        }
    }

    private static async Task VerifyFilesAsync(Server server, bool lostOnly, TextWriter output)
    {
        JobInfo job = await WaitAsync(server, await server.SendAsync<JobInfo>(
            HttpMethod.Post, "files/verify", new FileEndpoints.VerifyRequest(lostOnly)).ConfigureAwait(false)).ConfigureAwait(false);
        VerifyOutcome outcome = job.Verify ?? throw Failed(job);
        await output.WriteLineAsync($"Checked {outcome.Checked} files: {outcome.Lost} lost, {outcome.Found} found again.").ConfigureAwait(false);
    }

    private static async Task SweepFilesAsync(Server server, bool dryRun, bool force, TextWriter output)
    {
        JobInfo job = await WaitAsync(server, await server.SendAsync<JobInfo>(
            HttpMethod.Post, "files/sweep", new FileEndpoints.SweepRequest(dryRun, force)).ConfigureAwait(false)).ConfigureAwait(false);
        SweepOutcome outcome = job.Sweep ?? throw Failed(job);
        string found = $"{outcome.Listed} objects, {outcome.Orphans} without a record and older than the grace period.";
        await output.WriteLineAsync(dryRun
            ? $"{found}{Environment.NewLine}To set them aside: files sweep --yes"
            : outcome.Tripped
                ? $"{found}{Environment.NewLine}Nothing was moved: that is many. Check that this is the right database, then: files sweep --yes --force"
                : $"{found}{Environment.NewLine}Set aside {outcome.Moved}. To put them back: files quarantine restore").ConfigureAwait(false);
    }

    /// <summary>Until the job is no longer running.</summary>
    private static async Task<JobInfo> WaitAsync(Server server, JobInfo job)
    {
        while (job.State == JobState.Running)
        {
            await Task.Delay(JobPoll).ConfigureAwait(false);
            job = await server.SendAsync<JobInfo>(HttpMethod.Get, $"jobs/{job.Id}").ConfigureAwait(false);
        }

        return job;
    }

    private static CommandException Failed(JobInfo job) =>
        new($"The job failed after {job.Processed}. The log of the server says why.");

    private static async Task RestoreFilesAsync(Server server, TextWriter output)
    {
        RestoredFiles restored = await server.SendAsync<RestoredFiles>(HttpMethod.Post, "files/quarantine/restore").ConfigureAwait(false);
        await output.WriteLineAsync($"Put back {restored.Restored} objects; {restored.Found} lost files are ready again.").ConfigureAwait(false);
    }

    private static async Task EmptyQuarantineAsync(Server server, TextWriter output)
    {
        FileEndpoints.EmptiedAnswer emptied = await server.SendAsync<FileEndpoints.EmptiedAnswer>(HttpMethod.Post, "files/quarantine/empty")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Deleted {emptied.Deleted} objects.").ConfigureAwait(false);
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.0} GB",
        >= 1_000_000 => $"{bytes / 1e6:0.0} MB",
        >= 1_000 => $"{bytes / 1e3:0} KB",
        _ => $"{bytes} bytes",
    };

    private static async Task TestMailAsync(Server server, string address, TextWriter output)
    {
        OperationEndpoints.TestMailAnswer answer = await server.SendAsync<OperationEndpoints.TestMailAnswer>(
            HttpMethod.Post, "mail/test", new OperationEndpoints.TestMailRequest(address)).ConfigureAwait(false);
        await output.WriteLineAsync(answer.Failure is { } failure
            ? throw new CommandException($"Not sent: {Describe(failure)}.")
            : "The mail server has taken the mail. Look into the mailbox.").ConfigureAwait(false);
    }

    private static string Describe(MailFailure failure) => failure switch
    {
        MailFailure.NotReachable => "the mail server does not answer",
        MailFailure.NotEncrypted => "no encrypted connection, check the security setting and the certificate",
        MailFailure.SignInRefused => "the mail server refuses the user name or password",
        MailFailure.Refused => "the mail server refuses the sender or the recipient",
        _ => "a temporary problem of the mail server",
    };

    private static async Task RevokeAllAsync(Server server, TextWriter output)
    {
        RevokedSignIns revoked = await server.SendAsync<RevokedSignIns>(HttpMethod.Post, "recovery/revoke-all").ConfigureAwait(false);
        await output.WriteLineAsync($"Signed out {revoked.Devices} devices of {revoked.Users} users and withdrew {revoked.Invitations} invitations. For each user: code create <login name>").ConfigureAwait(false);
    }

    private static async Task ShowLeftoversAsync(Server server, TextWriter output) =>
        await output.WriteLineAsync($"{Describe(await server.SendAsync<Leftovers>(HttpMethod.Get, "recovery/cleanup").ConfigureAwait(false))}\nTo remove it: cleanup --yes").ConfigureAwait(false);

    private static async Task CleanUpAsync(Server server, TextWriter output) =>
        await output.WriteLineAsync($"Removed. {Describe(await server.SendAsync<Leftovers>(HttpMethod.Post, "recovery/cleanup").ConfigureAwait(false))}").ConfigureAwait(false);

    private static string Describe(Leftovers left) =>
        $"From before {Text(left.Before)}: {left.Calls} calls ({left.MeetingsReady} with a meeting), {left.Codes} unused codes and invitations, "
        + $"{left.Sessions} sessions of administrators, {left.Requests} remembered starts of calls.";

    private static async Task RenewKeysAsync(Server server, TextWriter output)
    {
        OperationEndpoints.KeysAnswer renewed = await server.SendAsync<OperationEndpoints.KeysAnswer>(HttpMethod.Post, "keys").ConfigureAwait(false);
        await output.WriteLineAsync($"New keys are in use. Ended {renewed.EndedCalls} calls.").ConfigureAwait(false);
    }

    private static Task WriteLinkAsync(AdministratorEndpoints.SetupLinkAnswer link, TextWriter output) => output.WriteLineAsync($"""
        To set a password, open:  {link.Url}
        Works once, until {Text(link.ExpiresAt)}.
        """);

    private static string Text(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static HttpClient Connect(string socketPath)
    {
        SocketsHttpHandler handler = new()
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpClient(handler) { BaseAddress = new Uri("http://localhost/admin/v1/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>The message is for the operator.</summary>
    private sealed class CommandException(string message) : Exception(message);

    /// <summary>Requests to the Admin API. A refusal becomes a <see cref="CommandException"/>.</summary>
    private sealed class Server(HttpClient client)
    {
        private static readonly JsonSerializerOptions AsServer = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

        public async Task<UserInfo> FindAsync(string login) =>
            (await SendAsync<UserEndpoints.UsersAnswer>(HttpMethod.Get, $"users?loginName={Uri.EscapeDataString(login)}").ConfigureAwait(false)).Users is [UserInfo user]
                ? user
                : throw new CommandException("There is no such user.");

        public async Task<IReadOnlyList<AdministratorInfo>> AdministratorsAsync() =>
            (await SendAsync<AdministratorEndpoints.AdministratorsAnswer>(HttpMethod.Get, "administrators").ConfigureAwait(false)).Administrators;

        public async Task<AdministratorInfo> FindAdministratorAsync(string name) =>
            (await AdministratorsAsync().ConfigureAwait(false)).SingleOrDefault(administrator => administrator.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new CommandException("There is no such administrator.");

        public async Task<T> SendAsync<T>(HttpMethod method, string path, object? content = null)
        {
            using HttpResponseMessage response = await GetResponseAsync(method, path, content).ConfigureAwait(false);
            return (await response.Content.ReadFromJsonAsync<T>(AsServer).ConfigureAwait(false))!;
        }

        public async Task SendAsync(HttpMethod method, string path, object? content = null) =>
            (await GetResponseAsync(method, path, content).ConfigureAwait(false)).Dispose();

        private async Task<HttpResponseMessage> GetResponseAsync(HttpMethod method, string path, object? content)
        {
            using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
            request.Content = content is null ? null : JsonContent.Create(content);
            HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                throw new CommandException(await ReasonAsync(response).ConfigureAwait(false));
            }
        }

        private static async Task<string> ReasonAsync(HttpResponseMessage response)
        {
            try
            {
                if (await response.Content.ReadFromJsonAsync<ProblemDetails>().ConfigureAwait(false) is { Title: { } title })
                {
                    return title;
                }
            }
            catch (JsonException)
            {
                // Not from this API.
            }

            return $"The server answered {(int)response.StatusCode}.";
        }
    }
}
