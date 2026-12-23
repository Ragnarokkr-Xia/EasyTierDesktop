using System;
using EasyTierDesktop.App.Services;
using Xunit;

namespace EasyTierDesktop.Tests.App;

public class LocalizationTests
{
    private static readonly string[] Languages = ["zh-CN", "zh-TW", "en"];

    private static readonly string[] RequiredKeys =
    [
        "nav.network",
        "nav.logs",
        "nav.configServer",
        "nav.settings",
        "a11y.mainNavigation",
        "network.title",
        "logs.title",
        "configServer.title",
        "settings.title",
        "network.instances",
        "network.empty",
        "network.new",
        "network.import",
        "network.export",
        "network.reset",
        "network.rename",
        "network.delete",
        "network.start",
        "network.stop",
        "network.readonly",
        "network.remoteBadge",
        "network.deleteConfirm",
        "network.resetConfirm",
        "editor.basic",
        "editor.advanced",
        "runtime.state",
        "runtime.logs",
        "runtime.exportLogs",
        "runtime.empty",
        "runtime.node",
        "runtime.type",
        "runtime.nextHop",
        "runtime.connectionCount",
        "runtime.connections",
        "runtime.identity",
        "runtime.routing",
        "runtime.natStun",
        "runtime.peerId",
        "runtime.version",
        "runtime.ipv4",
        "runtime.ipv6",
        "runtime.publicIpv6",
        "runtime.publicIpv6Prefix",
        "runtime.cost",
        "runtime.pathLatency",
        "runtime.featureFlags",
        "runtime.tunnelType",
        "runtime.localAddr",
        "runtime.remoteAddr",
        "runtime.resolvedRemoteAddr",
        "runtime.lossRate",
        "runtime.rxBytes",
        "runtime.txBytes",
        "runtime.rxPackets",
        "runtime.txPackets",
        "runtime.closed",
        "runtime.noConnections",
        "runtime.fec",
        "runtime.fecActive",
        "runtime.fecRecovered",
        "runtime.fecTxRepairs",
        "runtime.fecRxRepairs",
        "runtime.udpNatType",
        "runtime.tcpNatType",
        "runtime.publicIps",
        "runtime.portRange",
        "runtime.showDetails",
        "runtime.hideDetails",
        "runtime.flag.publicServer",
        "runtime.flag.credentialPeer",
        "runtime.flag.needP2p",
        "runtime.flag.disableP2p",
        "runtime.flag.avoidRelayData",
        "runtime.flag.disableRelayData",
        "runtime.flag.kcpInput",
        "runtime.flag.quicInput",
        "runtime.flag.noRelayKcp",
        "runtime.flag.noRelayQuic",
        "runtime.flag.ipv6PublicAddrProvider",
        "runtime.flag.overlayOwner",
        "node.local",
        "node.server",
        "node.p2p",
        "node.relay",
        "state.stopped",
        "state.starting",
        "state.running",
        "state.stopping",
        "state.error",
        "status.connected",
        "status.connecting",
        "status.disconnected",
        "status.error",
        "card.stun",
        "card.dns",
        "card.portForward",
        "field.dhcpV6",
        "field.dhcpV6Cidr",
        "field.dataCompressAlgo",
        "field.enableUdpFec",
        "field.enableUdpFecKcp",
        "field.enableUdpFecQuic",
        "field.dnsDomain",
        "field.dnsZones",
        "field.portForwards",
        "field.stunServers",
        "field.tcpStunServers",
        "field.stunServersV6",
        "editor.dnsZoneTitle",
        "editor.dnsZoneOrigin",
        "editor.dnsZoneTtl",
        "editor.dnsRecords",
        "editor.dnsRecordName",
        "editor.dnsRecordType",
        "editor.dnsRecordTtl",
        "editor.dnsRecordValue",
        "editor.portForwardBindAddr",
        "editor.portForwardDstAddr",
        "editor.portForwardProto",
        "editor.portForwardComment",
        "backend.connect.action",
        "backend.start.title",
        "backend.start.message",
        "backend.start.confirm",
        "backend.stop.action",
        "backend.stop.title",
        "backend.stop.message",
        "backend.stop.holding",
        "backend.stop.confirmed",
        "logs.filter.all",
        "logs.filter.info",
        "logs.filter.warning",
        "logs.filter.error",
        "logs.count",
        "logs.clear",
        "logs.empty",
        "configServer.status",
        "configServer.settings",
        "configServer.url",
        "configServer.urlInvalid",
        "configServer.hostname",
        "configServer.machineId",
        "configServer.regenerate",
        "configServer.secureMode",
        "configServer.autoConnect",
        "configServer.connect",
        "configServer.disconnect",
        "configServer.managed",
        "configServer.viewInNetwork",
        "configServer.state.disconnected",
        "configServer.state.starting",
        "configServer.state.connecting",
        "configServer.state.connected",
        "configServer.state.stopping",
        "configServer.warning",
        "settings.behavior",
        "settings.autoReconnect",
        "settings.logLevel",
        "settings.logLevel.info",
        "settings.logLevel.warning",
        "settings.logLevel.error",
        "settings.logLevel.off",
        "settings.maxLogEntries",
        "settings.maxLogEntriesHint",
        "settings.version",
        "settings.appVersion",
        "settings.ffiVersion",
        "settings.backendVersion",
        "settings.socketPath",
        "settings.privileged",
        "settings.yes",
        "settings.no",
        "settings.ffiLoaded",
        "settings.about",
        "settings.aboutEasyTier",
        "settings.aboutAwaui",
        "settings.theme",
        "settings.language",
        "theme.auto",
        "theme.light",
        "theme.dark",
        "language.system",
        "language.zh-CN",
        "language.zh-TW",
        "language.en",
        "common.ok",
        "common.cancel",
        "common.save",
        "common.delete",
        "common.confirm",
        "common.rename",
        "common.error",
        "common.loading",
        "common.retry",
        "common.close",
        "common.copy",
        "error.connection",
        "error.readonly",
        "error.validation",
        "error.protocolMismatch",
        "error.io",
        "error.ffiUnavailable",
        "error.configServerActive",
        "error.generic",
    ];

