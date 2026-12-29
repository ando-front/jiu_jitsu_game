// Smoke check of the WebGL build served on http://localhost:8790/ (see
// .claude/skills/webgl-build-lan). Drives headless Chrome over CDP: loads the
// build, waits 45 s, screenshots; as a phone it also taps 開始, holds the stick
// left and taps メニュー.
//
//   node tools/webgl_smoke.mjs <output dir> [desktop|phone]
//
// Writes web_<mode>_N.png and web_<mode>_log.txt (browser console) to the
// output dir. The tap positions follow the on-screen layout in BJJTouchControls
// and the menu button in BJJGameManager.OnGUI: update them when those move.
import { spawn } from "node:child_process";
import { writeFileSync } from "node:fs";
const S = process.argv[2], mode = process.argv[3] || "desktop";
const port = mode === "desktop" ? 9333 : 9334;
const chrome = spawn("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", [
  "--headless=new", `--user-data-dir=${S}/chrome-prof-${mode}`, "--no-first-run", "--disable-extensions",
  "--enable-unsafe-swiftshader", "--use-angle=swiftshader", "--ignore-gpu-blocklist",
  `--remote-debugging-port=${port}`, "--window-size=1100,720", "about:blank"], { stdio: "ignore" });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
await sleep(2500);
const targets = await (await fetch(`http://localhost:${port}/json`)).json();
const ws = new WebSocket(targets.find((t) => t.type === "page").webSocketDebuggerUrl);
await new Promise((r) => (ws.onopen = r));
let id = 0; const pending = new Map(); const logs = [];
ws.onmessage = (m) => {
  const d = JSON.parse(m.data);
  if (d.id && pending.has(d.id)) { pending.get(d.id)(d.result || d.error); pending.delete(d.id); }
  if (d.method === "Runtime.consoleAPICalled") logs.push(d.params.type + ": " + d.params.args.map((a) => a.value ?? a.description ?? "").join(" ").slice(0, 300));
  if (d.method === "Runtime.exceptionThrown") logs.push("EXC: " + JSON.stringify(d.params.exceptionDetails).slice(0, 400));
};
const send = (method, params = {}) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const shot = async (name) => { const r = await send("Page.captureScreenshot", { format: "png" }); writeFileSync(`${S}/${name}.png`, Buffer.from(r.data, "base64")); };
const tap = async (x, y, holdMs = 120) => {
  await send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: [{ x, y }] });
  await sleep(holdMs);
  await send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
};
await send("Runtime.enable"); await send("Page.enable");
let W = 1100, H = 720;
if (mode === "phone") {
  W = 844; H = 390;
  await send("Emulation.setDeviceMetricsOverride", { width: W, height: H, deviceScaleFactor: 2, mobile: true, screenOrientation: { type: "landscapePrimary", angle: 90 } });
  await send("Emulation.setTouchEmulationEnabled", { enabled: true, maxTouchPoints: 5 });
  await send("Emulation.setUserAgentOverride", { userAgent: "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1" });
}
await send("Page.navigate", { url: "http://localhost:8790/index.html" });
await sleep(45000);
await shot(`web_${mode}_1`);
if (mode === "phone") {
  // 「開始」: the single big button, bottom-right (virtual 150x66 at 12 margin; scale = 390/470).
  const k = H / 470;
  await tap(W - (12 + 75) * k, H - (12 + 33) * k, 200);
  await sleep(2500);
  await shot("web_phone_2");
  // Stick held left for 2 s.
  const cx = (12 + 62 + 6) * k, cy = H - (12 + 62 + 6) * k;
  await send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: [{ x: cx - 40, y: cy }] });
  await sleep(2200);
  await send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
  await sleep(300);
  await shot("web_phone_3");
  // 「メニュー」: top-left button (virtual 96x40 at 10,8).
  await tap(58 * k, 28 * k, 200);
  await sleep(1500);
  await shot("web_phone_4");
} else {
  await send("Input.dispatchKeyEvent", { type: "keyDown", key: " ", code: "Space", windowsVirtualKeyCode: 32 });
  await sleep(150);
  await send("Input.dispatchKeyEvent", { type: "keyUp", key: " ", code: "Space", windowsVirtualKeyCode: 32 });
  await sleep(2500);
  await shot("web_desktop_2");
}
writeFileSync(`${S}/web_${mode}_log.txt`, logs.join("\n"));
ws.close(); chrome.kill();
process.exit(0);
