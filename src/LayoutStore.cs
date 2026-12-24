using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusRgb.Plugin.Playground
{
    internal sealed record Placement(string DeviceId, [property: JsonRequired] int X,
        [property: JsonRequired] int Y, int Width, int Height, string Mode = "dots");
    internal sealed record Layout([property: JsonRequired] int Revision, Placement[] Items);

    internal sealed class LayoutStore
    {
        private const int MaxBytes = 1024 * 1024;
        private readonly string _path;
        private readonly Lock _edits = new();
        private volatile Layout _layout;

        public LayoutStore(string directory)
        {
            Directory.CreateDirectory(directory);
            _path = Path.Combine(directory, "layout.json");
            var file = new FileInfo(_path);
            if (file.Exists && file.Length > MaxBytes)
            {
                throw new JsonException();
            }
            var items = file.Exists
                ? JsonSerializer.Deserialize<Placement[]>(File.ReadAllBytes(_path), JsonSerializerOptions.Web)
                    ?? throw new JsonException()
                : [];
            Validate(items);
            _layout = new(0, items);
        }

        public Layout Current => _layout;

        public void Edit(Layout update)
        {
            lock (_edits)
            {
                if (update.Revision != _layout.Revision)
                {
                    throw new InvalidOperationException("Stale layout");
                }
                Validate(update.Items);
                Settings.Save(_path, update.Items, MaxBytes);
                _layout = new(update.Revision + 1, update.Items);
            }
        }

        private static void Validate(Placement[] items)
        {
            if (items is null || items.Length > 256)
            {
                throw new JsonException();
            }
            var ids = new HashSet<string>();
            foreach (var item in items)
            {
                if (item?.DeviceId is null || item.DeviceId.Split('/') is not [{ Length: > 0 }, { Length: > 0 }]
                    || !ids.Add(item.DeviceId) || item.X is < 0 or > 8192 || item.Y is < 0 or > 8192
                    || item.Width is < 110 or > 4096 || item.Height is < 84 or > 4096
                    || item.Mode is not ("dots" or "glow"))
                {
                    throw new JsonException();
                }
            }
        }
    }
}
