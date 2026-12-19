using System.Globalization;
using System.Text.Json;
using FocusRgb.Contracts;

namespace FocusRgb.Plugin.WebPreview
{
    internal sealed record Component(Guid Id, string Type, string Name, int Count, string Shape,
        int X, int Y, int Width, int Height)
    {
        public string Key => Id.ToString("N");
    }

    internal static class Components
    {
        internal sealed record Preset(string Name, int Count, string Shape, int Width, int Height);

        public static readonly Dictionary<string, Preset> Types = new()
        {
            ["keyboard"] = new("Keyboard", 90, "grid", 480, 200),
            ["mouse"] = new("Mouse", 10, "ring", 136, 212),
            ["strip"] = new("LED strip", 30, "horizontal", 480, 96),
            ["fan"] = new("Fan ring", 16, "ring", 224, 252),
            ["bar"] = new("Light bar", 12, "vertical", 120, 310)
        };

        public static DriverDevicesListResult Inventory(Component[] items)
        {
            var ids = new HashSet<Guid>();
            int total = 0;
            if (items.Length > 64)
            {
                throw new JsonException();
            }
            var devices = new List<DriverDevice>();
            foreach (var item in items)
            {
                if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id)
                    || item.Type is null || !Types.ContainsKey(item.Type)
                    || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 128
                    || item.Count is < 1 or > 4096 || (total += item.Count) > 4096
                    || item.X is < 0 or > 8192 || item.Y is < 0 or > 8192
                    || item.Width is < 110 or > 4096 || item.Height is < 84 or > 4096)
                {
                    throw new JsonException();
                }
                devices.Add(new DriverDevice
                {
                    DeviceId = item.Key, PhysicalId = "virtual:web-preview-" + item.Key,
                    DisplayName = item.Name, Online = true,
                    Zones = [new DriverZone
                    {
                        ZoneId = "main", LedCount = item.Count,
                        Leds = Enumerable.Range(0, item.Count).Select(i => Led(item, i)).ToArray()
                    }]
                });
            }
            var inventory = new DriverDevicesListResult { Devices = devices };
            // Leave room for the JSON-RPC envelope.
            if (JsonSerializer.SerializeToUtf8Bytes(inventory, JsonSerializerOptions.Web).Length > 1024 * 1024 - 1024)
            {
                throw new JsonException();
            }
            return inventory;
        }

        private static DriverLed Led(Component item, int i)
        {
            int columns = Math.Min(item.Count, (int)Math.Ceiling(Math.Sqrt(item.Count * 2.5)));
            int rows = (item.Count + columns - 1) / columns;
            double angle = Math.Tau * i / item.Count;
            double offset = (i + 0.5) / item.Count;
            var (x, y) = item.Shape switch
            {
                "grid" => ((i % columns + 0.5) / columns, (i / columns + 0.5) / rows),
                "ring" => (0.5 + 0.44 * Math.Sin(angle), 0.5 - 0.44 * Math.Cos(angle)),
                "horizontal" => (offset, 0.5),
                "vertical" => (0.5, offset),
                _ => throw new JsonException()
            };
            return new DriverLed(i.ToString(CultureInfo.InvariantCulture), x, y);
        }
    }
}
