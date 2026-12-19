using System.Diagnostics;
using System.Text.Json;

namespace FocusRgb.Plugin.WebPreview
{
    internal static class Settings
    {
        public static void Save(string path, object value)
        {
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web));
            File.Move(path + ".tmp", path, overwrite: true);
        }

        public static void Start(string directory, string url)
        {
            Save(Path.Combine(directory, "defaults.json"), new { previewUrl = url });
            try
            {
                var file = new FileInfo(Path.Combine(directory, "settings.json"));
                if (file.Exists)
                {
                    if (file.Length > 1024 * 1024)
                    {
                        throw new JsonException();
                    }
                    using var json = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
                    if (json.RootElement.TryGetProperty("autoOpenBrowser", out var open) && !open.GetBoolean())
                    {
                        return;
                    }
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Console.Error.WriteLine("Could not open Web Preview automatically. Copy the URL from plugin settings.");
            }
        }
    }
}
