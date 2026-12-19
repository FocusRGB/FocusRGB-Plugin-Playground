# FocusRGB Web Preview

See live native RGB output on a monitor without connecting physical lights. Monitor colors are an approximation of real LEDs. Brightness, diffusion and color response will differ.

## Start a preview

1. On Windows x64 or arm64, install the ASP.NET Core Runtime 10 for your architecture. Use a FocusRGB build with protocol 1.6, [loopback resources and read-only settings](https://github.com/FocusRGB/FocusRGB/issues/256) and [native frames for output plugins](https://github.com/FocusRGB/FocusRGB/issues/259).
2. In FocusRGB, open **Plugins**, install the Web Preview ZIP and start the output plugin. Your default browser opens an empty canvas on first use.
3. Choose **Add component**. Pick a keyboard, mouse, LED strip, fan ring or light bar. Set a name, LED count and shape, then save.
4. Drag the title to move the component or its lower right corner to resize it. **Edit** also lets you remove it. Each saved component appears as a virtual device in **Devices**.
5. Place the virtual devices on the FocusRGB **Layout Canvas** and set up native output for your profiles. Switch focus to compare the live colors. Changing a shape or LED count can require a new placement. Moving or resizing in the browser has no effect on FocusRGB coordinates.

To reopen the page or watch in another tab, copy **Preview URL** from plugin settings. Keep the link private. Anyone with the link on this computer can view and edit the layout. It changes each session. Turn off **Open preview on startup** and restart the plugin to open the page manually.

## Limits and storage

- Up to 64 components and 4,096 LEDs total. Each device has one RGB24 zone. The host controls the single writer for each virtual device. Tabs share the same layout and only display output.
- The page samples the latest colors at up to 30 FPS. LEDs go dark on release or after about two seconds without a frame. **Disconnected** indicates a lost stream. After restarting the plugin, use the new link.
- The server binds to 127.0.0.1 and serves embedded assets offline. The plugin declares network.listen.loopback, filesystem.write and process.start for the server, data files and browser launch.
- In FOCUSRGB_PLUGIN_DATA_DIRECTORY, components.json stores stable IDs and layout, settings.json supplies autoOpenBrowser (default true), and defaults.json supplies the live previewUrl. If the component file is invalid, stop the plugin and move that file aside to start empty.

## Build and test

On Windows, you only need the .NET 10 SDK and Microsoft Edge. The xUnit suite uses Playwright for .NET to run the two-tab rendering test in the installed Edge browser. The plugin uses published FocusRgb.PluginSdk 1.6.0.

```powershell
dotnet restore WebPreview.slnx
dotnet build WebPreview.slnx -c Release --no-restore --disable-build-servers
$env:MSBUILDDISABLENODEREUSE = '1'
dotnet test --solution WebPreview.slnx -c Release --no-build
powershell -NoProfile -ExecutionPolicy Bypass -File package.ps1
dotnet build-server shutdown
```

CI uses Python only for the external spec-v1.6.0 conformance script, which runs against a populated fixture with automatic opening disabled. The package script verifies the ZIP and writes SHA256SUMS in build/artifacts.
