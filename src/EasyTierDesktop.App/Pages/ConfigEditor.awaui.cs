using System.Globalization;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using FormField = EasyTierDesktop.App.Services.FormField;
using Button = AwA.Arc.Button;
using Input = AwA.Arc.Input;

namespace EasyTierDesktop.App.Pages;

public partial class ConfigEditor
{
    readonly State<NetworkConfig?> _draft = new((NetworkConfig?)null);
    readonly State<string> _activeTab = new("basic");
    readonly State<bool> _listOpen = new(false);
    readonly State<FormField?> _activeField = new((FormField?)null);
    readonly State<bool> _resetOpen = new(false);
    readonly State<bool> _renameOpen = new(false);
    readonly State<Dictionary<string, string>> _numberTexts = new(new Dictionary<string, string>());

    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;

    string InstanceName => _draft.Value?.InstanceName ?? Store.SelectedInstance.Value ?? "";

    string HeaderDisplayName
    {
        get
        {
            var draft = _draft.Value;
            if (draft is null)
            {
                return InstanceName;
            }

            if (!string.IsNullOrWhiteSpace(draft.DisplayName))
            {
                return draft.DisplayName;
            }

            return InstanceName;
        }
    }

    string ActiveFieldTitle => _activeField.Value is { } active ? Store.T(active.TitleKey) : "";

    string HeaderStateKey() => Store.SelectedRunState.Value switch
    {
        RunState.Starting => "starting",
        RunState.Running => "running",
        RunState.Stopping => "stopping",
        RunState.Error => "error",
        _ => "stopped",
    };

    BadgeVariant HeaderStateBadgeVariant() => Store.SelectedRunState.Value switch
    {
        RunState.Running => BadgeVariant.Success,
        RunState.Starting or RunState.Stopping => BadgeVariant.Warning,
        RunState.Error => BadgeVariant.Danger,
        _ => BadgeVariant.Secondary,
    };

    string? HeaderStateMessage()
    {
        if (Store.SelectedRunState.Value != RunState.Error)
        {
            return null;
        }

        return Store.Configs.Value
            .FirstOrDefault(c => c.InstanceName == Store.SelectedInstance.Value)?
            .StateMessage;
    }

    protected override void OnMount()
    {
        if (Store.EditingConfig.Value is { } config)
        {
            _draft.Value = CloneConfig(config);
        }
    }

    void OnStoreEditingConfigChanged(NetworkConfig? config)
    {
        _ = SyncFromStoreAsync(config);
    }

    async Task SyncFromStoreAsync(NetworkConfig? config)
    {
        try
        {
            var current = _draft.Value;
            if (config is null)
            {
                if (current is not null)
                {
                    await Store.FlushSaveAsync();
                }

                _draft.Value = null;
                ClearNumberTexts();
                return;
            }

            if (current is not null &&
                string.Equals(current.InstanceName, config.InstanceName, StringComparison.Ordinal) &&
                ConfigsEqual(current, config))
            {
                return;
            }

            if (current is not null &&
                !string.Equals(current.InstanceName, config.InstanceName, StringComparison.Ordinal))
            {
                // Flush the old instance's debounced edits before swapping the draft.
                await Store.FlushSaveAsync();
                var latest = Store.EditingConfig.Value;
                if (latest is null)
                {
                    _draft.Value = null;
                    ClearNumberTexts();
                    return;
                }

                if (!string.Equals(latest.InstanceName, config.InstanceName, StringComparison.Ordinal))
                {
                    return;
                }

                config = latest;
                var afterFlush = _draft.Value;
                if (afterFlush is not null &&
                    string.Equals(afterFlush.InstanceName, config.InstanceName, StringComparison.Ordinal) &&
                    ConfigsEqual(afterFlush, config))
                {
                    return;
                }
            }

            _draft.Value = CloneConfig(config);
            ClearNumberTexts();
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
        }
    }

