using System.Buffers.Text;
using FocusRgb.Contracts;

namespace FocusRgb.Plugin.Playground
{
    internal sealed class PreviewStore
    {
        private readonly Lock _gate = new();
        private IReadOnlyList<PreviewDriver> _drivers = [];
        private Dictionary<string, Dictionary<string, int>> _online = [];
        private readonly Dictionary<string, Dictionary<string, string>> _frames = [];
        private long _inventoryRevision;
        private long _generation;

        public void Replace(IReadOnlyList<PreviewDriver> drivers)
        {
            var online = drivers.SelectMany(d => d.Devices).Where(d => d.Online)
                .ToDictionary(d => d.DeviceId, d => d.Zones.ToDictionary(z => z.ZoneId, z => z.LedCount));
            lock (_gate)
            {
                _drivers = drivers;
                _online = online;
                _frames.Clear();
                _inventoryRevision++;
                _generation++;
            }
        }

        public void Write(DriverFrameDevice frame)
        {
            lock (_gate)
            {
                if (frame.DeviceId is null || !_online.TryGetValue(frame.DeviceId, out var counts)
                    || frame.Zones is null)
                {
                    return;
                }
                if (frame.Zones.Count == 0)
                {
                    _frames.Remove(frame.DeviceId);
                    _generation++;
                    return;
                }
                if (frame.Zones.Count != counts.Count)
                {
                    return;
                }
                var pixels = new Dictionary<string, string>();
                foreach (var zone in frame.Zones)
                {
                    if (zone?.ZoneId is null || !counts.TryGetValue(zone.ZoneId, out var count)
                        || zone.Rgb?.Length != count * 4 || !Base64.IsValid(zone.Rgb, out var length)
                        || length != count * 3 || !pixels.TryAdd(zone.ZoneId, zone.Rgb))
                    {
                        return;
                    }
                }
                _frames[frame.DeviceId] = pixels;
            }
        }

        // A release or replacement invalidates snapshots still being encoded.
        public bool IsCurrent(long generation)
        {
            lock (_gate)
            {
                return _generation == generation;
            }
        }

        public (IReadOnlyList<PreviewDriver> Drivers, long InventoryRevision,
            Dictionary<string, Dictionary<string, string>> Frames, long Generation) Snapshot()
        {
            lock (_gate)
            {
                return (_drivers, _inventoryRevision, new(_frames), _generation);
            }
        }
    }
}