    [Fact]
    public void SupportedLanguages_ContainsSystemAndThreeExplicitLanguages()
    {
        Assert.Equal(["system", "zh-CN", "zh-TW", "en"], Localization.SupportedLanguages);
    }

    [Fact]
    public void RequiredKeys_ExistInEveryExplicitLanguage()
    {
        foreach (var language in Languages)
        {
            foreach (var key in RequiredKeys)
            {
                var value = Localization.T(key, language);
                Assert.False(string.IsNullOrWhiteSpace(value), $"Missing translation for '{key}' in '{language}'.");
                Assert.NotEqual(key, value);
            }
        }
    }

    [Fact]
    public void SimplifiedAndTraditionalChinese_DifferForVisibleLabels()
    {
        Assert.NotEqual(Localization.T("nav.settings", "zh-CN"), Localization.T("nav.settings", "zh-TW"));
        Assert.NotEqual(Localization.T("network.start", "zh-CN"), Localization.T("network.start", "zh-TW"));
        Assert.Equal("设置", Localization.T("nav.settings", "zh-CN"));
        Assert.Equal("設定", Localization.T("nav.settings", "zh-TW"));
    }

    [Fact]
    public void UnknownLanguage_FallsBackToEnglish()
    {
        Assert.Equal(Localization.T("nav.network", "en"), Localization.T("nav.network", "fr-FR"));
        Assert.Equal("en", Localization.ResolveLanguage("fr-FR"));
        Assert.Equal("en", Localization.ResolveLanguage("de"));
    }

    [Theory]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-Hant", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("zh-MO", "zh-TW")]
    [InlineData("en-US", "en")]
    [InlineData("fr-FR", "en")]
    public void SystemLanguage_MapsToSupportedLanguage(string systemLanguage, string expected)
    {
        Assert.Equal(expected, Localization.ResolveLanguage("system", systemLanguage));
        Assert.Equal(
            Localization.T("nav.network", expected),
            Localization.T("nav.network", "system", systemLanguage));
    }

    [Fact]
    public void ResolveLanguage_ExplicitLanguageWinsOverSystemLanguage()
    {
        Assert.Equal("zh-TW", Localization.ResolveLanguage("zh-TW", "en-US"));
        Assert.Equal("en", Localization.ResolveLanguage("en", "zh-CN"));
        Assert.Equal("zh-CN", Localization.ResolveLanguage("zh-CN", "zh-TW"));
    }

    [Fact]
    public void MissingKey_FallsBackToEnglishThenKey()
    {
        Assert.Equal("Network", Localization.T("nav.network", "en"));
        Assert.Equal("does.not.exist", Localization.T("does.not.exist", "zh-CN"));
        Assert.Equal("does.not.exist", Localization.T("does.not.exist", "system", "zh-CN"));
    }

    [Fact]
    public void NullOrEmptyKey_ReturnsEmptyString()
    {
        Assert.Equal("", Localization.T("", "en"));
        Assert.Equal("", Localization.T(null!, "en"));
    }

    [Fact]
    public void NullOrEmptyLanguage_BehavesLikeSystem()
    {
        Assert.Equal(
            Localization.T("nav.settings", "system", "zh-TW"),
            Localization.T("nav.settings", null!, "zh-TW"));
        Assert.Equal(
            Localization.T("nav.settings", "system"),
            Localization.T("nav.settings", null!));
    }
}
