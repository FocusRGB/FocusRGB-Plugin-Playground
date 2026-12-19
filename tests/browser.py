"""Run from the clone root with Playwright and Microsoft Edge installed."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from playwright.sync_api import sync_playwright, expect


def rpc(process, number, method, params):
    request = dict(jsonrpc="2.0", id=number, method=method, params=params)
    print(json.dumps(request), file=process.stdin, flush=True)
    response = json.loads(process.stdout.readline())
    assert response["id"] == number, response
    return response["result"]


def pixels(page, expected, timeout=4000):
    page.wait_for_function("""expected => {
        const c = document.querySelector("canvas");
        const ctx = c.getContext("2d");
        return expected.every((rgb, i) => {
            const pixel = ctx.getImageData(c.width * (.25 + i / 2), c.height / 2, 1, 1).data;
            return rgb.every((value, j) => pixel[j] === value);
        });
    }""", arg=expected, timeout=timeout)


def check(process, directory, browser):
    rpc(process, 1, "initialize", {"contractVersion": "1.6", "host": {"name": "Test", "version": "1.0.0"}})
    url = json.loads((directory / "defaults.json").read_text())["previewUrl"]
    pages = [browser.new_page(), browser.new_page()]
    for page in pages:
        page.set_default_timeout(5000)
        page.goto(url)
        expect(page.locator("#connection")).to_have_text("Connected")
    editor = pages[0]
    editor.locator("#add").click()
    editor.select_option("#type", "strip")
    editor.fill("#count", "2")
    editor.click("text=Save")
    for page in pages:
        expect(page.locator("canvas")).to_be_visible()
    assert json.loads(process.stdout.readline())["method"] == "driver/statusChanged"
    for handle, prop in [(".handle", "left"), (".grip", "width")]:
        box = editor.locator(handle).bounding_box()
        before = editor.locator("article").evaluate("(el, prop) => parseInt(el.style[prop])", prop)
        x, y = box["x"] + 6, box["y"] + 6
        editor.mouse.move(x, y)
        editor.mouse.down()
        editor.mouse.move(x + 40, y + 10)
        editor.mouse.up()
        for page in pages:
            expect(page.locator("article")).to_have_css(prop, f"{before + 40}px")
    device, = rpc(process, 2, "driver/devices/list", {})["devices"]
    key = device["deviceId"]
    devices = [{"deviceId": key, "zones": [{"zoneId": "main", "rgb": "/wAAAP8A"}]}]
    for sequence in [1, 2, 3]:
        result = rpc(process, sequence + 2, "driver/frame", dict(sequence=sequence, devices=devices))
        assert result["outcomes"][0]["outcome"] == "accepted"
        for page in pages:
            pixels(page, [[255, 0, 0], [0, 255, 0]])
        if sequence == 1:
            rpc(process, 6, "driver/release", {"deviceIds": [key]})
        if sequence == 3:
            process.stdin.close()
            assert process.wait(timeout=5) == 0
        for page in pages:
            pixels(page, [[38, 43, 55]] * 2, 4000 if sequence == 2 else 1200)
    for page in pages:
        expect(page.locator("#connection")).to_have_text("Disconnected")


with tempfile.TemporaryDirectory(dir="build/artifacts") as data, sync_playwright() as playwright:
    browser = playwright.chromium.launch(channel="msedge")
    directory = Path(data).resolve()
    (directory / "settings.json").write_text('{"autoOpenBrowser":false}')
    with subprocess.Popen(
        ["dotnet", "build/artifacts/bin/FocusRgb.Plugin.WebPreview/release/FocusRgb.Plugin.WebPreview.dll"],
        env=dict(os.environ, FOCUSRGB_PLUGIN_DATA_DIRECTORY=str(directory)),
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
    ) as process:
        try:
            check(process, directory, browser)
            print("Two-tab rendering, release, expiry and host disconnect passed.")
        finally:
            if process.poll() is None:
                process.kill()
            browser.close()