    static bool ConfigsEqual(NetworkConfig left, NetworkConfig right) =>
        string.Equals(
            ProtocolJson.ToElement(left).GetRawText(),
            ProtocolJson.ToElement(right).GetRawText(),
            StringComparison.Ordinal);

    protected override void OnUnmount()
    {
        _ = FlushOnUnmountAsync();
    }

    async Task FlushOnUnmountAsync()
    {
        try
        {
            await Store.FlushSaveAsync();
        }
        catch
        {
        }
    }

    Node BuildField(FormField field, NetworkConfig draft)
    {
        var label = Store.T(field.TitleKey);
        var disabled = IsDisabled(field.Key, draft);
        var key = field.Key;

        if (field.Type == FormFieldType.Switch)
        {
            return new FormItem
            {
                Key = field.Key,
                Label = label,
                Class = "editor-field",
                Children =
                [
                    new Switch
                    {
                        Checked = GetBool(draft, key),
                        Disabled = disabled,
                        CheckedChanged = value => UpdateDraft(c => SetBool(c, key, value)),
                    },
                ],
            };
        }

        if (field.Type == FormFieldType.StringList ||
            field.Type == FormFieldType.ServerList ||
            field.Type == FormFieldType.ProxyList ||
            field.Type == FormFieldType.DnsZoneList ||
            field.Type == FormFieldType.PortForwardList)
        {
            var count = CountItems(field, draft);
            return new FormItem
            {
                Key = field.Key,
                Label = label,
                Class = "editor-field",
                Children =
                [
                    new Div
                    {
                        Class = "field-list-row",
                        Children =
                        [
                            new Text(string.Format(Store.T("editor.itemCount"), count)) { Class = "field-list-summary" },
                            new Button
                            {
                                Variant = ButtonVariant.Secondary,
                                Size = ControlSize.Small,
                                Disabled = disabled,
                                OnClick = _ => OpenListEditor(field),
                                Children = [new Text(Store.T("common.edit"))],
                            },
                        ],
                    },
                ],
            };
        }

        if (field.Type == FormFieldType.Select)
        {
            var options = new List<SelectOption>();
            if (field.Options is not null)
            {
                foreach (var option in field.Options)
                {
                    options.Add(new SelectOption(option, option));
                }
            }

            return new FormItem
            {
                Key = field.Key,
                Label = label,
                Class = "editor-field",
                Children =
                [
                    new Select
                    {
                        Value = GetString(draft, key),
                        Options = options,
                        Disabled = disabled,
                        ValueChanged = value => UpdateDraft(c => SetString(c, key, value ?? "")),
                    },
                ],
            };
        }

        if (field.Type == FormFieldType.Password)
        {
            return new FormItem
            {
                Key = field.Key,
                Label = label,
                Class = "editor-field",
                Children =
                [
                    new PasswordField
                    {
                        Value = GetString(draft, key),
                        Disabled = disabled,
                        ValueChanged = value => UpdateDraft(c => SetString(c, key, value ?? "")),
                    },
                ],
            };
        }

        if (field.Type == FormFieldType.Number)
        {
            return new FormItem
            {
                Key = field.Key,
                Label = label,
                Class = "editor-field",
                Children =
                [
                    new Input
                    {
                        Value = GetRawNumberText(key, draft),
                        InputType = "number",
                        Disabled = disabled,
                        ValueChanged = value => OnNumberChanged(key, field, value ?? ""),
                        OnChange = e => CommitNumber(key, field, e.Value ?? ""),
                        OnSubmit = e => CommitNumber(key, field, e.Value ?? ""),
                    },
                ],
            };
        }

        if (field.Type == FormFieldType.TextArea)
        {
            return new FormItem
            {
                Key = field.Key,
                Label = label,
                Class = "editor-field",
                Children =
                [
                    new Textarea
                    {
                        Value = GetString(draft, key),
                        Rows = 3,
                        Disabled = disabled,
                        ValueChanged = value => UpdateDraft(c => SetString(c, key, value ?? "")),
                    },
                ],
            };
        }

        return new FormItem
        {
            Key = field.Key,
            Label = label,
            Class = "editor-field",
            Children =
            [
                new Input
                {
                    Value = GetString(draft, key),
                    Disabled = disabled,
                    ValueChanged = value => UpdateDraft(c => SetString(c, key, value ?? "")),
                },
            ],
        };
    }

