// Renders every Pose Lab scene from several cameras with real WebGL, for
// reviewing poses without opening a browser:
//   npm run lab:build && node tools/lab_shots.mjs [outDir]
// Needs Playwright with Chromium available (not a project dependency).
import { createRequire } from "node:module";
const { chromium } = createRequire(import.meta.url)("playwright");
import * as path from "node:path";
import * as fs from "node:fs";
import { pathToFileURL } from "node:url";

const outDir = path.resolve(process.argv[2] ?? "tools/preview");
fs.mkdirSync(outDir, { recursive: true });
const page0 = pathToFileURL(path.resolve("dist-lab/lab.html")).href;
const browser = await chromium.launch({ args: ["--use-gl=angle", "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--ignore-gpu-blocklist"] });
const page = await browser.newPage({ viewport: { width: 1180, height: 620 } });
page.on("pageerror", (e) => console.error("pageerror:", e.message));
await page.goto(page0);
await page.waitForFunction(() => window.__lab !== undefined);
const scenes = await page.evaluate(() => window.__lab.scenes);
const canvas = page.locator("#view");
for (const id of scenes) {
  for (const cam of ["game", "side", "top"]) {
    await page.evaluate(([i, c]) => window.__lab.show(i, c, 2000), [id, cam]);
    await canvas.screenshot({ path: path.join(outDir, `${id}__${cam}.png`) });
  }
}
await page.screenshot({ path: path.join(outDir, "_page.png") });
await browser.close();
console.log(`wrote ${scenes.length * 3 + 1} images to ${outDir}`);
