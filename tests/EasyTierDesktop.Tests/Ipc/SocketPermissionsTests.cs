using EasyTierDesktop.Backend.Ipc;
using Xunit;

namespace EasyTierDesktop.Tests.Ipc;

public sealed class SocketPermissionsTests
{
    private static UnixFileMode Octal(string value) => (UnixFileMode)Convert.ToInt32(value, 8);

    [Theory]
    [InlineData("0700")]
    [InlineData("700")]
    [InlineData("0o750")]
    [InlineData("0770")]
    [InlineData("0755")]
    public void ParseMode_AcceptsValidDirectoryModes(string text)
    {
        var mode = SocketPermissions.ParseMode(text, isDirectory: true);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode & Octal("700"));
    }

    [Theory]
    [InlineData("0600")]
    [InlineData("600")]
    [InlineData("0o640")]
    [InlineData("0660")]
    public void ParseMode_AcceptsValidSocketFileModes(string text)
    {
        var mode = SocketPermissions.ParseMode(text, isDirectory: false);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode & Octal("600"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("0999")]
    [InlineData("0800")]
    [InlineData("1777")]
    [InlineData("600")]
    [InlineData("500")]
    public void TryParseMode_RejectsInvalidDirectoryModes(string text)
    {
        Assert.False(SocketPermissions.TryParseMode(text, isDirectory: true, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0999")]
    [InlineData("1777")]
    [InlineData("0400")]
    [InlineData("0200")]
    [InlineData("0000")]
    public void TryParseMode_RejectsInvalidSocketFileModes(string text)
    {
        Assert.False(SocketPermissions.TryParseMode(text, isDirectory: false, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Resolve_UsesSecureDefaultsWhenUnset()
    {
        var oldDir = Environment.GetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable);
        var oldFile = Environment.GetEnvironmentVariable(SocketPermissions.FileModeEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable, null);
            Environment.SetEnvironmentVariable(SocketPermissions.FileModeEnvironmentVariable, null);

            var resolved = SocketPermissions.Resolve();

            Assert.Equal(Octal("700"), resolved.DirectoryMode);
            Assert.Equal(Octal("600"), resolved.FileMode);
            Assert.False(resolved.DirectoryModeExplicit);
            Assert.False(resolved.FileModeExplicit);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable, oldDir);
            Environment.SetEnvironmentVariable(SocketPermissions.FileModeEnvironmentVariable, oldFile);
        }
    }

    [Fact]
    public void Resolve_ReadsEnvironmentAndCliArgumentsOverrideIt()
    {
        var oldDir = Environment.GetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable);
        var oldFile = Environment.GetEnvironmentVariable(SocketPermissions.FileModeEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable, "0770");
            Environment.SetEnvironmentVariable(SocketPermissions.FileModeEnvironmentVariable, "0660");

            var fromEnv = SocketPermissions.Resolve();
            Assert.Equal(Octal("770"), fromEnv.DirectoryMode);
            Assert.Equal(Octal("660"), fromEnv.FileMode);
            Assert.True(fromEnv.DirectoryModeExplicit);
            Assert.True(fromEnv.FileModeExplicit);

            var fromArgs = SocketPermissions.Resolve("0750", "0640");
            Assert.Equal(Octal("750"), fromArgs.DirectoryMode);
            Assert.Equal(Octal("640"), fromArgs.FileMode);
            Assert.True(fromArgs.DirectoryModeExplicit);
            Assert.True(fromArgs.FileModeExplicit);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable, oldDir);
            Environment.SetEnvironmentVariable(SocketPermissions.FileModeEnvironmentVariable, oldFile);
        }
    }

    [Fact]
    public void Resolve_ThrowsForInvalidMode()
    {
        var oldDir = Environment.GetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable, null);
            Assert.Throws<ArgumentException>(() => SocketPermissions.Resolve("0600", null));
        }
        finally
        {
            Environment.SetEnvironmentVariable(SocketPermissions.DirectoryModeEnvironmentVariable, oldDir);
        }
    }
}
