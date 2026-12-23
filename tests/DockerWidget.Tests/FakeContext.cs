using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWigi.Sdk;

namespace DockerWidget.Tests;

/// <summary>Contexto mínimo de instância: configurações em memória e contagem de pedidos de quadro.</summary>
internal sealed class FakeContext(WidgetSize size) : IWidgetContext
{
    private int _renders;

    public Guid InstanceId { get; } = Guid.NewGuid();
    public IWidgetHost Host { get; } = new FakeHost();
    public WidgetSize Size { get; } = size;
    public PixelSize PixelSize => IsFullscreen ? WidgetGrid.Screen : Frame.ContentSize(Size.CellSpan);
    public TileFrame Frame { get; set; } = TileFrame.Default;
    public bool IsFullscreen { get; private set; }
    public bool AllowFullscreen { get; set; } = true;
    public IWidgetInstance? Instance { get; set; }
    public bool IsAsleep => false;
    public WidgetTheme Theme { get; } = new();
    public IWidgetSettings Settings { get; } = new MemorySettings();
    public IWidgetFiles Files => throw new NotSupportedException();
    public IWidgetActions Actions => throw new NotSupportedException();
    public ILogger Logger => NullLogger.Instance;
    public CancellationToken Stopping => CancellationToken.None;
    public int PluginSettingsOpened { get; private set; }

    public int Renders => Volatile.Read(ref _renders);

    public ValueTask PresentAsync(WidgetFrame frame, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public void RequestRender() => Interlocked.Increment(ref _renders);

    public ValueTask<bool> OpenPluginSettingsAsync(CancellationToken cancellationToken = default)
    {
        PluginSettingsOpened++;
        return ValueTask.FromResult(true);
    }

    public async ValueTask<bool> RequestFullscreenAsync(bool fullscreen, CancellationToken cancellationToken = default)
    {
        if (!AllowFullscreen)
            return false;
        if (IsFullscreen != fullscreen)
        {
            IsFullscreen = fullscreen;
            if (Instance is not null)
                await Instance.OnFullscreenChangedAsync(fullscreen, cancellationToken);
        }
        return true;
    }

    private sealed class FakeHost : IWidgetHost
    {
        public string ResourceDirectory => AppContext.BaseDirectory;
        public ILoggerFactory LoggerFactory => NullLoggerFactory.Instance;
        public TimeProvider Time => TimeProvider.System;
        public WidgetTheme Theme { get; } = new();
    }

    private sealed class MemorySettings : IWidgetSettings
    {
        private readonly ConcurrentDictionary<string, string> _values = new();

        public ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_values.TryGetValue(key, out var v) ? v : null);

        public ValueTask SetAsync(string key, string value, bool cloneable = true, CancellationToken cancellationToken = default)
        {
            _values[key] = value;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> RemoveAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_values.TryRemove(key, out _));

        public ValueTask<IReadOnlyCollection<string>> GetKeysAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyCollection<string>>(_values.Keys.ToList());
    }
}
