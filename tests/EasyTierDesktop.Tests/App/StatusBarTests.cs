using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwA.Arc;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using EasyTierDesktop.App.Components;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Tests.Fakes;
using Xunit;

namespace EasyTierDesktop.Tests.App;

public class StatusBarTests
{
    private sealed partial class HostRoot : Component
    {
        public Func<Node>? Render { get; set; }

        protected override Node Build() => Render?.Invoke() ?? new Fragment();
    }

    private sealed class HeadlessHost : IDisposable
    {
        private TimeSpan _inputTime;

        public UIRoot Root { get; }

        public ManualUIClock Clock { get; }

        public HeadlessHost()
        {
            ArcControls.Register();
            ArcTheme.Register();
            ArcThemeManager.Apply(ArcThemeState.Default);

            var pipeline = new RenderPipeline(new TestTextEngine())
            {
                IncludeAppStyleSheets = true,
            };
            pipeline.SetViewport(new Size(900f, 600f), 1f);

            Clock = new ManualUIClock();
            Root = new UIRoot
            {
                Pipeline = pipeline,
                Clock = Clock,
            };
            ArcTheme.Attach(Root);
        }

        public void Mount(Func<Node> render)
        {
            Root.Mount(new HostRoot { Render = render });
            Frame();
        }

        public void Frame()
        {
            for (var i = 0; i < 20; i++)
            {
                Root.RunFrame();
                if (!Root.NeedsFrame)
                {
                    return;
                }
            }
        }

        public List<Element> FindAll(Func<Element, bool> predicate)
        {
            var result = new List<Element>();
            var stack = new Stack<Element>();
            stack.Push(Root.RootElement);
            while (stack.Count > 0)
            {
                var element = stack.Pop();
                if (predicate(element))
                {
                    result.Add(element);
                }

                for (var i = element.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(element.Children[i]);
                }
            }

            return result;
        }

        public void Click(Element element)
        {
            var center = element.GetBoundingClientRect().Center;
            DispatchPointer(RawPointerEventType.Move, center, PointerButtons.None, PointerButtons.None);
            DispatchPointer(RawPointerEventType.Down, center, PointerButtons.Left, PointerButtons.Left);
            DispatchPointer(RawPointerEventType.Up, center, PointerButtons.Left, PointerButtons.None);
            Frame();
        }

        public void PointerDown(Point point)
        {
            DispatchPointer(RawPointerEventType.Move, point, PointerButtons.None, PointerButtons.None);
            DispatchPointer(RawPointerEventType.Down, point, PointerButtons.Left, PointerButtons.Left);
            Frame();
        }

        public void PointerUp(Point point)
        {
            DispatchPointer(RawPointerEventType.Up, point, PointerButtons.Left, PointerButtons.None);
            Frame();
        }

        public void AdvanceClock(double milliseconds)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            if (Clock.Now > _inputTime)
            {
                _inputTime = Clock.Now;
            }

            Frame();
        }

        public void Dispose()
        {
            Root.Unmount();
        }

        private void DispatchPointer(
            RawPointerEventType type,
            Point point,
            PointerButtons changed,
            PointerButtons buttons)
        {
            _inputTime += TimeSpan.FromMilliseconds(16);
            Root.Input.DispatchPointer(new RawPointerEvent(
                type,
                PointerType.Mouse,
                1,
                point,
                changed,
                buttons,
                KeyModifiers.None,
                _inputTime));
        }
    }

    [Fact]
    public async Task ClickConnectedBackend_OpensDialog_AndHoldConfirmStopsBackend()
    {
        var fake = new FakeBackendClient();
        await using var store = new AppStore(fake);
        await store.InitializeAsync();
        Assert.Equal(ConnectionState.Connected, store.Connection.Value);

        using var host = new HeadlessHost();
        host.Mount(() => new StatusBar { Store = store });

        var trigger = Assert.Single(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("status-backend-trigger", StringComparison.Ordinal)));
        host.Click(trigger);
        Assert.Equal(0, fake.StopBackendCalls);

        var hold = Assert.Single(host.FindAll(element =>
            string.Equals(element.GetAttribute("data-slot"), "arc-hold-to-confirm", StringComparison.Ordinal)));
        var center = hold.GetBoundingClientRect().Center;
        host.PointerDown(center);
        for (var i = 0; i < 60; i++)
        {
            host.AdvanceClock(20);
        }

        host.PointerUp(center);
        for (var i = 0; i < 50 && fake.StopBackendCalls == 0; i++)
        {
            await Task.Delay(10);
            host.Frame();
        }

        host.Frame();
        Assert.Equal(1, fake.StopBackendCalls);
        Assert.Equal(ConnectionState.Disconnected, store.Connection.Value);
        Assert.Empty(host.FindAll(element =>
            string.Equals(element.GetAttribute("data-slot"), "arc-hold-to-confirm", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ClickDisconnectedBackend_AttemptsConnection()
    {
        var fake = new FakeBackendClient();
        await using var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.StopBackendAsync();
        Assert.Equal(ConnectionState.Disconnected, store.Connection.Value);
        Assert.Equal(1, fake.EnsureConnectedCalls);

        using var host = new HeadlessHost();
        host.Mount(() => new StatusBar { Store = store });

        var trigger = Assert.Single(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("status-backend-trigger", StringComparison.Ordinal)));
        host.Click(trigger);

        for (var i = 0; i < 100 && store.Connection.Value != ConnectionState.Connected; i++)
        {
            await Task.Delay(10);
            host.Frame();
        }

        host.Frame();
        Assert.Equal(2, fake.EnsureConnectedCalls);
        Assert.Equal(ConnectionState.Connected, store.Connection.Value);
        Assert.NotNull(store.SystemInfo.Value);
        Assert.Empty(host.FindAll(element =>
            string.Equals(element.GetAttribute("data-slot"), "arc-hold-to-confirm", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ClickDisconnectedBackend_ConnectionFailure_ShowsStartBackendPrompt()
    {
        var fake = new FakeBackendClient();
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMinutes(1));
        await store.InitializeAsync();
        await store.StopBackendAsync();
        fake.EnsureConnectedException = new DomainException(ErrorCodes.IoError, "backend unavailable");

        using var host = new HeadlessHost();
        host.Mount(() => new StatusBar { Store = store });
        var trigger = Assert.Single(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("status-backend-trigger", StringComparison.Ordinal)));
        host.Click(trigger);

        for (var i = 0; i < 100 && !store.ShowStartBackendPrompt.Value; i++)
        {
            await Task.Delay(10);
            host.Frame();
        }

        Assert.True(store.ShowStartBackendPrompt.Value);
        Assert.Equal(ConnectionState.Error, store.Connection.Value);
        Assert.Equal(0, fake.StartBackendAndConnectCalls);
    }
}
