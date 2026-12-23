using AwA.Arc;
using AwAUI.UI;
using EasyTierDesktop.App.Components;
using EasyTierDesktop.App.Services;

namespace EasyTierDesktop.App;

public partial class App
{
    readonly AppStore _store;
    readonly IBackendClient _client;
    readonly bool _ownsClient;

    public App() : this(null, ownsClient: true)
    {
    }

    public App(IBackendClient? client, bool ownsClient = false)
    {
        _client = client ?? new BackendClient(BackendEndpoint.Default());
        _ownsClient = client is null || ownsClient;
        _store = new AppStore(_client, dispatch: Dispatch);
    }

    protected override void OnMount()
    {
        if (Root is not null)
        {
            ArcTheme.Attach(Root);
        }

        _ = InitializeStoreAsync();
    }

    protected override void OnUnmount()
    {
        _ = ShutdownAsync();
    }

    void DismissError() => _store.DismissError();

    void ConfirmStartBackend() => _ = _store.StartBackendAsync();

    void DismissStartBackendPrompt() => _store.DismissStartBackendPrompt();

    void Dispatch(Action action)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Post(action);
        }
    }

    async Task InitializeStoreAsync()
    {
        try
        {
            await _store.InitializeAsync();
        }
        catch (Exception ex)
        {
            _store.ErrorMessage.Value = string.IsNullOrWhiteSpace(ex.Message) ? _store.T("error.generic") : ex.Message;
        }
    }

    async Task ShutdownAsync()
    {
        try
        {
            await _store.DisposeAsync();
        }
        catch
        {
        }

        if (_ownsClient)
        {
            try
            {
                await _client.DisposeAsync();
            }
            catch
            {
            }
        }
    }
}
