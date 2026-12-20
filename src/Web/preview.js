"use strict";

const $ = selector => document.querySelector(selector);
const board = $("#board");
const connection = $("#connection");
let layout, drivers, frames = {}, heartbeat;
const views = [];

async function save(items, revision) {
  const notice = $("#notice");
  notice.hidden = true;
  try {
    const response = await fetch("layout", {
      method: "PUT", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ items, revision })
    });
    if (response.ok) return;
    notice.textContent = response.status === 409
      ? "Another tab changed the layout. Try again."
      : "Could not save. Check the 256 saved placement limit and disk access.";
  } catch {
    notice.textContent = "Could not reach Playground. Changes were not confirmed.";
  }
  notice.hidden = false;
  render();
}

function position(node, item) {
  Object.assign(node.style, {
    left: item.x + "px", top: item.y + "px",
    width: item.width + "px", height: item.height + "px"
  });
}

function drag(handle, node, item, resize) {
  handle.onpointerdown = e => {
    if (e.button !== 0 || !connection.classList.contains("online")) return;
    const { items, revision } = layout;
    handle.setPointerCapture(e.pointerId);
    const next = { ...item, x: Math.min(item.x, 8192), y: Math.min(item.y, 8192) };
    const clamp = (n, min, max) => Math.round(Math.max(min, Math.min(max, n)));
    handle.onpointermove = move => {
      const dx = move.clientX - e.clientX;
      const dy = move.clientY - e.clientY;
      if (resize) {
        next.width = clamp(item.width + dx, 110, 4096);
        next.height = clamp(item.height + dy, 84, 4096);
      } else {
        next.x = clamp(item.x + dx, 0, 8192);
        next.y = clamp(item.y + dy, 0, 8192);
      }
      position(node, next);
    };
    handle.onpointerup = () => {
      handle.onpointermove = null;
      save([...items.filter(c => c.deviceId !== item.deviceId), next], revision);
    };
    handle.onpointercancel = () => {
      handle.onpointermove = null;
      position(node, item);
    };
  };
}

function render() {
  board.replaceChildren();
  views.length = 0;
  const badges = $("#drivers");
  badges.replaceChildren();
  const saved = new Map(layout.items.map(item => [item.deviceId, item]));
  const occupied = [];
  for (const driver of drivers) {
    for (const device of driver.devices) {
      if (saved.has(device.deviceId)) occupied.push(saved.get(device.deviceId));
    }
  }

  const columns = Math.max(1, Math.min(24, Math.floor(board.clientWidth / 340)));
  let slot = 0;
  function arrange(deviceId) {
    let x, y;
    do {
      // Fill another block to the right before exceeding the saved Y bound.
      const row = Math.floor(slot / columns);
      x = 16 + (slot % columns + Math.floor(row / 38) * columns) * 340;
      y = 16 + row % 38 * 220;
      slot++;
    } while (occupied.some(c => x < c.x + c.width && x + 320 > c.x && y < c.y + c.height && y + 200 > c.y));
    return { deviceId, x, y, width: 320, height: 200 };
  }

  for (const driver of drivers) {
    const badge = document.createElement("span");
    badge.className = driver.status;
    badge.textContent = driver.displayName + " / " + driver.status;
    badges.append(badge);
    for (const device of driver.devices) {
      const item = saved.get(device.deviceId) ?? arrange(device.deviceId);
      const node = document.createElement("article");
      node.classList.toggle("offline", !device.online);
      node.innerHTML = '<div class="handle"><span></span></div><div class="zones"></div><div class="grip"></div>';
      const title = node.querySelector("span");
      title.textContent = device.displayName + (device.online ? "" : " (offline)");
      title.title = driver.displayName + " / " + title.textContent;
      position(node, item);
      drag(node.querySelector(".handle"), node, item, false);
      drag(node.querySelector(".grip"), node, item, true);
      board.append(node);
      for (const zone of device.zones) {
        const section = document.createElement("section");
        const label = document.createElement("small");
        label.textContent = zone.zoneId;
        const canvas = document.createElement("canvas");
        section.append(label, canvas);
        node.querySelector(".zones").append(section);
        views.push({ canvas, zone, deviceId: device.deviceId });
      }
    }
  }
  $("#empty").hidden = views.length > 0;
  for (const { canvas } of views) {
    const scale = Math.min(1, 1024 / Math.max(canvas.clientWidth, canvas.clientHeight));
    canvas.width = canvas.clientWidth * scale;
    canvas.height = canvas.clientHeight * scale;
  }
  paint();
}

function paint() {
  for (const view of views) {
    const { canvas, zone, deviceId } = view;
    const rgb = frames[deviceId]?.[zone.zoneId] ?? null;
    if (rgb === view.rgb) continue;
    view.rgb = rgb;
    const bytes = rgb && atob(rgb);
    const ctx = canvas.getContext("2d");
    const { width: w, height: h } = canvas;
    const count = zone.ledCount;
    const spacing = zone.leds?.length ? Math.sqrt(w * h / count) : w / count;
    const r = Math.max(.5, Math.min(10, h * .4, spacing * .35));
    ctx.clearRect(0, 0, w, h);
    for (let i = 0; i < count; i++) {
      const led = zone.leds?.[i];
      const x = led ? r + led.x * (w - 2 * r) : (i + .5) * w / count;
      const y = led ? r + led.y * (h - 2 * r) : h / 2;
      const j = i * 3;
      ctx.fillStyle = bytes
        ? "rgb(" + bytes.charCodeAt(j) + "," + bytes.charCodeAt(j + 1) + "," + bytes.charCodeAt(j + 2) + ")"
        : "#262b37";
      ctx.beginPath();
      ctx.arc(x, y, r, 0, Math.PI * 2);
      ctx.fill();
    }
  }
}

function disconnect() {
  connection.className = "";
  connection.textContent = "Disconnected";
  frames = {};
  paint();
}

const events = new EventSource("events");
events.onerror = disconnect;
events.onmessage = event => {
  clearTimeout(heartbeat);
  heartbeat = setTimeout(disconnect, 3000);
  const data = JSON.parse(event.data);
  connection.className = "online";
  connection.textContent = "Connected";
  frames = data.frames;
  if (data.layout || data.drivers) {
    layout = data.layout ?? layout;
    drivers = data.drivers ?? drivers;
    render();
  } else {
    paint();
  }
};
