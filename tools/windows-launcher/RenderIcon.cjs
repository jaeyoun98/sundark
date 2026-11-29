// Rasterize the upstream SVG at each Windows icon size without redrawing the brand.
const fs = require("node:fs");
const path = require("node:path");
const { chromium } = require("@playwright/test");

(async () => {
  const assets = path.join(__dirname, "icon-assets");
  fs.mkdirSync(assets, { recursive: true });
  const svg = fs.readFileSync(path.join(__dirname, "Sundark.svg"), "utf8");
  const browser = await chromium.launch({ channel: "chrome", headless: true });
  try {
    const page = await browser.newPage({ deviceScaleFactor: 1 });
    for (const size of [16, 24, 32, 48, 64, 128, 256]) {
      await page.setViewportSize({ width: size, height: size });
      await page.setContent(`<style>html,body{margin:0;padding:0;background:transparent}svg{display:block;width:${size}px;height:${size}px}</style>${svg}`);
      await page.screenshot({ path: path.join(assets, `sundark-${size}.png`), omitBackground: true });
    }
  } finally { await browser.close(); }
  console.log("Rendered upstream SVG at 7 Windows icon sizes.");
})().catch(error => { console.error(error); process.exitCode = 1; });
