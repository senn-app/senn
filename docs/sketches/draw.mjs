// Makes the picture beside each sketch, with Excalidraw's own export and no browser.
// How to run it is in README.md, in this folder. It is no part of the build.
import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { JSDOM } from 'jsdom';
import { Resvg } from '@resvg/resvg-js';

const here = dirname(fileURLToPath(import.meta.url));
const fontFile = join(dirname(createRequire(import.meta.url).resolve('@excalidraw/utils')), 'assets/Excalifont.ttf');

// Excalidraw draws into a page. This one is made up and empty.
const { window } = new JSDOM('<!doctype html>', { url: 'https://localhost/' });
Object.assign(globalThis, { window, document: window.document });
const { exportScene } = await import('@excalidraw/utils');

for (const file of readdirSync(here).filter(f => f.endsWith('.excalidraw'))) {
    const data = JSON.parse(readFileSync(join(here, file), 'utf8'));
    const svg = await exportScene({ type: 'svg', data, config: { padding: 24, skipInliningFonts: true, environment: { document: window.document } } });
    const picture = new Resvg(svg.outerHTML, {
        fitTo: { mode: 'zoom', value: 2 },
        font: { fontFiles: [fontFile], loadSystemFonts: false, defaultFontFamily: 'Excalifont' },
    }).render();
    const png = file.replace('.excalidraw', '.png');
    writeFileSync(join(here, png), picture.asPng());
    console.log(`${png}: ${picture.width} x ${picture.height}`);
}
window.close();