    Node BuildActiveEditor()
    {
        var field = _activeField.Value;
        var draft = _draft.Value;
        if (field is null || draft is null)
        {
            return new Fragment();
        }

        var key = field.Key;
        if (field.Type == FormFieldType.StringList)
        {
            return new StringListEditor
            {
                Key = "editor-" + key,
                Store = Store,
                Items = GetStringList(draft, key),
                Placeholder = Store.T(field.TitleKey),
                OnChanged = items => ApplyStringList(key, items),
            };
        }

        if (field.Type == FormFieldType.ServerList)
        {
            return new ServerListEditor
            {
                Key = "editor-" + key,
                Store = Store,
                Items = (draft.Servers ?? new List<ServerPeer>()).Select(CloneServer).ToList(),
                OnChanged = items => ApplyServerList(items),
            };
        }

        if (field.Type == FormFieldType.ProxyList)
        {
            return new ProxyListEditor
            {
                Key = "editor-" + key,
                Store = Store,
                Items = (draft.ProxyNetworks ?? new List<ProxyNetwork>()).Select(CloneProxy).ToList(),
                OnChanged = items => ApplyProxyList(items),
            };
        }

        if (field.Type == FormFieldType.DnsZoneList)
        {
            return new DnsZoneListEditor
            {
                Key = "editor-" + key,
                Store = Store,
                Items = (draft.DnsZones ?? new List<DnsZone>()).Select(CloneDnsZone).ToList(),
                OnChanged = items => ApplyDnsZoneList(items),
            };
        }

        if (field.Type == FormFieldType.PortForwardList)
        {
            return new PortForwardListEditor
            {
                Key = "editor-" + key,
                Store = Store,
                Items = (draft.PortForwards ?? new List<PortForwardRule>()).Select(ClonePortForward).ToList(),
                OnChanged = items => ApplyPortForwardList(items),
            };
        }

        return new Fragment();
    }

    void OpenListEditor(FormField field)
    {
        _activeField.Value = field;
        _listOpen.Value = true;
    }

    void CloseListEditor()
    {
        _listOpen.Value = false;
        _activeField.Value = null;
    }

    void OnListOpenChanged(bool open)
    {
        _listOpen.Value = open;
        if (!open)
        {
            _activeField.Value = null;
        }
    }

    string GetRawNumberText(string key, NetworkConfig draft) =>
        _numberTexts.Value.TryGetValue(key, out var raw)
            ? raw
            : GetInt(draft, key).ToString(CultureInfo.InvariantCulture);

    void OnNumberChanged(string key, FormField field, string raw)
    {
        SetNumberText(key, raw);
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return;
        }

        if (field.From is { } from && parsed < from)
        {
            return;
        }

        if (field.To is { } to && parsed > to)
        {
            return;
        }

        if (_draft.Value is { } draft && GetInt(draft, key) == parsed)
        {
            return;
        }

