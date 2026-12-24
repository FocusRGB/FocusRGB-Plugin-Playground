# FocusRGB Playground

Playground mirrors live FocusRGB devices and their accepted RGB frames in a browser. It has read-only access through protocol 1.8 (`preview.devices`). Monitor colors approximate the LEDs and can differ in brightness, diffusion and color response.

## Start a preview

1. On Windows x64 or arm64, install the ASP.NET Core Runtime 10 for your architecture and use a FocusRGB build supporting protocol 1.8.
2. In FocusRGB, open **Plugins**, install **FocusRGB-Plugin-Playground.zip** and start Playground. Select **Configure**, then **Open** next to **Live preview** to launch your default browser.
3. Check the driver badges. Disabled and unavailable drivers have no cards. Offline devices appear dimmed. Each card shows zones in inventory order, using LED coordinates when available and a line in wire order otherwise.
4. Select **Dots** on a card to switch all its zones to **Glow**, a soft wash of light for indirect strips. Select **Glow** to return to individual LED dots. Each device starts in **Dots**, including devices saved before this option was added.
5. Drag a card by its title or resize it from the lower right corner. Tabs share saved changes. Moving a card only changes the browser layout. Configure lighting and device placement in FocusRGB.

Keep the link private. Anyone with the link on this computer can view the preview and edit the board. The link changes each session. To open the page automatically, turn on **Open preview on startup** under **Startup** and restart Playground.

## Limits and storage

- New cards are arranged automatically. Moving, resizing or changing the display mode saves the card geometry and mode (`dots` or `glow`) by qualified device ID in `layout.json` under `FOCUSRGB_PLUGIN_DATA_DIRECTORY`. These changes sync across tabs and survive restarts. Up to 256 placements (1 MiB) can be saved. All live devices still appear. Missing IDs retain their placements, but aliases can change after removal or restart. To reset placements, stop Playground and move the file aside. Legacy `components.json` files are ignored and left untouched.
- The page samples colors at up to 30 FPS. Static colors persist until replaced or cleared. A release, inventory replacement or lost stream clears old pixels. After restarting the plugin, use the new link.
- The server binds to 127.0.0.1 and serves embedded assets offline. The plugin declares network.listen.loopback, filesystem.write and process.start for the server, data files and browser launch.
- In the same data directory, `settings.json` supplies `autoOpenBrowser` (default false) and `defaults.json` supplies the live `previewUrl`.

## Build and test

On Windows, you only need the .NET 10 SDK and Microsoft Edge. The xUnit suite uses Playwright for .NET to run the two-tab rendering test in the installed Edge browser. The plugin uses published FocusRgb.PluginSdk 1.8.0.

```powershell
dotnet restore Playground.slnx
dotnet build Playground.slnx -c Release --no-restore --disable-build-servers
$env:MSBUILDDISABLENODEREUSE = '1'
dotnet test --solution Playground.slnx -c Release --no-build
powershell -NoProfile -ExecutionPolicy Bypass -File package.ps1
dotnet build-server shutdown
```

CI uses Python only for the external spec-v1.8.0 conformance script, which runs against the preview plugin with automatic opening disabled. The package script verifies the ZIP and writes SHA256SUMS in build/artifacts.
