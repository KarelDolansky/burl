// Renders design/icon.svg to the PNG and ICO files of the app (docs/design.md, Icon). Run: pnpm icons
import { Buffer } from 'node:buffer';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from '@playwright/test';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../..');
const output = path.join(root, 'src/Burl.Host/Assets');
const icoSizes = [16, 24, 32, 48, 64, 256];
const pngSizes = [48, 256, 512];

/** An ICO file whose images are PNGs (supported since Windows Vista). */
function ico(images) {
  const header = Buffer.alloc(6 + 16 * images.length);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(images.length, 4);
  let offset = header.length;
  images.forEach(({ size, png }, index) => {
    const entry = 6 + 16 * index;
    header.writeUInt8(size >= 256 ? 0 : size, entry);
    header.writeUInt8(size >= 256 ? 0 : size, entry + 1);
    header.writeUInt16LE(1, entry + 4);
    header.writeUInt16LE(32, entry + 6);
    header.writeUInt32LE(png.length, entry + 8);
    header.writeUInt32LE(offset, entry + 12);
    offset += png.length;
  });
  return Buffer.concat([header, ...images.map(({ png }) => png)]);
}

const svg = await readFile(path.join(root, 'design/icon.svg'), 'utf8');
const browser = await chromium.launch();
try {
  const page = await browser.newPage({ deviceScaleFactor: 1 });
  const render = async (size) => {
    await page.setViewportSize({ width: size, height: size });
    await page.setContent(
      `<!doctype html><style>html,body{margin:0;background:transparent}svg{display:block;width:100vw;height:100vh}</style>${svg}`,
    );
    return page.screenshot({ omitBackground: true });
  };
  await mkdir(output, { recursive: true });
  const images = [];
  for (const size of [...new Set([...icoSizes, ...pngSizes])].sort((a, b) => a - b)) {
    const png = await render(size);
    if (icoSizes.includes(size)) {
      images.push({ size, png });
    }
    if (pngSizes.includes(size)) {
      await writeFile(path.join(output, `burl-${String(size)}.png`), png);
    }
  }
  await writeFile(path.join(output, 'burl.ico'), ico(images));
} finally {
  await browser.close();
}
