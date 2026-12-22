#pragma warning disable CA1416 // WellKnownSidType enum values are compared as data on all platforms.
using System;
using System.Linq;
using System.Security.Principal;
using EasyTierDesktop.Backend.Ipc;
using Xunit;

namespace EasyTierDesktop.Tests.Ipc;

public sealed class WindowsPipeAclTests
{
    [Fact]
    public void Parse_DefaultsToReadWrite_AndSupportsRights()
    {
        var entries = WindowsPipeAclOptions.Parse(
            "Users, BUILTIN\\Administrators:read ; S-1-5-32-545:write; Everyone:full");

        Assert.Equal(4, entries.Count);
        Assert.Equal(new WindowsPipeAclEntry("Users", WindowsPipeAclRights.ReadWrite), entries[0]);
        Assert.Equal(new WindowsPipeAclEntry(@"BUILTIN\Administrators", WindowsPipeAclRights.Read), entries[1]);
        Assert.Equal(new WindowsPipeAclEntry("S-1-5-32-545", WindowsPipeAclRights.Write), entries[2]);
        Assert.Equal(new WindowsPipeAclEntry("Everyone", WindowsPipeAclRights.FullControl), entries[3]);
    }

    [Fact]
    public void Parse_SkipsEmptyAndDeduplicates()
    {
        var entries = WindowsPipeAclOptions.Parse("Users,,users; Users:readwrite");
        Assert.Single(entries);
        Assert.Equal("Users", entries[0].Principal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",, ;;")]
    public void Parse_ReturnsEmptyForBlankInput(string? text)
    {
        Assert.Empty(WindowsPipeAclOptions.Parse(text));
    }

    [Theory]
    [InlineData("Users:unknown")]
    [InlineData(":readwrite")]
    [InlineData("Users:")]
    [InlineData("S-not-a-sid")]
    [InlineData("*S-1-5-32-545:bad")]
    public void Parse_RejectsInvalidEntries(string text)
    {
        Assert.Throws<ArgumentException>(() => WindowsPipeAclOptions.Parse(text));
    }

    [Fact]
    public void Resolve_UsesCliOverEnvironment_AndReturnsNullWhenUnset()
    {
        var old = Environment.GetEnvironmentVariable(WindowsPipeAclOptions.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(WindowsPipeAclOptions.EnvironmentVariable, null);
            Assert.Null(WindowsPipeAclOptions.Resolve());

            Environment.SetEnvironmentVariable(WindowsPipeAclOptions.EnvironmentVariable, "Users");
            var fromEnv = WindowsPipeAclOptions.Resolve();
            Assert.NotNull(fromEnv);
            Assert.Equal("Users", fromEnv!.Entries.Single().Principal);

            var fromCli = WindowsPipeAclOptions.Resolve("Authenticated Users:read");
            Assert.NotNull(fromCli);
            Assert.Equal("Authenticated Users", fromCli!.Entries.Single().Principal);
            Assert.Equal(WindowsPipeAclRights.Read, fromCli.Entries.Single().Rights);

            Assert.Throws<ArgumentException>(() => WindowsPipeAclOptions.Resolve(",,;"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(WindowsPipeAclOptions.EnvironmentVariable, old);
        }
    }

    [Theory]
    [InlineData("Everyone", WellKnownSidType.WorldSid)]
    [InlineData("World", WellKnownSidType.WorldSid)]
    [InlineData("Users", WellKnownSidType.BuiltinUsersSid)]
    [InlineData(@"BUILTIN\Users", WellKnownSidType.BuiltinUsersSid)]
    [InlineData("Administrators", WellKnownSidType.BuiltinAdministratorsSid)]
    [InlineData("Authenticated Users", WellKnownSidType.AuthenticatedUserSid)]
    [InlineData(@"NT AUTHORITY\SYSTEM", WellKnownSidType.LocalSystemSid)]
    [InlineData("SYSTEM", WellKnownSidType.LocalSystemSid)]
    [InlineData("INTERACTIVE", WellKnownSidType.InteractiveSid)]
    public void TryMapWellKnownSid_MapsCommonNames(string name, WellKnownSidType expected)
    {
        Assert.Equal(expected, WindowsPipeAclOptions.TryMapWellKnownSid(name));
    }

    [Fact]
    public void TryMapWellKnownSid_ReturnsNullForUnknownOrCustomNames()
    {
        Assert.Null(WindowsPipeAclOptions.TryMapWellKnownSid("SomeCustomUser"));
        Assert.Null(WindowsPipeAclOptions.TryMapWellKnownSid(""));
    }

    [Theory]
    [InlineData("S-1-5-32-545", true)]
    [InlineData("*S-1-5-21-1-2-3-1000", true)]
    [InlineData("S-1-5", true)]
    [InlineData("S-1-5-abc", false)]
    [InlineData("Users", false)]
    [InlineData("", false)]
    public void IsSidText_ValidatesSidShape(string text, bool expected)
    {
        Assert.Equal(expected, WindowsPipeAclOptions.IsSidText(text));
    }
}
