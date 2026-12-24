using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FocusRgb.Contracts;
using Microsoft.Playwright;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace FocusRgb.Plugin.Playground.Tests
{
    public sealed class PluginTests : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("preview-").FullName;
        private readonly Placement _item = new("demo/desk", 4, 8, 320, 100);
        private readonly HttpClient _client = new();
        private readonly Process _process = new();
        private readonly CancellationToken _token = TestContext.Current.CancellationToken;
        private int _id;

        [Fact]
        public void Manifest_DeclaresOnlyOutputRole_WhenBuilt()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "focusrgb-plugin.json");
            var manifest = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
            Assert.Equal("Playground", manifest.GetProperty("displayName").GetString());
            Assert.Equal("1.8", manifest.GetProperty("contractVersion").GetString());
            Assert.Equal("output", Assert.Single(manifest.GetProperty("roles").EnumerateArray()).GetString());
        }

        [Fact]
        public void SettingsSchema_GroupsLivePreviewAndStartup_WhenBuilt()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "focusrgb-settings.schema.json");
            var schema = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
            Assert.Equal(1, schema.GetProperty("schemaVersion").GetInt32());

            var fields = schema.GetProperty("fields");
            Assert.Equal(2, fields.GetArrayLength());
            Assert.Equal("autoOpenBrowser", fields[0].GetProperty("id").GetString());
            Assert.Equal("boolean", fields[0].GetProperty("type").GetString());
            Assert.False(fields[0].GetProperty("default").GetBoolean());
            Assert.Equal("previewUrl", fields[1].GetProperty("id").GetString());
            Assert.Equal("Live preview", fields[1].GetProperty("displayName").GetString());
            Assert.Equal("string", fields[1].GetProperty("type").GetString());
            Assert.Equal("", fields[1].GetProperty("default").GetString());
            Assert.True(fields[1].GetProperty("readOnly").GetBoolean());
            Assert.Equal("loopback-url", fields[1].GetProperty("format").GetString());

            var layout = schema.GetProperty("layout");
            Assert.Equal(2, layout.GetArrayLength());
            Assert.All(layout.EnumerateArray(), section => Assert.Equal("section", section.GetProperty("type").GetString()));
            Assert.Equal("Preview", layout[0].GetProperty("title").GetString());
            var preview = layout[0].GetProperty("items");
            Assert.Equal(2, preview.GetArrayLength());
            Assert.Equal("info", preview[0].GetProperty("type").GetString());
            Assert.Equal("The preview is private to this computer and changes each session.", preview[0].GetProperty("text").GetString());
            Assert.Equal("field", preview[1].GetProperty("type").GetString());
            Assert.Equal("previewUrl", preview[1].GetProperty("id").GetString());

            Assert.Equal("Startup", layout[1].GetProperty("title").GetString());
            var startup = Assert.Single(layout[1].GetProperty("items").EnumerateArray());
            Assert.Equal("field", startup.GetProperty("type").GetString());
            Assert.Equal("autoOpenBrowser", startup.GetProperty("id").GetString());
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
                ArgumentList = { typeof(PlaygroundPlugin).Assembly.Location },
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                Environment =
                {
                    ["FOCUSRGB_PLUGIN_DATA_DIRECTORY"] = _directory,
                    ["Kestrel__Endpoints__Extra__Url"] = "invalid-inherited-endpoint"
                }
            };
            _process.Start();
            var response = await CallAsync("initialize", new { contractVersion = "1.8", host = new { name = "Test", version = "1.0.0" } });
            Assert.Equal("playground", response.GetProperty("result").GetProperty("pluginId").GetString());
            var result = response.GetProperty("result");
            Assert.Equal("1.8", result.GetProperty("contractVersion").GetString());
            var capability = Assert.Single(result.GetProperty("capabilities").EnumerateArray());
            Assert.Equal("preview.devices", capability.GetProperty("id").GetString());
            Assert.Equal("supported", capability.GetProperty("support").GetString());
            var defaults = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(_directory, "defaults.json")));
            _client.BaseAddress = new Uri(defaults.GetProperty("previewUrl").GetString()!);
            Assert.Equal("127.0.0.1", _client.BaseAddress.Host);
        }

        private static readonly PreviewDriver[] Drivers =
        [
            new("demo", "Demo", "running", [
                new("demo/desk", "Desk", true, [
                    new() { ZoneId = "strip", LedCount = 2 },
                    new() { ZoneId = "keys", LedCount = 1, Leds = [new("key", 0, 1)] }
                ]),
                new("demo/wide", "Wide", true, [
                    new() { ZoneId = "wide", LedCount = 2, Leds = [new("a", 0, 0), new("b", 1, 0.35)] }
                ]),
                new("demo/spare", "Spare", false, [new() { ZoneId = "main", LedCount = 1 }])
            ]),
            new("sleep", "Sleep", "disabled", []),
            new("missing", "Missing", "unavailable", []),
            new("pending", "Pending", "blocked", [])
        ];

        private Task NotifyAsync(string method, object parameters) =>
            _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters },
                JsonSerializerOptions.Web));

        private Task InventoryAsync(PreviewDriver[] drivers)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(drivers, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });
            return NotifyAsync("preview/inventory", new { index = 0, last = true, data = Convert.ToBase64String(bytes) });
        }

        private static DriverFrameZone Strip(string rgb = "/wAAAP8A") => new() { ZoneId = "strip", Rgb = rgb };
        private static DriverFrameZone Keys => new() { ZoneId = "keys", Rgb = "AAD/" };

        private DriverFrameDevice Frame(params DriverFrameZone[] zones) =>
            new() { DeviceId = _item.DeviceId, Zones = zones };

        private Task<HttpResponseMessage> EditAsync(int revision, params Placement[] items) =>
            _client.PutAsJsonAsync("layout", new Layout(revision, items), _token);

        [Fact]
        public async Task Edit_PreservesLegacyComponents_WhenSavingLayout()
        {
            var legacy = Path.Combine(_directory, "components.json");
            File.WriteAllText(legacy, "ignored");
            await StartAsync();
            Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(0, _item with { Width = 109 })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await EditAsync(0, _item)).StatusCode);
            Assert.Equal(_item, Assert.Single(new LayoutStore(_directory).Current.Items));
            Assert.Equal("ignored", File.ReadAllText(legacy));
        }

        [Fact]
        public async Task Edit_DefaultsToDots_WhenModeIsOmittedFromFileOrRequest()
        {
            var legacy = new { _item.DeviceId, _item.X, _item.Y, _item.Width, _item.Height };
            File.WriteAllText(Path.Combine(_directory, "layout.json"), JsonSerializer.Serialize(new[] { legacy }, JsonSerializerOptions.Web));
            Placement Saved() => Assert.Single(new LayoutStore(_directory).Current.Items);
            Assert.Equal(_item, Saved());
            await StartAsync();
            var glow = _item with { Mode = "glow" };
            Assert.Equal(HttpStatusCode.NoContent, (await EditAsync(0, glow)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await EditAsync(0, _item)).StatusCode);
            Assert.Equal(glow, Saved());
            var response = await _client.PutAsJsonAsync("layout", new { revision = 1, items = new[] { legacy } }, _token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(_item, Saved());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Glow")]
        [InlineData("unknown")]
        public async Task Edit_RejectsFileAndRequest_WhenModeIsInvalid(string? mode)
        {
            await StartAsync();
            var invalid = _item with { Mode = mode! };
            Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(0, invalid)).StatusCode);
            var path = Path.Combine(_directory, "layout.json");
            Assert.False(File.Exists(path));
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { invalid }, JsonSerializerOptions.Web));
            Assert.Throws<JsonException>(() => new LayoutStore(_directory));
        }

        [Fact]
        public async Task Edit_RejectsStaleWrite_WhenTwoTabsRace()
        {
            await StartAsync();
            var results = await Task.WhenAll(EditAsync(0, _item), EditAsync(0, _item with { X = 120 }));
            Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Contains(results, r => r.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(new LayoutStore(_directory).Current.Items);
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
            Assert.False(File.Exists(Path.Combine(_directory, "layout.json")));
            foreach (var path in new[] { "", "preview.js", "preview.css" })
            {
                using var asset = await _client.GetAsync(path, _token);
                Assert.True(asset.IsSuccessStatusCode);
                Assert.True(asset.Headers.CacheControl!.NoStore);
                Assert.Equal("no-referrer", asset.Headers.GetValues("Referrer-Policy").Single());
                Assert.Contains("frame-ancestors 'none'", asset.Headers.GetValues("Content-Security-Policy").Single());
            }
        }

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
            await InventoryAsync(Drivers);
            foreach (var page in pages)
            {
                await Expect(page.Locator("#drivers span")).ToHaveTextAsync(
                    new[] { "Demo / running", "Sleep / disabled", "Missing / unavailable", "Pending / blocked" });
                await Expect(page.Locator(".offline")).ToHaveCSSAsync("opacity", "0.55");
                await Expect(page.Locator("article:first-child small")).ToHaveTextAsync(new[] { "strip", "keys" });
                await Expect(page.Locator("#add, dialog")).ToHaveCountAsync(0);
            }
            await Expect(editor.Locator("article:not(:first-child) small")).ToHaveCountAsync(0);
            var wide = editor.Locator("article").Nth(1);
            await Expect(wide).ToHaveCSSAsync("width", "320px");
            await Expect(wide).ToHaveCSSAsync("height", "153px");
            Assert.True(await wide.Locator("canvas").EvaluateAsync<bool>("""
                c => {
                    const ctx = c.getContext("2d");
                    const lit = (x, y) => ctx.getImageData(x, y, 1, 1).data[3] > 0;
                    // The 10px radius leaves 85px between centers on a 105px high canvas.
                    const offset = (c.height / 2 - 10) / .35;
                    return c.height === c.closest(".zones").clientHeight &&
                        lit(c.width / 2 - offset, 10) && lit(c.width / 2 + offset, c.height - 10) &&
                        !lit(10, 10) && !lit(c.width - 10, c.height - 10);
                }
                """));
            var toggle = editor.Locator(".handle button").First;
            await Expect(toggle).ToHaveTextAsync("Dots");
            await NotifyAsync("preview/frame", Frame(Keys, Strip()));
            const string hasWash = """
                () => {
                    const c = document.querySelector("canvas");
                    const pixel = c.getContext("2d").getImageData(c.width / 2, c.height / 2, 1, 1).data;
                    return pixel[0] > 0 && pixel[1] > 0;
                }
                """;
            await editor.WaitForFunctionAsync("() => views[0].rgb");
            Assert.False(await editor.EvaluateAsync<bool>(hasWash));
            await toggle.PressAsync("Enter");
            foreach (var page in pages)
            {
                await page.WaitForFunctionAsync(hasWash);
                await Expect(page.Locator(".handle button")).ToHaveTextAsync(new[] { "Glow", "Dots", "Dots" });
            }
            await editor.WaitForFunctionAsync("() => layout.revision === 1");
            await Expect(toggle).ToBeFocusedAsync();
            foreach (var (handle, property) in new[] { (".handle", "left"), (".grip", "width") })
            {
                var revision = await editor.EvaluateAsync<int>("layout.revision");
                var box = await editor.Locator(handle).First.BoundingBoxAsync();
                Assert.NotNull(box);
                var before = await editor.Locator("article").First.EvaluateAsync<int>("(el, prop) => parseInt(el.style[prop])", property);
                await editor.Mouse.MoveAsync(box.X + 6, box.Y + 6);
                await editor.Mouse.DownAsync();
                await editor.Mouse.MoveAsync(box.X + 46, box.Y + 16);
                await editor.Mouse.UpAsync();
                // The optimistic drag style can match before the server update replaces the handles.
                await editor.WaitForFunctionAsync("previous => layout.revision > previous", revision);
                foreach (var page in pages)
                {
                    await Expect(page.Locator("article").First).ToHaveCSSAsync(property, $"{before + 40}px");
                }
            }

            var saved = Assert.Single(new LayoutStore(_directory).Current.Items);
            Assert.Equal("glow", saved.Mode);
            await pages[1].ReloadAsync();
            await pages[1].WaitForFunctionAsync(hasWash);
            await toggle.PressAsync("Space");
            await editor.WaitForFunctionAsync("() => layout.revision === 4");
            await Expect(toggle).ToBeFocusedAsync();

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

            int[][] colors = [[255, 0, 0], [0, 255, 0]];
            int[][] off = [[38, 43, 55], [38, 43, 55]];
            await NotifyAsync("preview/frame", Frame(Keys, Strip()));
            await CheckPixelsAsync(colors, 4000);
            // The SDK omits missing geometry. Exercise the empty-array browser fallback too.
            await editor.EvaluateAsync("() => { drivers[0].devices[0].zones[0].leds = []; render(); }");
            await Task.Delay(2200, _token);
            await CheckPixelsAsync(colors, 1000);
            foreach (var page in pages)
            {
                Assert.True(await page.Locator("canvas").Nth(1).EvaluateAsync<bool>(
                    "c => c.getContext('2d').getImageData(c.width / 2, c.height / 2, 1, 1).data[2] === 255"));
            }
            await NotifyAsync("preview/frame", Frame());
            await CheckPixelsAsync(off, 2000);
            await InventoryAsync([]);
            await Expect(editor.Locator("article")).ToHaveCountAsync(0);
            await InventoryAsync(Drivers);
            await Expect(editor.Locator("article").First).ToHaveCSSAsync("width", "360px");
            await NotifyAsync("preview/frame", Frame(Keys, Strip()));
            await CheckPixelsAsync(colors, 4000);

            Task SendWideAsync(string rgb) => NotifyAsync("preview/frame", new DriverFrameDevice
            {
                DeviceId = "demo/wide", Zones = [new() { ZoneId = "wide", Rgb = rgb }]
            });
            await SendWideAsync("/wAAAP8A");
            await editor.WaitForFunctionAsync("() => views[2].rgb");
            var button = wide.Locator("button");
            await button.HoverAsync();
            await editor.Mouse.DownAsync();
            Assert.True(await button.EvaluateAsync<bool>("b => !b.parentElement.onpointermove"));
            await editor.Mouse.UpAsync();
            await editor.WaitForFunctionAsync("() => layout.revision === 5");
            var placement = new LayoutStore(_directory).Current.Items.Single(i => i.DeviceId == "demo/wide");
            Assert.Equal((320, 153, "glow"), (placement.Width, placement.Height, placement.Mode));
            const string wideLit = """
                () => {
                    const c = document.querySelectorAll("canvas")[2];
                    const ctx = c.getContext("2d");
                    const pixel = (x, y) => ctx.getImageData(x, y, 1, 1).data;
                    return pixel(30, 20)[0] > pixel(30, 20)[1] && pixel(c.width - 30, c.height - 20)[1] > 0;
                }
                """;
            await pages[1].WaitForFunctionAsync(wideLit);
            var narrow = new Placement("demo/spare", 700, 16, 110, 84, "glow");
            Assert.Equal(HttpStatusCode.NoContent, (await EditAsync(5, saved with { Mode = "dots" }, placement, narrow)).StatusCode);
            var offline = editor.Locator(".offline");
            await Expect(offline.Locator("button")).ToHaveTextAsync("Glow");
            Assert.True(await offline.EvaluateAsync<bool>("""
                card => {
                    const handle = card.querySelector(".handle");
                    const button = handle.querySelector("button");
                    const c = card.querySelector("canvas");
                    return handle.scrollWidth <= handle.clientWidth && button.scrollWidth <= button.clientWidth &&
                        !c.getContext("2d").getImageData(0, 0, c.width, c.height).data.some(Boolean);
                }
                """));
            await NotifyAsync("preview/frame", new DriverFrameDevice { DeviceId = "demo/wide", Zones = [] });
            const string wideClear = """
                () => {
                    const c = document.querySelectorAll("canvas")[2];
                    return !c.getContext("2d").getImageData(0, 0, c.width, c.height).data.some(Boolean);
                }
                """;
            await editor.WaitForFunctionAsync(wideClear);
            await SendWideAsync("/wAAAP8A");
            await editor.WaitForFunctionAsync(wideLit);
            await SendWideAsync("AAAAAAAA");
            await editor.WaitForFunctionAsync(wideClear);
            await SendWideAsync("/wAAAP8A");
            await editor.WaitForFunctionAsync(wideLit);
            _process.StandardInput.Close();
            await _process.WaitForExitAsync(_token).WaitAsync(TimeSpan.FromSeconds(5), _token);
            Assert.Equal(0, _process.ExitCode);
            await CheckPixelsAsync(off, 1200);
            foreach (var page in pages)
            {
                await Expect(page.Locator("#connection")).ToHaveTextAsync("Disconnected");
                await page.WaitForFunctionAsync(wideClear);
            }
            await button.ClickAsync();
            await Expect(button).ToHaveTextAsync("Glow");
            await Expect(editor.Locator("#notice")).ToBeHiddenAsync();
        }

        [Fact]
        public void Write_IgnoresEntireInvalidFrame_WhenAnyZoneOrTargetIsInvalid()
        {
            var store = new PreviewStore();
            store.Replace(Drivers);
            store.Write(Frame(Strip(), Keys));
            var original = store.Snapshot().Frames[_item.DeviceId];
            foreach (var id in new[] { "demo/spare", "demo/unknown" })
            {
                store.Write(new() { DeviceId = id, Zones = [new() { ZoneId = "main", Rgb = "AAAA" }] });
            }
            store.Write(Frame(Strip("AAAAAAAA")));
            store.Write(Frame(Strip("AAAAAAAA"), Strip()));
            store.Write(Frame(Strip("AAAAAAAA"), new() { ZoneId = "wrong", Rgb = "AAAA" }));
            foreach (var bad in new[] { "!!!!@@@@", "AAAA", "AAAAAAA=", "AAAAAAAAAAAA" })
            {
                store.Write(Frame(Keys, Strip(bad)));
            }
            Assert.Same(original, Assert.Single(store.Snapshot().Frames).Value);
            store.Write(Frame(Strip("AAAAAAAA"), new() { ZoneId = "keys", Rgb = "AAAA" }));
            var black = store.Snapshot();
            Assert.Equal("AAAAAAAA", black.Frames[_item.DeviceId]["strip"]);
            store.Write(Frame());
            Assert.False(store.IsCurrent(black.Generation));
            Assert.Empty(store.Snapshot().Frames);
        }

        [Fact]
        public async Task Stream_ReplacesGeometryAndClearsPixels_WhenInventoryChanges()
        {
            await StartAsync();
            using var stream = new StreamReader(await _client.GetStreamAsync("events", _token));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_token);
            timeout.CancelAfter(5000);
            async Task<JsonElement> NextAsync()
            {
                var line = await stream.ReadLineAsync(timeout.Token);
                await stream.ReadLineAsync(timeout.Token);
                return JsonSerializer.Deserialize<JsonElement>(line![6..]);
            }
            var initial = await NextAsync();
            Assert.Equal(0, initial.GetProperty("layout").GetProperty("revision").GetInt32());
            Assert.Empty(initial.GetProperty("drivers").EnumerateArray());
            await InventoryAsync(Drivers);
            JsonElement update;
            do
            {
                update = await NextAsync();
            } while (update.GetProperty("drivers").ValueKind == JsonValueKind.Null);
            Assert.Equal(4, update.GetProperty("drivers").GetArrayLength());
            await NotifyAsync("preview/frame", Frame(Strip(), Keys));
            do
            {
                update = await NextAsync();
            } while (!update.GetProperty("frames").TryGetProperty(_item.DeviceId, out _));
            Assert.Equal(JsonValueKind.Null, update.GetProperty("drivers").ValueKind);
            Assert.Equal("/wAAAP8A", update.GetProperty("frames").GetProperty(_item.DeviceId).GetProperty("strip").GetString());
            await InventoryAsync([]);
            do
            {
                update = await NextAsync();
            } while (update.GetProperty("drivers").ValueKind == JsonValueKind.Null);
            Assert.Empty(update.GetProperty("drivers").EnumerateArray());
            Assert.Empty(update.GetProperty("frames").EnumerateObject());
        }

        [Fact]
        public void Replace_InvalidatesPendingSnapshots_WhenInventoryExceedsPlacementLimit()
        {
            var store = new PreviewStore();
            store.Replace(Drivers);
            store.Write(Frame(Keys, Strip()));
            var pending = store.Snapshot();
            var drivers = Enumerable.Range(0, 257).Select(i => new PreviewDriver($"d{i}", "Driver", "running",
                [Drivers[0].Devices[0] with { DeviceId = $"d{i}/desk" }])).ToArray();
            store.Replace(drivers);
            Assert.False(store.IsCurrent(pending.Generation));
            var current = store.Snapshot();
            Assert.Equal(257, current.Drivers.Count);
            Assert.Empty(current.Frames);
        }

        [Fact]
        public void Edit_RejectsInvalidPlacements_WhenLimitsReached()
        {
            var store = new LayoutStore(_directory);
            var items = Enumerable.Range(0, 256).Select(i => _item with { DeviceId = $"demo/{i}" }).ToArray();
            store.Edit(new(0, items));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [.. items, _item])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item, _item])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item with { DeviceId = "local" }])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item with { X = 8193 }])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item with { Height = 4097 }])));
            Assert.Throws<JsonException>(() => store.Edit(new(1, [_item with { DeviceId = "demo/" + new string('x', 1048576) }])));
            Assert.Equal(256, new LayoutStore(_directory).Current.Items.Length);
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
