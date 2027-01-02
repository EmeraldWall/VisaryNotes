// Draws the app icon as launchers show it (design/icon/preview.png) and the store's 512 pixel icon. Needs Playwright.
const fs = require('fs'), path = require('path'), { chromium } = require('playwright');
const folder = path.join(__dirname, '..', '..', 'design', 'icon');
const read = name => fs.readFileSync(path.join(folder, name), 'utf8');
const icon = read('visary-icon.svg'), mono = read('visary-icon-monochrome.svg');
// Launchers show the middle 72 of the 108 units.
const crop = (svg, size) => svg.replace(/width="432" height="432" viewBox="[^"]*"/, `width="${size}" height="${size}" viewBox="18 18 72 72" style="display:block"`);
const masks = { Circle: '50%', Squircle: '38%', 'Rounded square': '22%', Teardrop: '50% 50% 8% 50%', Square: '6%' };
const tile = (svg, size, mask, style = '') => `<div style="width:${size}px;height:${size}px;border-radius:${mask};overflow:hidden;${style}">${crop(svg, size)}</div>`;
const row = (size, svg, style) => `<div class="row">${Object.values(masks).map(m => tile(svg, size, m, style)).join('')}</div>`;
const half = (ground, tint, back) => `<section style="background:${ground}">${row(120, icon)}${row(48, icon)}${row(72, mono.replace(/<path/g, `<path fill="${tint}"`), 'background:' + back)}<div class="row">${['blur(2px)', 'blur(2px) grayscale(1)', 'grayscale(1)'].map(f => tile(icon, 48, masks.Squircle, `filter:${f}`)).join('')}</div></section>`;
(async () => {
  const browser = await chromium.launch(), page = await browser.newPage({ viewport: { width: 760, height: 760 }, deviceScaleFactor: 2 });
  await page.setContent(`<style>body{margin:0}section{padding:20px}.row{display:flex;gap:20px;margin-bottom:16px}</style>${half('#E8E4D8', '#1F5C46', '#D5E8DE')}${half('#1B1E20', '#A9DCC4', '#22372E')}`);
  await page.locator('body').screenshot({ path: path.join(folder, 'preview.png') });
  const store = await browser.newPage({ viewport: { width: 512, height: 512 } });
  await store.setContent(`<body style="margin:0">${crop(icon, 512)}`);
  await store.screenshot({ path: path.join(folder, 'store-512.png') });
  await browser.close();
})();
