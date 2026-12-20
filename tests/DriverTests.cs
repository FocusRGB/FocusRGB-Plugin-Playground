using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FocusRgb.Plugin.Playground.Tests
{
    public sealed class DriverTests : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("preview-").FullName;
        private readonly Component _item = new(Guid.NewGuid(), "strip", "Desk", 2, "horizontal", 4, 8, 320, 100);
        private readonly HttpClient _client = new();
        private readonly Process _process = new();
        private readonly CancellationToken _token = TestContext.Current.CancellationToken;
        private int _id;

        [Fact]
        public void Manifest_DeclaresOnlyOutputRole_WhenBuilt()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "focusrgb-plugin.json");
            var manifest = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
            Assert.Equal("output", Assert.Single(manifest.GetProperty("roles").EnumerateArray()).GetString());
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("{}", false)]
        [InlineData("""{"autoOpenBrowser":false}""", false)]
        [InlineData("""{"autoOpenBrowser":true}""", true)]
        public void ShouldOpenBrowser_RequiresOptIn_WhenReadingSettings(string? settings, bool expected)
        {
            if (settings != null)
            {
                File.WriteAllText(Path.Combine(_directory, "settings.json"), settings);
            }
            Assert.Equal(expected, Settings.ShouldOpenBrowser(_directory));
        }

        private async Task<JsonElement> ReadAsync()
        {
            var line = await _process.StandardOutput.ReadLineAsync(_token).AsTask().WaitAsync(TimeSpan.FromSeconds(6), _token);
            return JsonSerializer.Deserialize<JsonElement>(line!);
        }

        private async Task<JsonElement> CallAsync(string method, object parameters)
        {
            var request = new { jsonrpc = "2.0", id = ++_id, method, @params = parameters };
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));
            var response = await ReadAsync();
            Assert.Equal(_id, response.GetProperty("id").GetInt32());
            return response;
        }

        private async Task StartAsync()
        {
            _process.StartInfo = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { typeof(PlaygroundDriver).Assembly.Location },
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                Environment =
                {
                    ["FOCUSRGB_PLUGIN_DATA_DIRECTORY"] = _directory,
                    ["Kestrel__Endpoints__Extra__Url"] = "invalid-inherited-endpoint"
                }
            };
            _process.Start();
            var response = await CallAsync("initialize", new { contractVersion = "1.6", host = new { name = "Test", version = "1.0.0" } });
            Assert.Equal("playground", response.GetProperty("result").GetProperty("pluginId").GetString());
            var defaults = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(_directory, "defaults.json")));
            _client.BaseAddress = new Uri(defaults.GetProperty("previewUrl").GetString()!);
            Assert.Equal("127.0.0.1", _client.BaseAddress.Host);
        }

        private async Task<JsonElement> DevicesAsync() =>
            (await CallAsync("driver/devices/list", new { })).GetProperty("result").GetProperty("devices");

        private Task<HttpResponseMessage> EditAsync(int revision, params Component[] items) =>
            _client.PutAsJsonAsync("layout", new Layout(revision, items), _token);

        [Fact]
        public async Task Edit_PersistsIdentityAndNotifiesOnlyInventoryChanges_WhenModified()
        {
            await StartAsync();
            Assert.Equal(0, (await DevicesAsync()).GetArrayLength());
            Assert.Equal(HttpStatusCode.NoContent, (await EditAsync(0, _item)).StatusCode);
            Assert.Equal("driver/statusChanged", (await ReadAsync()).GetProperty("method").GetString());
            var device = (await DevicesAsync())[0];
            Assert.Equal(_item.Key, device.GetProperty("deviceId").GetString());
            Assert.Equal("virtual:playground-" + _item.Key, device.GetProperty("physicalId").GetString());
            var moved = _item with { X = 100, Width = 480 };
            Assert.True((await EditAsync(1, moved)).IsSuccessStatusCode);
            Assert.Equal(device.GetRawText(), (await DevicesAsync())[0].GetRawText());
            Assert.Equal(moved, Assert.Single(new ComponentStore(_directory).Snapshot().Layout.Items));
            Assert.True((await EditAsync(2, moved with { Count = 5 })).IsSuccessStatusCode);
            Assert.Equal("driver/statusChanged", (await ReadAsync()).GetProperty("method").GetString());
            Assert.Equal(5, (await DevicesAsync())[0].GetProperty("zones")[0].GetProperty("ledCount").GetInt32());
            Assert.True((await EditAsync(3)).IsSuccessStatusCode);
            Assert.Equal("driver/statusChanged", (await ReadAsync()).GetProperty("method").GetString());
            Assert.Equal(0, (await DevicesAsync()).GetArrayLength());
        }

        [Fact]
        public async Task Edit_RejectsStaleWrite_WhenTwoTabsRace()
        {
            await StartAsync();
            var results = await Task.WhenAll(EditAsync(0, _item), EditAsync(0, _item with { Name = "Other" }));
            Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Contains(results, r => r.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(new ComponentStore(_directory).Inventory.Devices);
        }

        [Fact]
        public async Task Server_DeniesPageAssetsEventsAndEdits_WhenTokenIsWrong()
        {
            await StartAsync();
            foreach (var path in new[] { "/", "/wrong/", "/wrong/events", "/wrong/preview.js", "/wrong/preview.css" })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(path, _token)).StatusCode);
            }
            var result = await _client.PutAsJsonAsync("/wrong/layout", new Layout(0, [_item]), _token);
            Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
            Assert.Equal(0, (await DevicesAsync()).GetArrayLength());
        }

        private Task<JsonElement> FrameAsync(int sequence, string rgb, string? deviceId = null) => CallAsync("driver/frame", new
        {
            sequence, devices = new[] { new { deviceId = deviceId ?? _item.Key, zones = new[] { new { zoneId = "main", rgb } } } }
        });

        private static string Outcome(JsonElement response) =>
            response.GetProperty("result").GetProperty("outcomes")[0].GetProperty("outcome").GetString()!;

        [Fact]
        public async Task Preview_SynchronizesLayoutAndPixels_WhenTwoTabsWatchTheOutputPlugin()
        {
            await StartAsync();
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge" });
            await using var context = await browser.NewContextAsync();
            context.SetDefaultTimeout(5000);
            var pages = new[] { await context.NewPageAsync(), await context.NewPageAsync() };
            foreach (var page in pages)
            {
                await page.GotoAsync(_client.BaseAddress!.AbsoluteUri);
                await Expect(page).ToHaveTitleAsync("Playground | FocusRGB");
                await Expect(page.Locator("h1")).ToHaveTextAsync("Playground");
                await Expect(page.Locator("#connection")).ToHaveTextAsync("Connected");
            }

            var editor = pages[0];
            await editor.Locator("#add").ClickAsync();
            await editor.Locator("#type").SelectOptionAsync("strip");
            await editor.Locator("#count").FillAsync("2");
            await editor.GetByText("Save").ClickAsync();
            Assert.Equal("driver/statusChanged", (await ReadAsync()).GetProperty("method").GetString());
            foreach (var page in pages)
            {
                await Expect(page.Locator("canvas")).ToBeVisibleAsync();
            }
            foreach (var (handle, property) in new[] { (".handle", "left"), (".grip", "width") })
            {
                var revision = await editor.EvaluateAsync<int>("layout.revision");
                var box = await editor.Locator(handle).BoundingBoxAsync();
                Assert.NotNull(box);
                var before = await editor.Locator("article").EvaluateAsync<int>("(el, prop) => parseInt(el.style[prop])", property);
                await editor.Mouse.MoveAsync(box.X + 6, box.Y + 6);
                await editor.Mouse.DownAsync();
                await editor.Mouse.MoveAsync(box.X + 46, box.Y + 16);
                await editor.Mouse.UpAsync();
                // The optimistic drag style can match before the server update replaces the handles.
                await editor.WaitForFunctionAsync("previous => layout.revision > previous", revision);
                foreach (var page in pages)
                {
                    await Expect(page.Locator("article")).ToHaveCSSAsync(property, $"{before + 40}px");
                }
            }

            Task CheckPixelsAsync(int[][] colors, int timeout) => Task.WhenAll(pages.Select(page =>
                page.WaitForFunctionAsync("""
                    colors => {
                        const canvas = document.querySelector("canvas");
                        const ctx = canvas.getContext("2d");
                        return colors.every((rgb, i) => {
                            const x = canvas.width * (.25 + i / 2);
                            const pixel = ctx.getImageData(x, canvas.height / 2, 1, 1).data;
                            return rgb.every((value, j) => pixel[j] === value);
                        });
                    }
                    """, colors, new() { Timeout = timeout })));

            var key = Assert.Single((await DevicesAsync()).EnumerateArray()).GetProperty("deviceId").GetString()!;
            async Task SendFrameAsync(int sequence)
            {
                Assert.Equal("accepted", Outcome(await FrameAsync(sequence, "/wAAAP8A", key)));
                await CheckPixelsAsync([[255, 0, 0], [0, 255, 0]], 4000);
            }

            int[][] off = [[38, 43, 55], [38, 43, 55]];
            await SendFrameAsync(1);
            Assert.Equal("released", Outcome(await CallAsync("driver/release", new { deviceIds = new[] { key } })));
            await CheckPixelsAsync(off, 1200);

            var idle = Stopwatch.StartNew();
            await SendFrameAsync(2);
            await CheckPixelsAsync(off, 4000);
            Assert.InRange(idle.ElapsedMilliseconds, 1700, 4000);

            await SendFrameAsync(3);
            _process.StandardInput.Close();
            await _process.WaitForExitAsync(_token).WaitAsync(TimeSpan.FromSeconds(5), _token);
            Assert.Equal(0, _process.ExitCode);
            await CheckPixelsAsync(off, 1200);
            foreach (var page in pages)
            {
                await Expect(page.Locator("#connection")).ToHaveTextAsync("Disconnected");
            }
        }

        [Fact]
        public async Task Frame_RejectsMalformedStaleOrResizedTargets_WhenInventoryChanges()
        {
            new ComponentStore(_directory).Edit(new(0, [_item]));
            await StartAsync();
            await DevicesAsync();
            Assert.Equal(-32602, (await FrameAsync(1, "!!!!")).GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal("rejected", Outcome(await FrameAsync(1, "AAAA")));
            Assert.Equal("accepted", Outcome(await FrameAsync(2, "/wAAAP8A")));
            Assert.Equal(-32602, (await FrameAsync(2, "AAAAAAAA")).GetProperty("error").GetProperty("code").GetInt32());
            var ids = new { deviceIds = new[] { _item.Key } };
            Assert.Equal("released", Outcome(await CallAsync("driver/release", ids)));
            Assert.Equal("nothing-to-release", Outcome(await CallAsync("driver/release", ids)));
            Assert.True((await EditAsync(0, _item with { Count = 1 })).IsSuccessStatusCode);
            await ReadAsync();
            Assert.Equal("rejected", Outcome(await FrameAsync(3, "AAAAAAAA")));
        }

        [Fact]
        public async Task Stream_ClearsLatestFrame_WhenHostGoesIdle()
        {
            new ComponentStore(_directory).Edit(new(0, [_item]));
            await StartAsync();
            await DevicesAsync();
            Assert.Equal("accepted", Outcome(await FrameAsync(1, "/wAAAP8A")));
            using var stream = new StreamReader(await _client.GetStreamAsync("events", _token));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_token);
            timeout.CancelAfter(5000);
            async Task<JsonElement> NextAsync()
            {
                var line = await stream.ReadLineAsync(timeout.Token);
                await stream.ReadLineAsync(timeout.Token);
                return JsonSerializer.Deserialize<JsonElement>(line![6..]).GetProperty("frames");
            }
            Assert.Equal("/wAAAP8A", (await NextAsync()).GetProperty(_item.Key).GetProperty("rgb").GetString());
            while ((await NextAsync()).TryGetProperty(_item.Key, out _))
            {
                // Heartbeats must not extend the frame lifetime.
            }
        }

        [Fact]
        public void Release_InvalidatesPendingSnapshot_WhenTabIsSlow()
        {
            var store = new ComponentStore(_directory);
            store.Edit(new(0, [_item]));
            Assert.True(store.Write(new()
            {
                DeviceId = _item.Key, Zones = [new() { ZoneId = "main", Rgb = "/wAAAP8A" }]
            }));
            var pending = store.Snapshot();
            Assert.Single(pending.Frames);
            Assert.True(store.Release(_item.Key));
            Assert.False(store.IsCurrent(pending.Generation));
            Assert.Empty(store.Snapshot().Frames);
        }

        [Fact]
        public void Inventory_AcceptsBoundariesAndRejectsInvalidEdits_WhenLimitsReached()
        {
            var store = new ComponentStore(_directory);
            var items = Enumerable.Range(0, 64).Select(i => _item with { Id = Guid.NewGuid(), Count = 64 }).ToArray();
            store.Edit(new(0, items));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [.. items, _item])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item, _item with { Id = Guid.NewGuid(), Count = 4095 }])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item, _item])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item with { Shape = "bad" }])));
            Assert.Equal(64, new ComponentStore(_directory).Inventory.Devices.Count);
            foreach (var (type, preset) in Components.Types)
            {
                var device = Assert.Single(Components.Inventory([_item with
                {
                    Type = type, Shape = preset.Shape, Count = preset.Count
                }]).Devices);
                var zone = Assert.Single(device.Zones);
                Assert.Equal(preset.Count, zone.Leds!.Select(l => l.Id).Distinct().Count());
                Assert.All(zone.Leds!, led =>
                {
                    Assert.InRange(led.X, 0, 1);
                    Assert.InRange(led.Y, 0, 1);
                });
            }
        }

        public void Dispose()
        {
            _client.Dispose();
            if (_process.StartInfo.FileName.Length > 0 && !_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit();
            }
            _process.Dispose();
            Directory.Delete(_directory, true);
        }
    }
}