        UpdateDraft(c => SetInt(c, key, parsed));
    }

    void CommitNumber(string key, FormField field, string raw)
    {
        if (_draft.Value is not { } current)
        {
            RemoveNumberText(key);
            return;
        }

        var currentValue = GetInt(current, key);
        var next = currentValue;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            next = parsed;
            if (field.From is { } from && next < from)
            {
                next = (int)Math.Ceiling(from);
            }

            if (field.To is { } to && next > to)
            {
                next = (int)Math.Floor(to);
            }
        }

        RemoveNumberText(key);
        if (next != currentValue)
        {
            UpdateDraft(c => SetInt(c, key, next));
        }
    }

    void SetNumberText(string key, string raw)
    {
        if (_numberTexts.Value.TryGetValue(key, out var existing) &&
            string.Equals(existing, raw, StringComparison.Ordinal))
        {
            return;
        }

        var next = new Dictionary<string, string>(_numberTexts.Value) { [key] = raw };
        _numberTexts.Value = next;
    }

    void RemoveNumberText(string key)
    {
        if (!_numberTexts.Value.ContainsKey(key))
        {
            return;
        }

        var next = new Dictionary<string, string>(_numberTexts.Value);
        next.Remove(key);
        _numberTexts.Value = next;
    }

    void ClearNumberTexts()
    {
        if (_numberTexts.Value.Count > 0)
        {
            _numberTexts.Value = new Dictionary<string, string>();
        }
    }

    void UpdateDraft(Action<NetworkConfig> mutate)
    {
        if (_draft.Value is not { } current)
        {
            return;
        }

        var next = CloneConfig(current);
        mutate(next);
        _draft.Value = next;
        _ = SaveDraftAsync(next);
    }

    async Task SaveDraftAsync(NetworkConfig snapshot)
    {
        if (!string.Equals(Store.SelectedInstance.Value, snapshot.InstanceName, StringComparison.Ordinal))
        {
            return;
        }

        if (Store.EditingConfig.Value is not { } editing ||
            !string.Equals(editing.InstanceName, snapshot.InstanceName, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await Store.SaveConfigAsync(snapshot, debounced: true);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
        }
    }

    bool IsDisabled(string key, NetworkConfig draft)
    {
        if (key == "ipv4")
        {
            return draft.Dhcp;
        }

        if (key == "dhcpV6Cidr")
        {
            return !draft.DhcpV6;
        }

        if (key == "foreignNetworkWhitelist")
        {
            return !draft.EnableForeignNetworkWhitelist;
        }

        if (key == "encryptionAlgorithm")
        {
            return !draft.EnableEncryption;
        }

        if (key == "localPrivateKey" || key == "credentialFile")
        {
            return !draft.SecureModeEnabled;
        }

        return false;
    }

    static int CountItems(FormField field, NetworkConfig draft) => field.Type switch
    {
        FormFieldType.ServerList => draft.Servers?.Count ?? 0,
        FormFieldType.ProxyList => draft.ProxyNetworks?.Count ?? 0,
        FormFieldType.DnsZoneList => draft.DnsZones?.Count ?? 0,
        FormFieldType.PortForwardList => draft.PortForwards?.Count ?? 0,
        FormFieldType.StringList => GetStringList(draft, field.Key).Count,
        _ => 0,
    };

    static IReadOnlyList<string> GetStringList(NetworkConfig draft, string key) => key switch
    {
        "listenAddresses" => draft.ListenAddresses ?? new List<string>(),
        "customRoutes" => draft.CustomRoutes ?? new List<string>(),
        "exitNodes" => draft.ExitNodes ?? new List<string>(),
        "foreignNetworkWhitelist" => draft.ForeignNetworkWhitelist ?? new List<string>(),
        "stunServers" => draft.StunServers ?? new List<string>(),
        "tcpStunServers" => draft.TcpStunServers ?? new List<string>(),
        "stunServersV6" => draft.StunServersV6 ?? new List<string>(),
        _ => Array.Empty<string>(),
    };

    void ApplyStringList(string key, IReadOnlyList<string> items)
    {
        var list = items.ToList();
        UpdateDraft(c =>
        {
            switch (key)
            {
                case "listenAddresses":
                    c.ListenAddresses = list;
                    break;
                case "customRoutes":
                    c.CustomRoutes = list;
                    break;
                case "exitNodes":
                    c.ExitNodes = list;
                    break;
                case "foreignNetworkWhitelist":
                    c.ForeignNetworkWhitelist = list;
                    break;
                case "stunServers":
                    c.StunServers = list;
                    break;
                case "tcpStunServers":
                    c.TcpStunServers = list;
                    break;
                case "stunServersV6":
                    c.StunServersV6 = list;
                    break;
            }
        });
    }

    void ApplyServerList(IReadOnlyList<ServerPeer> items)
    {
        var list = items.Select(CloneServer).ToList();
        UpdateDraft(c => c.Servers = list);
    }

    void ApplyProxyList(IReadOnlyList<ProxyNetwork> items)
    {
        var list = items.Select(CloneProxy).ToList();
        UpdateDraft(c => c.ProxyNetworks = list);
    }

    void ApplyDnsZoneList(IReadOnlyList<DnsZone> items)
    {
        var list = items.Select(CloneDnsZone).ToList();
        UpdateDraft(c => c.DnsZones = list);
    }

    void ApplyPortForwardList(IReadOnlyList<PortForwardRule> items)
    {
        var list = items.Select(ClonePortForward).ToList();
        UpdateDraft(c => c.PortForwards = list);
    }

    void OpenRename()
    {
        if (Store.Busy.Value)
        {
            return;
        }

        _renameOpen.Value = true;
    }

    void CancelRename()
    {
        _renameOpen.Value = false;
    }

    void ConfirmRename(string value)
    {
        _renameOpen.Value = false;
        _ = RenameAsync(value);
    }

    async Task RenameAsync(string value)
    {
        var name = _draft.Value?.InstanceName;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            Store.ErrorMessage.Value = Store.T("error.validation");
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            await Store.RenameConfigAsync(name, trimmed);
            if (Store.EditingConfig.Value is { } renamed)
            {
                _draft.Value = CloneConfig(renamed);
                ClearNumberTexts();
            }
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
        }
    }

    void OpenReset()
    {
        if (Store.Busy.Value)
        {
            return;
        }

        _resetOpen.Value = true;
    }

    void CancelReset()
    {
        _resetOpen.Value = false;
    }

    void ConfirmReset()
    {
        _resetOpen.Value = false;
        _ = ResetAsync();
    }

    async Task ResetAsync()
    {
        var name = _draft.Value?.InstanceName;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            await Store.ResetConfigAsync(name);
            if (Store.EditingConfig.Value is { } reset)
            {
                _draft.Value = CloneConfig(reset);
                ClearNumberTexts();
            }
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
        }
    }

    void Export()
    {
        _ = ExportAsync();
    }

    async Task ExportAsync()
    {
        if (Store.Busy.Value)
        {
            return;
        }

        var name = _draft.Value?.InstanceName;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            var options = new FilePickerOptions
            {
                Title = Store.T("editor.export"),
                SuggestedFileName = BuildSuggestedFileName(name),
            };
            var type = new FilePickerFileType("TOML");
            type.Patterns.Add("*.toml");
            options.FileTypes.Add(type);

            var result = await Platform.Files.PickSaveFileAsync(options);
            switch (result.Status)
            {
                case PickerStatus.Ok:
                    if (result.Value is { } file && !string.IsNullOrWhiteSpace(file.Path))
                    {
                        await Store.ExportConfigFileAsync(name, file.Path);
                    }

                    break;
                case PickerStatus.Unsupported:
                    Store.ErrorMessage.Value = Store.T("error.pickerUnsupported");
                    break;
                case PickerStatus.Failed:
                    Store.ErrorMessage.Value = result.Error?.Message ?? Store.T("error.pickerFailed");
                    break;
            }
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
        }
    }

    string BuildSuggestedFileName(string name)
    {
        var baseName = string.IsNullOrWhiteSpace(_draft.Value?.DisplayName) ? name : _draft.Value!.DisplayName.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = name;
        }

        return cleaned + ".toml";
    }

    static ServerPeer CloneServer(ServerPeer? source) => new()
    {
        Uri = source?.Uri ?? "",
        PublicKey = source?.PublicKey,
    };

    static ProxyNetwork CloneProxy(ProxyNetwork? source) => new()
    {
        Cidr = source?.Cidr ?? "",
        MappedCidr = source?.MappedCidr,
        Allow = source?.Allow?.ToList() ?? new List<string> { "tcp", "udp", "icmp" },
    };

    static DnsRecord CloneDnsRecord(DnsRecord? source) => new()
    {
        Name = source?.Name ?? "",
        Type = string.IsNullOrWhiteSpace(source?.Type) ? "A" : source!.Type,
        Ttl = source?.Ttl,
        Value = source?.Value ?? "",
    };

    static DnsZone CloneDnsZone(DnsZone? source) => new()
    {
        Origin = source?.Origin ?? "",
        Ttl = source?.Ttl,
        Records = source?.Records?.Select(CloneDnsRecord).ToList() ?? new List<DnsRecord>(),
    };

    static PortForwardRule ClonePortForward(PortForwardRule? source) => new()
    {
        BindAddr = source?.BindAddr ?? "",
        DstAddr = source?.DstAddr ?? "",
        Proto = string.Equals(source?.Proto, "udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp",
        Comment = source?.Comment,
    };

    static NetworkConfig CloneConfig(NetworkConfig source) =>
        ProtocolJson.FromElement<NetworkConfig>(ProtocolJson.ToElement(source))!;

    static bool GetBool(NetworkConfig c, string key) => key switch
    {
        "dhcp" => c.Dhcp,
        "latencyFirst" => c.LatencyFirst,
        "privateMode" => c.PrivateMode,
        "enableEncryption" => c.EnableEncryption,
        "noTun" => c.NoTun,
        "enableKcpProxy" => c.EnableKcpProxy,
        "disableKcpInput" => c.DisableKcpInput,
        "enableQuicProxy" => c.EnableQuicProxy,
        "disableQuicInput" => c.DisableQuicInput,
        "disableRelayKcp" => c.DisableRelayKcp,
        "disableRelayQuic" => c.DisableRelayQuic,
        "enableRelayForeignNetworkKcp" => c.EnableRelayForeignNetworkKcp,
        "enableRelayForeignNetworkQuic" => c.EnableRelayForeignNetworkQuic,
        "disableUdpHolePunching" => c.DisableUdpHolePunching,
        "disableTcpHolePunching" => c.DisableTcpHolePunching,
        "disableUpnp" => c.DisableUpnp,
        "needP2p" => c.NeedP2p,
        "lazyP2p" => c.LazyP2p,
        "p2pOnly" => c.P2pOnly,
        "disableP2p" => c.DisableP2p,
        "disableSymHolePunching" => c.DisableSymHolePunching,
        "relayAllPeerRpc" => c.RelayAllPeerRpc,
        "bindDevice" => c.BindDevice,
        "multiThread" => c.MultiThread,
        "useSmoltcp" => c.UseSmoltcp,
        "enableIpv6" => c.EnableIpv6,
        "enableExitNode" => c.EnableExitNode,
        "systemForwarding" => c.SystemForwarding,
        "acceptDns" => c.AcceptDns,
        "enableForeignNetworkWhitelist" => c.EnableForeignNetworkWhitelist,
        "secureModeEnabled" => c.SecureModeEnabled,
        "dhcpV6" => c.DhcpV6,
        "enableUdpFec" => c.EnableUdpFec,
        "enableUdpFecKcp" => c.EnableUdpFecKcp,
        "enableUdpFecQuic" => c.EnableUdpFecQuic,
        _ => false,
    };

    static void SetBool(NetworkConfig c, string key, bool value)
    {
        switch (key)
        {
            case "dhcp": c.Dhcp = value; break;
            case "latencyFirst": c.LatencyFirst = value; break;
            case "privateMode": c.PrivateMode = value; break;
            case "enableEncryption": c.EnableEncryption = value; break;
            case "noTun": c.NoTun = value; break;
            case "enableKcpProxy": c.EnableKcpProxy = value; break;
            case "disableKcpInput": c.DisableKcpInput = value; break;
            case "enableQuicProxy": c.EnableQuicProxy = value; break;
            case "disableQuicInput": c.DisableQuicInput = value; break;
            case "disableRelayKcp": c.DisableRelayKcp = value; break;
            case "disableRelayQuic": c.DisableRelayQuic = value; break;
            case "enableRelayForeignNetworkKcp": c.EnableRelayForeignNetworkKcp = value; break;
            case "enableRelayForeignNetworkQuic": c.EnableRelayForeignNetworkQuic = value; break;
            case "disableUdpHolePunching": c.DisableUdpHolePunching = value; break;
            case "disableTcpHolePunching": c.DisableTcpHolePunching = value; break;
            case "disableUpnp": c.DisableUpnp = value; break;
            case "needP2p": c.NeedP2p = value; break;
            case "lazyP2p": c.LazyP2p = value; break;
            case "p2pOnly": c.P2pOnly = value; break;
            case "disableP2p": c.DisableP2p = value; break;
            case "disableSymHolePunching": c.DisableSymHolePunching = value; break;
            case "relayAllPeerRpc": c.RelayAllPeerRpc = value; break;
            case "bindDevice": c.BindDevice = value; break;
            case "multiThread": c.MultiThread = value; break;
            case "useSmoltcp": c.UseSmoltcp = value; break;
            case "enableIpv6": c.EnableIpv6 = value; break;
            case "enableExitNode": c.EnableExitNode = value; break;
            case "systemForwarding": c.SystemForwarding = value; break;
            case "acceptDns": c.AcceptDns = value; break;
            case "enableForeignNetworkWhitelist": c.EnableForeignNetworkWhitelist = value; break;
            case "secureModeEnabled": c.SecureModeEnabled = value; break;
            case "dhcpV6": c.DhcpV6 = value; break;
            case "enableUdpFec": c.EnableUdpFec = value; break;
            case "enableUdpFecKcp": c.EnableUdpFecKcp = value; break;
            case "enableUdpFecQuic": c.EnableUdpFecQuic = value; break;
        }
    }

    static string GetString(NetworkConfig c, string key) => key switch
    {
        "displayName" => c.DisplayName ?? "",
        "hostname" => c.Hostname ?? "",
        "networkName" => c.NetworkName ?? "",
        "networkSecret" => c.NetworkSecret ?? "",
        "ipv4" => c.Ipv4 ?? "",
        "dhcpV6Cidr" => c.DhcpV6Cidr ?? "",
        "encryptionAlgorithm" => c.EncryptionAlgorithm ?? "",
        "dataCompressAlgo" => string.IsNullOrWhiteSpace(c.DataCompressAlgo) ? "None" : c.DataCompressAlgo,
        "dnsDomain" => c.DnsDomain ?? "",
        "devName" => c.DevName ?? "",
        "defaultProtocol" => c.DefaultProtocol ?? "",
        "localPrivateKey" => c.LocalPrivateKey ?? "",
        "credentialFile" => c.CredentialFile ?? "",
        _ => "",
    };

    static void SetString(NetworkConfig c, string key, string value)
    {
        switch (key)
        {
            case "displayName": c.DisplayName = value; break;
            case "hostname": c.Hostname = value; break;
            case "networkName": c.NetworkName = value; break;
            case "networkSecret": c.NetworkSecret = value; break;
            case "ipv4": c.Ipv4 = value; break;
            case "dhcpV6Cidr": c.DhcpV6Cidr = value; break;
            case "encryptionAlgorithm": c.EncryptionAlgorithm = value; break;
            case "dataCompressAlgo": c.DataCompressAlgo = string.IsNullOrWhiteSpace(value) ? "None" : value; break;
            case "dnsDomain": c.DnsDomain = value; break;
            case "devName": c.DevName = value; break;
            case "defaultProtocol": c.DefaultProtocol = value; break;
            case "localPrivateKey": c.LocalPrivateKey = value; break;
            case "credentialFile": c.CredentialFile = value; break;
        }
    }

    static int GetInt(NetworkConfig c, string key) => key switch
    {
        "mtu" => c.Mtu,
        _ => 0,
    };

    static void SetInt(NetworkConfig c, string key, int value)
    {
        if (key == "mtu")
        {
            c.Mtu = value;
        }
    }
}
