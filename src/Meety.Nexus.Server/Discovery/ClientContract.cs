namespace Meety.Nexus.Server.Discovery;

/// <summary>The contract of the Client API: the <c>major.minor</c> of Nexus at its last change. Clients name the
/// contract they were built for; the web client keeps the same value in <c>src/protocol/discovery.ts</c>.</summary>
public static class ClientContract
{
    /// <summary>What this server speaks.</summary>
    public const string Current = "0.5";

    /// <summary>The oldest contract that still works: before 1.0.0 the minor of the last breaking change.</summary>
    public const string Oldest = "0.5";

    /// <summary>Path of the generation of the Client API below the server's address.</summary>
    public const string Base = "/api/v1";

    /// <returns>Where <paramref name="contract"/> stands: <c>-1</c> older than <see cref="Oldest"/>, <c>0</c>
    /// served, <c>1</c> newer than <see cref="Current"/>; <c>null</c> if it is no <c>major.minor</c>.</returns>
    public static int? Compare(string? contract)
    {
        if (Parse(contract) is not { } given)
        {
            return null;
        }

        return given.CompareTo(Parse(Oldest)!.Value) < 0 ? -1 : given.CompareTo(Parse(Current)!.Value) > 0 ? 1 : 0;
    }

    private static (int Major, int Minor)? Parse(string? contract) =>
        contract?.Split('.') is [{ Length: > 0 and <= 4 } major, { Length: > 0 and <= 4 } minor]
        && major.All(char.IsAsciiDigit) && minor.All(char.IsAsciiDigit)
            ? (int.Parse(major, System.Globalization.CultureInfo.InvariantCulture), int.Parse(minor, System.Globalization.CultureInfo.InvariantCulture))
            : null;
}
