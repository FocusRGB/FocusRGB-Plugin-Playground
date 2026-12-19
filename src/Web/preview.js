"use strict";

const $ = selector => document.querySelector(selector);
const dialog = $("dialog");
const board = $("#board");
const add = $("#add");
const connection = $("#connection");
let layout, types, leds, editing, frames = {}, heartbeat, expiry;
const views = new Map();

function configure(item) {
  editing = { item, revision: layout.revision };
  $("#heading").textContent = item ? "Edit component" : "Add component";
  $("#type").disabled = !!item;
  $("#type").value = item?.type ?? Object.keys(types)[0];
  fields(item ?? types[$("#type").value]);
  $("#remove").hidden = !item;
  dialog.showModal();
}

function fields(item) {
  $("#name").value = item.name;
  $("#shape").value = item.shape;
  $("#count").value = item.count;
}

add.onclick = () => configure(null);
$("#type").onchange = e => fields(types[e.target.value]);
$("#cancel").onclick = () => dialog.close();
$("#remove").onclick = () => save(layout.items.filter(c => c.id !== editing.item.id), editing.revision);
$("form").onsubmit = e => {
  e.preventDefault();
  const type = $("#type").value;
  const preset = types[type];
  const offset = 24 + layout.items.length * 28;
  const item = {
    ...(editing.item ?? {
      id: crypto.randomUUID(), type, width: preset.width, height: preset.height,
      x: Math.min(8192, Math.round($("main").scrollLeft) + offset % 280),
      y: Math.min(8192, Math.round($("main").scrollTop) + offset % 336)
    }),
    name: $("#name").value.trim(), shape: $("#shape").value, count: $("#count").valueAsNumber
  };
  const items = editing.item ? layout.items.map(c => c.id === item.id ? item : c) : [...layout.items, item];
  save(items, editing.revision);
};

async function save(items, revision) {
  dialog.close();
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
      : "Could not save. Check names, the 64 component and 4,096 LED limits, and disk access.";
  } catch {
    notice.textContent = "Could not reach Web Preview. Changes were not confirmed.";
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
    if (e.button !== 0 || e.target.closest("button")) return;
    handle.setPointerCapture(e.pointerId);
    const next = { ...item };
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
      save(layout.items.map(c => c === item ? next : c), layout.revision);
    };
    handle.onpointercancel = () => {
      handle.onpointermove = null;
      position(node, item);
    };
  };
}

function render() {
  board.replaceChildren();
  views.clear();
  $("#empty").hidden = !!layout.items.length;
  const total = layout.items.reduce((sum, item) => sum + item.count, 0);
  $("#usage").textContent = layout.items.length + " / 64 components  |  " + total + " / 4,096 LEDs";
  for (const item of layout.items) {
    const node = document.createElement("article");
    node.className = item.type;
    node.innerHTML = '<div class="handle"><span></span><button>Edit</button></div><canvas></canvas><div class="grip"></div>';
    node.querySelector("span").textContent = item.name;
    node.querySelector("button").onclick = () => configure(item);
    position(node, item);
    drag(node.querySelector(".handle"), node, item, false);
    drag(node.querySelector(".grip"), node, item, true);
    board.append(node);
    const canvas = node.querySelector("canvas");
    const scale = Math.min(1, 1024 / Math.max(canvas.clientWidth, canvas.clientHeight));
    canvas.width = canvas.clientWidth * scale;
    canvas.height = canvas.clientHeight * scale;
    views.set(item.key, { canvas, item });
  }
  paint();
}

function paint() {
  clearTimeout(expiry);
  let next = Infinity;
  const now = Date.now();
  for (const [key, view] of views) {
    const frame = frames[key];
    const rgb = frame?.until > now ? frame.rgb : null;
    if (rgb) next = Math.min(next, frame.until);
    if (rgb === view.rgb) continue;
    view.rgb = rgb;
    const bytes = rgb && atob(rgb);
    const { canvas, item } = view;
    const ctx = canvas.getContext("2d");
    const { width: w, height: h } = canvas;
    const columns = Math.min(item.count, Math.ceil(Math.sqrt(item.count * 2.5)));
    const size = {
      grid: Math.min(w / columns, h / Math.ceil(item.count / columns)),
      horizontal: Math.min(w / item.count, h),
      vertical: Math.min(h / item.count, w),
      ring: Math.min(w, h) * Math.min(.12, 2.6 / item.count)
    }[item.shape];
    const r = Math.max(.5, size * .4);
    ctx.clearRect(0, 0, w, h);
    leds[key].forEach(({ x, y }, i) => {
      const j = i * 3;
      ctx.fillStyle = bytes
        ? "rgb(" + bytes.charCodeAt(j) + "," + bytes.charCodeAt(j + 1) + "," + bytes.charCodeAt(j + 2) + ")"
        : "#262b37";
      ctx.beginPath();
      ctx.roundRect(x * w - r, y * h - r, 2 * r, 2 * r, item.type === "keyboard" ? r / 4 : r);
      ctx.fill();
    });
  }
  if (next < Infinity) expiry = setTimeout(paint, Math.max(1, next - Date.now()));
}

function disconnect() {
  add.disabled = true;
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
  if (data.types) {
    types = data.types;
    $("#type").replaceChildren(...Object.entries(types).map(([id, t]) => new Option(t.name, id)));
  }
  add.disabled = false;
  connection.className = "online";
  connection.textContent = "Connected";
  frames = data.frames;
  if (data.layout) {
    layout = data.layout;
    leds = data.leds;
    render();
  } else {
    paint();
  }
};
