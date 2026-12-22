using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace EasyTierDesktop.Backend.Ipc;

public enum WindowsPipeAclRights
{
    Read,
    Write,
    ReadWrite,
    FullControl,
}

public sealed record WindowsPipeAclEntry(string Principal, WindowsPipeAclRights Rights);

public sealed class WindowsPipeAclOptions
{
    public const string EnvironmentVariable = "EASYTIER_DESKTOP_PIPE_ACL";

    private static readonly Regex SidPattern = new(
        @"^\*?S-\d+-\d+(?:-\d+)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public WindowsPipeAclOptions(IReadOnlyList<WindowsPipeAclEntry> entries)
    {
        Entries = entries ?? throw new ArgumentNullException(nameof(entries));
        if (Entries.Count == 0)
        {
            throw new ArgumentException("At least one pipe ACL principal is required.", nameof(entries));
        }
    }

    public IReadOnlyList<WindowsPipeAclEntry> Entries { get; }

    public static WindowsPipeAclOptions? Resolve(string? cliValue = null)
    {
        var text = cliValue ?? Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var entries = Parse(text);
        if (entries.Count == 0)
        {
            throw new ArgumentException(
                $"{EnvironmentVariable} must contain at least one account name or SID.");
        }

        return new WindowsPipeAclOptions(entries);
    }

    public static IReadOnlyList<WindowsPipeAclEntry> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<WindowsPipeAclEntry>();
        }

        var result = new List<WindowsPipeAclEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split(new[] { ',', ';' }, StringSplitOptions.None))
        {
            var item = raw.Trim();
            if (item.Length == 0)
            {
                continue;
            }

            var principal = item;
            var rights = WindowsPipeAclRights.ReadWrite;
            var colon = item.LastIndexOf(':');
            if (colon >= 0)
            {
                principal = item[..colon].Trim();
                var rightsText = item[(colon + 1)..].Trim();
                rights = ParseRights(rightsText);
            }

            ValidatePrincipal(principal);
            var key = principal + ":" + rights;
            if (!seen.Add(key))
            {
                continue;
            }

            result.Add(new WindowsPipeAclEntry(principal, rights));
        }

        return result;
    }

    public static bool IsSidText(string principal) =>
        !string.IsNullOrWhiteSpace(principal) && SidPattern.IsMatch(principal.Trim());

#pragma warning disable CA1416 // Enum values are mapped to Windows SIDs only when CreatePipeSecurity runs on Windows.
    public static WellKnownSidType? TryMapWellKnownSid(string principal)
    {
        var name = principal?.Trim() ?? "";
        if (name.Length == 0)
        {
            return null;
        }

        if (name.Equals("Everyone", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("World", StringComparison.OrdinalIgnoreCase))
        {
            return WellKnownSidType.WorldSid;
        }

        if (name.Equals("Users", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(@"BUILTIN\Users", StringComparison.OrdinalIgnoreCase))
        {
            return WellKnownSidType.BuiltinUsersSid;
        }

        if (name.Equals("Administrators", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(@"BUILTIN\Administrators", StringComparison.OrdinalIgnoreCase))
        {
            return WellKnownSidType.BuiltinAdministratorsSid;
        }

        if (name.Equals("Authenticated Users", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("AuthenticatedUsers", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(@"NT AUTHORITY\Authenticated Users", StringComparison.OrdinalIgnoreCase))
        {
            return WellKnownSidType.AuthenticatedUserSid;
        }

        if (name.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(@"NT AUTHORITY\SYSTEM", StringComparison.OrdinalIgnoreCase))
        {
            return WellKnownSidType.LocalSystemSid;
        }

        if (name.Equals("INTERACTIVE", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(@"NT AUTHORITY\INTERACTIVE", StringComparison.OrdinalIgnoreCase))
        {
            return WellKnownSidType.InteractiveSid;
        }

        return null;
    }
#pragma warning restore CA1416

    [SupportedOSPlatform("windows")]
    public PipeSecurity CreatePipeSecurity()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows pipe ACLs are only supported on Windows.");
        }

        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.AddAccessRule(new PipeAccessRule(administrators, PipeAccessRights.FullControl, AccessControlType.Allow));

        foreach (var entry in Entries)
        {
            var identity = ResolveIdentity(entry.Principal);
            security.AddAccessRule(new PipeAccessRule(identity, MapRights(entry.Rights), AccessControlType.Allow));
        }

        return security;
    }

    [SupportedOSPlatform("windows")]
    private static IdentityReference ResolveIdentity(string principal)
    {
        var trimmed = principal.Trim();
        if (IsSidText(trimmed))
        {
            return new SecurityIdentifier(trimmed.TrimStart('*'));
        }

        if (TryMapWellKnownSid(trimmed) is { } wellKnown)
        {
            return new SecurityIdentifier(wellKnown, null);
        }

        try
        {
            return new NTAccount(trimmed).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            throw new ArgumentException($"Unknown Windows pipe ACL principal '{principal}'.", nameof(principal), ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static PipeAccessRights MapRights(WindowsPipeAclRights rights) => rights switch
    {
        WindowsPipeAclRights.Read => PipeAccessRights.Read,
        WindowsPipeAclRights.Write => PipeAccessRights.Write,
        WindowsPipeAclRights.ReadWrite => PipeAccessRights.ReadWrite,
        _ => PipeAccessRights.FullControl,
    };

    private static WindowsPipeAclRights ParseRights(string text) => text.ToLowerInvariant() switch
    {
        "read" => WindowsPipeAclRights.Read,
        "write" => WindowsPipeAclRights.Write,
        "readwrite" or "read-write" or "rw" => WindowsPipeAclRights.ReadWrite,
        "full" or "fullcontrol" => WindowsPipeAclRights.FullControl,
        _ => throw new ArgumentException(
            $"Invalid Windows pipe ACL rights '{text}'. Use read, write, readwrite, or full."),
    };

    private static void ValidatePrincipal(string principal)
    {
        if (string.IsNullOrWhiteSpace(principal))
        {
            throw new ArgumentException("Windows pipe ACL principal must not be empty.");
        }

        if ((principal.StartsWith("S-", StringComparison.OrdinalIgnoreCase) ||
             principal.StartsWith("*S-", StringComparison.OrdinalIgnoreCase)) &&
            !IsSidText(principal))
        {
            throw new ArgumentException($"Invalid Windows pipe ACL SID '{principal}'.");
        }
    }
}
