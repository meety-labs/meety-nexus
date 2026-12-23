using System.Globalization;

namespace Meety.Nexus.Server.Discovery;

/// <summary>A version of a client: <c>major.minor.patch</c>, nothing else.</summary>
public readonly record struct ClientVersion(int Major, int Minor, int Patch) : IComparable<ClientVersion>
{
    public static ClientVersion? Parse(string? text) =>
        text?.Split('.') is [var major, var minor, var patch] && Number(major) is { } a && Number(minor) is { } b && Number(patch) is { } c
            ? new ClientVersion(a, b, c)
            : null;

    public int CompareTo(ClientVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major) : Minor != other.Minor ? Minor.CompareTo(other.Minor) : Patch.CompareTo(other.Patch);

    public static bool operator <(ClientVersion left, ClientVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(ClientVersion left, ClientVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(ClientVersion left, ClientVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(ClientVersion left, ClientVersion right) => left.CompareTo(right) >= 0;

    public static ClientVersion Max(ClientVersion left, ClientVersion right) => left >= right ? left : right;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    private static int? Number(string part) =>
        part.Length is > 0 and <= 6 && part.All(char.IsAsciiDigit) && (part.Length == 1 || part[0] != '0')
            ? int.Parse(part, CultureInfo.InvariantCulture)
            : null;
}
