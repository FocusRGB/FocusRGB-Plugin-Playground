using FocusRgb.Contracts;
using FocusRgb.PluginSdk;

namespace FocusRgb.Plugin.WebPreview
{
    internal sealed class WebPreviewDriver(string directory) : IFocusRgbPlugin, IAsyncDisposable
    {
        private readonly ComponentStore _store = new(directory);
        private PreviewServer? _server;
        private IPluginHost? _host;

        public static async Task Main()
        {
            await using var driver = new WebPreviewDriver(Environment.GetEnvironmentVariable("FOCUSRGB_PLUGIN_DATA_DIRECTORY")
                ?? throw new InvalidOperationException("Missing plugin data directory."));
            await PluginServer.RunAsync(driver, Console.In, Console.Out, Console.Error);
        }

        public void Connect(IPluginHost host) => _host = host;

        public async Task<InitializeResult> InitializeAsync(InitializeParameters parameters, CancellationToken cancellationToken)
        {
            if (_server == null)
            {
                var server = new PreviewServer(_store, _host!);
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
                PluginId = "web-preview", PluginVersion = "0.1.0", ContractVersion = "1.6",
                Capabilities =
                [
                    new() { Id = DriverCapabilities.Devices, Support = "supported" },
                    new() { Id = DriverCapabilities.Frames, Support = "supported" },
                    new() { Id = DriverCapabilities.Status, Support = "supported" }
                ]
            };
        }

        public Task<DriverDevicesListResult> ListDriverDevicesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_store.Inventory);

        public Task<DriverFrameResult> WriteDriverFrameAsync(DriverFrameParameters parameters,
            CancellationToken cancellationToken) => Task.FromResult(new DriverFrameResult
            {
                Outcomes = parameters.Devices.Select(device => new DriverFrameOutcome
                {
                    DeviceId = device.DeviceId, Outcome = _store.Write(device) ? "accepted" : "rejected"
                }).ToArray()
            });

        public Task<DriverReleaseResult> ReleaseDriverAsync(DriverReleaseParameters parameters,
            CancellationToken cancellationToken) => Task.FromResult(new DriverReleaseResult
            {
                Outcomes = parameters.DeviceIds.Select(id => new DriverReleaseOutcome
                {
                    DeviceId = id, Outcome = _store.Release(id) ? "released" : "nothing-to-release"
                }).ToArray()
            });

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
            }
        }
    }
}
