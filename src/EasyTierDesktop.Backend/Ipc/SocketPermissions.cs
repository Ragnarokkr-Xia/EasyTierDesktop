namespace EasyTierDesktop.Backend.Ipc;

public sealed record SocketPermissions(
    UnixFileMode DirectoryMode,
    UnixFileMode FileMode,
    bool DirectoryModeExplicit = false,
    bool FileModeExplicit = false)
{
    public const string DirectoryModeEnvironmentVariable = "EASYTIER_DESKTOP_SOCKET_DIR_MODE";
    public const string FileModeEnvironmentVariable = "EASYTIER_DESKTOP_SOCKET_MODE";

    private const int OwnerDirectoryBits = 0x1C0; // 0700
    private const int OwnerSocketBits = 0x180; // 0600
    private const int MaxPermissionBits = 0x1FF; // 0777

    public static SocketPermissions Default { get; } = new(
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
        UnixFileMode.UserRead | UnixFileMode.UserWrite);

    public static SocketPermissions Resolve(string? directoryModeText = null, string? fileModeText = null)
    {
        var directoryText = directoryModeText ?? Environment.GetEnvironmentVariable(DirectoryModeEnvironmentVariable);
        var fileText = fileModeText ?? Environment.GetEnvironmentVariable(FileModeEnvironmentVariable);

        var directoryExplicit = !string.IsNullOrWhiteSpace(directoryText);
        var fileExplicit = !string.IsNullOrWhiteSpace(fileText);

        var directoryMode = directoryExplicit
            ? ParseMode(directoryText!, isDirectory: true)
            : Default.DirectoryMode;
        var fileMode = fileExplicit
            ? ParseMode(fileText!, isDirectory: false)
            : Default.FileMode;

        return new SocketPermissions(directoryMode, fileMode, directoryExplicit, fileExplicit);
    }

    public static bool TryParseMode(
        string? text,
        bool isDirectory,
        out UnixFileMode mode,
        out string? error)
    {
        mode = default;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = isDirectory
                ? $"{DirectoryModeEnvironmentVariable} must be an octal permission such as 0700."
                : $"{FileModeEnvironmentVariable} must be an octal permission such as 0600.";
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[2..];
        }

        if (trimmed.Length is < 1 or > 8)
        {
            error = InvalidModeMessage(isDirectory);
            return false;
        }

        var value = 0;
        foreach (var ch in trimmed)
        {
            if (ch is < '0' or > '7')
            {
                error = InvalidModeMessage(isDirectory);
                return false;
            }

            value = (value * 8) + (ch - '0');
            if (value > MaxPermissionBits)
            {
                error = InvalidModeMessage(isDirectory);
                return false;
            }
        }

        var required = isDirectory ? OwnerDirectoryBits : OwnerSocketBits;
        if ((value & required) != required)
        {
            error = isDirectory
                ? "Socket directory permissions must include owner read, write, and execute (at least 0700)."
                : "Socket file permissions must include owner read and write (at least 0600).";
            return false;
        }

        mode = (UnixFileMode)value;
        return true;
    }

    public static UnixFileMode ParseMode(string text, bool isDirectory)
    {
        if (!TryParseMode(text, isDirectory, out var mode, out var error))
        {
            throw new ArgumentException(error, nameof(text));
        }

        return mode;
    }

    private static string InvalidModeMessage(bool isDirectory)
    {
        var variable = isDirectory
            ? DirectoryModeEnvironmentVariable
            : FileModeEnvironmentVariable;
        var example = isDirectory ? "0700" : "0600";
        return $"{variable} must be an octal permission between 0000 and 0777 (for example {example}).";
    }
}
