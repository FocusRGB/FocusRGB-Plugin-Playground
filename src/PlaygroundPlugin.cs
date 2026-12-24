using FocusRgb.Contracts;
using FocusRgb.PluginSdk;

namespace FocusRgb.Plugin.Playground
{
    internal sealed class PlaygroundPlugin(string directory) : IFocusRgbPlugin, IAsyncDisposable
    {
        private readonly PreviewStore _store = new();
        private PreviewServer? _server;

        public static async Task Main()
        {
            await using var plugin = new PlaygroundPlugin(Environment.GetEnvironmentVariable("FOCUSRGB_PLUGIN_DATA_DIRECTORY")
                ?? throw new InvalidOperationException("Missing plugin data directory."));
            await PluginServer.RunAsync(plugin, Console.In, Console.Out, Console.Error);
        }

        public async Task<InitializeResult> InitializeAsync(InitializeParameters parameters, CancellationToken cancellationToken)
        {
            if (_server == null)
            {
                var server = new PreviewServer(_store, new LayoutStore(directory));
                try
                {
                    Settings.Start(directory, await server.StartAsync(cancellationToken));
                    _server = server;
                }
                catch
                {
                    await server.DisposeAsync();
                    throw;
                }
            }
            return new InitializeResult
            {
                PluginId = "playground", PluginVersion = "0.1.0", ContractVersion = "1.8",
                Capabilities = [new() { Id = PreviewCapabilities.Devices, Support = "supported" }]
            };
        }

        public Task OnPreviewInventoryAsync(IReadOnlyList<PreviewDriver> drivers, CancellationToken cancellationToken)
        {
            _store.Replace(drivers);
            return Task.CompletedTask;
        }

        public Task OnPreviewFrameAsync(DriverFrameDevice frame, CancellationToken cancellationToken)
        {
            _store.Write(frame);
            return Task.CompletedTask;
        }

        public Task<PluginStatusResult> GetStatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PluginStatusResult { Availability = "available" });

        public Task<PluginCatalogResult> ListCatalogAsync(CatalogListParameters parameters,
            CancellationToken cancellationToken) => Task.FromResult(new PluginCatalogResult { Support = "unsupported" });

        public Task<BindingApplyResult> ApplyBindingAsync(BindingApplyParameters parameters,
            CancellationToken cancellationToken) => Task.FromResult(new BindingApplyResult { Outcome = "unsupported" });

        public Task<BindingReleaseResult> ReleaseBindingAsync(BindingReleaseParameters parameters,
            CancellationToken cancellationToken) => Task.FromResult(new BindingReleaseResult { Outcome = "nothing-to-release" });

        public Task ShutdownAsync(CancellationToken cancellationToken) => DisposeAsync().AsTask();

        public async ValueTask DisposeAsync()
        {
            if (_server != null)
            {
                await _server.DisposeAsync();
                _server = null;
                _store.Replace([]);
            }
        }
    }
}
