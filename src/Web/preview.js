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

const clamp = (n, min, max) => Math.round(Math.max(min, Math.min(max, n)));

function replacePlacement(items, item) {
  const next = {
    ...item, x: clamp(item.x, 0, 8192), y: clamp(item.y, 0, 8192),
    width: clamp(item.width, 110, 4096), height: clamp(item.height, 84, 4096)
  };
  return [...items.filter(c => c.deviceId !== item.deviceId), next];
}

function drag(handle, node, item, resize) {
  handle.onpointerdown = e => {
    if (e.button !== 0 || !connection.classList.contains("online")) return;
    const { items, revision } = layout;
    handle.setPointerCapture(e.pointerId);
    const next = { ...item };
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
      save(replacePlacement(items, next), revision);
    };
    handle.onpointercancel = () => {
      handle.onpointermove = null;
      position(node, item);
    };
  };
}

function bounds(zone) {
  if (!zone.leds?.length) return null;
  let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
  for (const { x, y } of zone.leds) {
    minX = Math.min(minX, x);
    minY = Math.min(minY, y);
    maxX = Math.max(maxX, x);
    maxY = Math.max(maxY, y);
  }
  return { cx: (minX + maxX) / 2, cy: (minY + maxY) / 2, dx: maxX - minX, dy: maxY - minY };
}

function render(items = layout.items) {
  const focused = document.activeElement.dataset.deviceId;
  board.replaceChildren();
  views.length = 0;
  const badges = $("#drivers");
  badges.replaceChildren();
  const saved = new Map(items.map(item => [item.deviceId, item]));
  const occupied = [];
  for (const driver of drivers) {
    for (const device of driver.devices) {
      if (saved.has(device.deviceId)) occupied.push(saved.get(device.deviceId));
    }
  }

  const columns = Math.max(1, Math.min(24, Math.floor(board.clientWidth / 340)));
  let slot = 0;
  function arrange(deviceId, box) {
    let width = 320, height = 200;
    if (box && (box.dx || box.dy)) {
      // The grid slot leaves 300 x 152 for the canvas after padding, border and title.
      const scale = Math.min(300 / box.dx, 152 / box.dy);
      width = Math.max(110, 20 + Math.round(box.dx * scale));
      height = Math.max(84, 48 + Math.round(box.dy * scale));
    }
    let x, y;
    do {
      // Fill another block to the right before exceeding the saved Y bound.
      const row = Math.floor(slot / columns);
      x = 16 + (slot % columns + Math.floor(row / 38) * columns) * 340;
      y = 16 + row % 38 * 220;
      slot++;
    } while (occupied.some(c => x < c.x + c.width && x + width > c.x && y < c.y + c.height && y + height > c.y));
    return { deviceId, x, y, width, height };
  }

  for (const driver of drivers) {
    const badge = document.createElement("span");
    badge.className = driver.status;
    badge.textContent = driver.displayName + " / " + driver.status;
    badges.append(badge);
    for (const device of driver.devices) {
      const boxes = device.zones.map(bounds);
      const item = saved.get(device.deviceId) ?? arrange(device.deviceId, boxes.length === 1 ? boxes[0] : null);
      const node = document.createElement("article");
      node.classList.toggle("offline", !device.online);
      node.innerHTML = '<div class="handle"><span></span><button></button></div><div class="zones"></div><div class="grip"></div>';
      const title = node.querySelector("span");
      title.textContent = device.displayName + (device.online ? "" : " (offline)");
      title.title = driver.displayName + " / " + title.textContent;
      const glow = item.mode === "glow";
      const toggle = node.querySelector("button");
      toggle.dataset.deviceId = device.deviceId;
      toggle.textContent = glow ? "Glow" : "Dots";
      toggle.title = glow ? "Switch to dots" : "Switch to glow";
      toggle.setAttribute("aria-label", "Glow (on) or Dots (off) for " + device.displayName);
      toggle.ariaPressed = String(glow);
      toggle.onpointerdown = e => e.stopPropagation();
      toggle.onclick = () => {
        if (!connection.classList.contains("online")) return;
        const next = replacePlacement(layout.items, { ...item, mode: glow ? "dots" : "glow" });
        render(next);
        save(next, layout.revision);
      };
      position(node, item);
      drag(node.querySelector(".handle"), node, item, false);
      drag(node.querySelector(".grip"), node, item, true);
      board.append(node);
      if (focused === device.deviceId) toggle.focus({ preventScroll: true });
      for (const [index, zone] of device.zones.entries()) {
        const section = document.createElement("section");
        if (device.zones.length > 1) {
          const label = document.createElement("small");
          label.textContent = zone.zoneId;
          section.append(label);
        }
        const canvas = document.createElement("canvas");
        section.append(canvas);
        node.querySelector(".zones").append(section);
        views.push({ canvas, zone, glow, box: boxes[index], deviceId: device.deviceId });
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
    const { canvas, zone, glow, box, deviceId } = view;
    const rgb = frames[deviceId]?.[zone.zoneId] ?? null;
    if (rgb === view.rgb) continue;
    view.rgb = rgb;
    const bytes = rgb && atob(rgb);
    const ctx = canvas.getContext("2d");
    const { width: w, height: h } = canvas;
    const count = zone.ledCount;
    ctx.clearRect(0, 0, w, h);
    if (!count || !w || !h || (glow && !bytes)) continue;
    let spacing = w / count, scale = 0;
    if (box && (box.dx || box.dy)) {
      const { dx, dy } = box;
      const fit = Math.min(w / dx, h / dy);
      spacing = Math.max(fit * Math.sqrt(dx * dy / count), fit * Math.max(dx, dy) / count);
    }
    const r = Math.max(.5, Math.min(10, w * .4, h * .4, spacing * .35));
    if (box && (box.dx || box.dy)) {
      scale = Math.min(box.dx ? (w - 2 * r) / box.dx : Infinity, box.dy ? (h - 2 * r) / box.dy : Infinity);
    }
    const radius = Math.max(16, Math.min(Math.max(w, h) * .65, spacing * 1.3));
    for (let i = 0; i < count; i++) {
      const led = zone.leds?.[i];
      const x = led ? w / 2 + (led.x - box.cx) * scale : (i + .5) * w / count;
      const y = led ? h / 2 + (led.y - box.cy) * scale : h / 2;
      const j = i * 3;
      if (glow && bytes.startsWith("\0\0\0", j)) continue;
      const color = bytes
        ? "rgb(" + bytes.charCodeAt(j) + "," + bytes.charCodeAt(j + 1) + "," + bytes.charCodeAt(j + 2) + ")"
        : "#262b37";
      if (glow) {
        const wash = ctx.createRadialGradient(x, y, 0, x, y, radius);
        wash.addColorStop(0, color);
        wash.addColorStop(1, "transparent");
        ctx.fillStyle = wash;
        ctx.fillRect(x - radius, y - radius, radius * 2, radius * 2);
        continue;
      }
      ctx.fillStyle = color;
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
