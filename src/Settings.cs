using System.Diagnostics;
using System.Text.Json;

namespace FocusRgb.Plugin.Playground
{
    internal static class Settings
    {
        public static void Save(string path, object value, int maxBytes = int.MaxValue)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
            if (bytes.Length > maxBytes)
            {
                throw new JsonException();
            }
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, overwrite: true);
        }

        internal static bool ShouldOpenBrowser(string directory)
        {
            var file = new FileInfo(Path.Combine(directory, "settings.json"));
            if (!file.Exists)
            {
                return false;
            }
            if (file.Length > 1024 * 1024)
            {
                throw new JsonException();
            }
            using var json = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            return json.RootElement.TryGetProperty("autoOpenBrowser", out var open) && open.GetBoolean();
        }

        public static void Start(string directory, string url)
        {
            Save(Path.Combine(directory, "defaults.json"), new { previewUrl = url });
            try
            {
                if (ShouldOpenBrowser(directory))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Console.Error.WriteLine("Could not open Playground automatically. Copy the URL from plugin settings.");
            }
        }
    }
}
