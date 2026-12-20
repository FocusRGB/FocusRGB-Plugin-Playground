using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FocusRgb.PluginSdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FocusRgb.Plugin.Playground
{
    internal sealed class PreviewServer(ComponentStore store, IPluginHost host) : IAsyncDisposable
    {
        private readonly WebApplication _app = Create();

        private static WebApplication Create()
        {
            var builder = WebApplication.CreateSlimBuilder();
            // Stdout belongs exclusively to JSON-RPC. Request logs would also expose the token.
            builder.Logging.ClearProviders();
            // Ignore inherited endpoints, including Kestrel settings from the working directory.
            builder.Configuration.Sources.Clear();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, 0);
                options.Limits.MaxRequestBodySize = 131072;
            });
            return builder.Build();
        }

        public async Task<string> StartAsync(CancellationToken token)
        {
            var prefix = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) + "/";
            _app.Run(async context =>
            {
                var response = context.Response;
                var request = context.Request;
                var path = request.Path.Value!;
                response.Headers.CacheControl = "no-store";
                response.Headers["Referrer-Policy"] = "no-referrer";
                response.Headers.ContentSecurityPolicy =
                    "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                if (!path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    response.StatusCode = 403;
                    return;
                }
                var route = path[prefix.Length..];
                if (request.Method == "PUT" && route == "layout" && request.HasJsonContentType())
                {
                    await EditAsync(context);
                    return;
                }
                if (request.Method != "GET")
                {
                    response.StatusCode = 405;
                    return;
                }
                if (route == "events")
                {
                    await StreamAsync(response, context.RequestAborted);
                    return;
                }
                var asset = route switch
                {
                    "" => ("index.html", "text/html"),
                    "preview.js" => (route, "text/javascript"),
                    "preview.css" => (route, "text/css"),
                    _ => default
                };
                if (asset.Item1 == null)
                {
                    response.StatusCode = 404;
                    return;
                }
                response.ContentType = asset.Item2 + "; charset=utf-8";
                using var stream = typeof(PreviewServer).Assembly.GetManifestResourceStream(
                    "FocusRgb.Plugin.Playground.Web." + asset.Item1)!;
                await stream.CopyToAsync(response.Body, context.RequestAborted);
            });
            await _app.StartAsync(token);
            return _app.Urls.Single() + prefix;
        }

        private async Task EditAsync(HttpContext context)
        {
            bool changed;
            try
            {
                var layout = await context.Request.ReadFromJsonAsync<Layout>(context.RequestAborted);
                changed = store.Edit(layout ?? throw new JsonException());
            }
            catch (JsonException)
            {
                context.Response.StatusCode = 400;
                return;
            }
            catch (InvalidOperationException)
            {
                context.Response.StatusCode = 409;
                return;
            }
            if (changed)
            {
                await host.NotifyDriverStatusChangedAsync();
            }
            context.Response.StatusCode = 204;
        }

        private async Task StreamAsync(HttpResponse response, CancellationToken token)
        {
            response.ContentType = "text/event-stream";
            int revision = -1;
            Dictionary<string, Frame>? previous = null;
            long heartbeat = 0;
            while (!token.IsCancellationRequested)
            {
                var (layout, inventory, frames, generation) = store.Snapshot();
                bool edited = revision != layout.Revision;
                if (edited || previous == null || previous.Count != frames.Count
                    || frames.Any(p => previous.GetValueOrDefault(p.Key) != p.Value)
                    || Environment.TickCount64 >= heartbeat)
                {
                    var data = JsonSerializer.Serialize(new
                    {
                        layout = edited ? layout : null,
                        leds = edited ? inventory.Devices.ToDictionary(d => d.DeviceId, d => d.Zones[0].Leds) : null,
                        types = revision < 0 ? Components.Types : null,
                        frames
                    }, JsonSerializerOptions.Web);
                    if (!store.IsCurrent(generation))
                    {
                        continue;
                    }
                    await response.WriteAsync($"data: {data}\n\n", token);
                    revision = layout.Revision;
                    previous = frames;
                    heartbeat = Environment.TickCount64 + 1000;
                }
                await Task.Delay(34, token);
            }
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
