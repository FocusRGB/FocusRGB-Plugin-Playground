using System.Text.Json;
using FocusRgb.Contracts;

namespace FocusRgb.Plugin.Playground
{
    internal sealed record Layout(int Revision, Component[] Items);
    internal sealed record Frame(string Rgb, long Until);

    internal sealed class ComponentStore
    {
        private readonly string _path;
        private readonly Lock _edits = new();
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Frame> _frames = [];
        private Layout _layout;
        private long _generation;
        private volatile DriverDevicesListResult _inventory;

        public ComponentStore(string directory)
        {
            Directory.CreateDirectory(directory);
            _path = Path.Combine(directory, "components.json");
            var file = new FileInfo(_path);
            if (file.Exists && file.Length > 1024 * 1024)
            {
                throw new JsonException();
            }
            var items = file.Exists
                ? JsonSerializer.Deserialize<Component[]>(File.ReadAllBytes(_path), JsonSerializerOptions.Web)
                    ?? throw new JsonException()
                : [];
            _inventory = Components.Inventory(items);
            _layout = new(0, items);
        }

        public DriverDevicesListResult Inventory => _inventory;

        public bool Edit(Layout update)
        {
            lock (_edits)
            {
                if (update.Revision != _layout.Revision)
                {
                    throw new InvalidOperationException("Stale layout");
                }
                var items = update.Items ?? throw new JsonException();
                var inventory = Components.Inventory(items);
                var previous = _layout.Items.ToDictionary(c => c.Id);
                var changed = items.Length != previous.Count;
                var keep = new HashSet<string>();
                foreach (var item in items)
                {
                    if (previous.TryGetValue(item.Id, out var old)
                        && (old.Type, old.Count, old.Shape) == (item.Type, item.Count, item.Shape))
                    {
                        keep.Add(item.Key);
                        changed |= item.Name != old.Name;
                    }
                    else
                    {
                        changed = true;
                    }
                }
                // Disk writes and browser I/O never hold the frame lock.
                Settings.Save(_path, items);
                lock (_gate)
                {
                    foreach (var id in _frames.Keys.Except(keep).ToArray())
                    {
                        _frames.Remove(id);
                    }
                    _generation++;
                    _layout = new(update.Revision + 1, items);
                    _inventory = inventory;
                }
                return changed;
            }
        }

        public bool Write(DriverFrameDevice device)
        {
            lock (_gate)
            {
                // An edit can invalidate the SDK's last advertised inventory.
                var target = _inventory.Devices.FirstOrDefault(d => d.DeviceId == device.DeviceId);
                if (target is null || device.Zones is not [{ ZoneId: "main" } zone]
                    || zone.Rgb.Length != target.Zones[0].LedCount * 4)
                {
                    return false;
                }
                _frames[device.DeviceId] = new(zone.Rgb, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2000);
                return true;
            }
        }

        public bool Release(string id)
        {
            lock (_gate)
            {
                if (!_frames.Remove(id))
                {
                    return false;
                }
                _generation++;
                return true;
            }
        }

        // Drop snapshots still being encoded when a release or layout edit arrived.
        public bool IsCurrent(long generation)
        {
            lock (_gate)
            {
                return _generation == generation;
            }
        }

        public (Layout Layout, DriverDevicesListResult Inventory, Dictionary<string, Frame> Frames, long Generation) Snapshot()
        {
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach (var pair in _frames)
                {
                    if (pair.Value.Until <= now)
                    {
                        _frames.Remove(pair.Key);
                    }
                }
                return (_layout, _inventory, new(_frames), _generation);
            }
        }
    }
}
