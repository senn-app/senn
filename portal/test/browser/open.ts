// Opens the built page in a real browser, from a file, as a double click does.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { after } from 'node:test';
import playwright from 'playwright';
import type { Browser, BrowserContextOptions, Page } from 'playwright';
import { putData } from '../../block.ts';
import { buildOwn, buildPage, dataFiles } from '../../build.ts';
import { file, strange } from '../files.ts';

export const browsers = ['chromium', 'firefox', 'webkit'] as const;
export type BrowserName = typeof browsers[number];

const folder = mkdtempSync(join(tmpdir(), 'senn-portal-'));
const started = new Map<BrowserName, Promise<Browser>>();
after(async () => {
  for (const browser of started.values()) {
    await (await browser).close();
  }
  rmSync(folder, { recursive: true });
});
const start = (name: BrowserName): Promise<Browser> => {
  const browser = started.get(name) ?? playwright[name].launch();
  started.set(name, browser);
  return browser;
};

const all = buildPage(dataFiles());
const one = buildPage(['quiet-week']);
let made = 0;
const write = (html: string | Uint8Array): string => {
  const path = join(folder, `${made++}.html`);
  writeFileSync(path, html);
  return pathToFileURL(path).href;
};
const allAt = all.then(write);
// Only for the file that is not in the public page.
const strangeAt = buildPage(dataFiles(), strange).then(write);

export interface Opened {
  page: Page;
  // What went wrong so far: a refusal of the page's rule, an error, or something that was asked for from outside.
  wrong: string[];
  // Closes the page, and fails when something went wrong.
  done: () => Promise<void>;
}

// `before` runs before the scripts of the page do.
const openAt = async (url: string, browser: BrowserName, options: BrowserContextOptions, before?: () => void): Promise<Opened> => {
  const context = await (await start(browser)).newContext({ viewport: { width: 390, height: 844 }, reducedMotion: 'reduce', ...options });
  const page = await context.newPage();
  if (before) {
    await page.addInitScript(before);
  }
  page.setDefaultTimeout(5000);
  const wrong: string[] = [];
  page.on('console', message => wrong.push(`${message.type()}: ${message.text()}`));
  page.on('pageerror', error => wrong.push(`error: ${error.message}`));
  page.on('request', request => {
    // A browser asks a server for this one by itself.
    if (request.url() !== url && !request.url().endsWith('/favicon.ico') && !request.url().startsWith('data:')) {
      wrong.push(`asked for ${request.url()}`);
    }
  });
  await page.goto(url);
  if (options.javaScriptEnabled !== false) {
    await page.evaluate(() => document.fonts.ready.then(() => undefined));
  }
  return {
    page,
    wrong,
    done: async () => {
      await context.close();
      assert.deepEqual(wrong, []);
    },
  };
};

export const openFile = async (name: string, browser: BrowserName = 'chromium', options: BrowserContextOptions = {}): Promise<Opened> =>
  openAt(`${await (Object.hasOwn(strange, name) ? strangeAt : allAt)}?data=${encodeURIComponent(name)}`, browser, options);
// The page that `node build.ts` makes, with any name in the address.
export const openPublic = async (name: string): Promise<Opened> => openAt(`${await allAt}?data=${encodeURIComponent(name)}`, 'chromium', {});

// The page for somebody's own server, with a file as Senn would put it in. Without one it is as it stands in the repository.
const own = buildOwn();
export const openOwn = async (data?: unknown, options: BrowserContextOptions = {}, browser: BrowserName = 'chromium'): Promise<Opened> =>
  openAt(write(data === undefined ? await own : putData(await own, data)), browser, options);

// The same page after `senn view --html > page.html` in the Windows PowerShell that comes with Windows. It reads what comes from a
// server in an old code page, here number 850, and writes each line anew as UTF-16, with a mark at the start.
export const openFromPowerShell = async (data: unknown, browser: BrowserName): Promise<Opened> => {
  const read = [...Buffer.from(putData(await own, data))].map(byte => byte < 128 ? String.fromCharCode(byte) : codePage850[byte - 128]).join('');
  return openAt(write(Buffer.from(`\ufeff${read.replaceAll('\n', '\r\n')}`, 'utf16le')), browser, {});
};
const codePage850 = 'ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜø£Ø×ƒáíóúñÑªº¿®¬½¼¡«»░▒▓│┤ÁÂÀ©╣║╗╝¢¥┐└┴┬├─┼ãÃ╚╔╩╦╠═╬¤ðÐÊËÈıÍÎÏ┘┌█▄¦Ì▀ÓßÔÒõÕµþÞÚÛÙýÝ¯´\u00ad±‗¾¶§÷¸°¨·¹³²■\u00a0';

// The own page with data in it, after somebody or something changed the text of the file.
export const openChanged = async (change: (page: string) => string, browser: BrowserName, options: BrowserContextOptions = {}): Promise<Opened> =>
  openAt(write(change(putData(await own, file('own-server')))), browser, options);

// The same page cut at many places, one after the other in one browser page. Gives what the body says at each cut.
export const cutTexts = async (html: string, cuts: readonly number[], browser: BrowserName): Promise<string[]> => {
  const context = await (await start(browser)).newContext({ viewport: { width: 390, height: 844 }, reducedMotion: 'reduce' });
  const page = await context.newPage();
  page.setDefaultTimeout(5000);
  const texts: string[] = [];
  for (const cut of cuts) {
    await page.goto(write(html.slice(0, cut)));
    texts.push((await page.locator('body').innerText()).trim());
  }
  await context.close();
  return texts;
};

// Both pages, each as slow as a bad line sends them: in pieces, with a break after each. Gives every text that stood in the body
// meanwhile, and what a screen reader would have been told to say.
export const openSlowly = async (browser: BrowserName): Promise<string[]> => {
  const seen: string[] = [];
  for (const html of [await all, putData(await own, file('own-server'))]) {
    const cuts = [0, 300, html.indexOf('<main'), html.indexOf('id="files">') + 500, html.lastIndexOf('<script>') + 9000, html.lastIndexOf('</script>'), html.length];
    const server = createServer((_, answer) => {
      answer.writeHead(200, { 'content-type': 'text/html' });
      cuts.forEach((cut, i) => setTimeout(() => i + 1 < cuts.length ? answer.write(html.slice(cut, cuts[i + 1])) : answer.end(), 250 * i));
    });
    await new Promise<void>(ready => server.listen(0, '127.0.0.1', ready));
    const { port } = server.address() as AddressInfo;
    const { page, done } = await openAt(`http://127.0.0.1:${port}/`, browser, {}, () => {
      const texts = new Set<string>();
      Object.assign(window, { texts });
      new MutationObserver(() => texts.add(document.body?.innerText ?? '')).observe(document, { childList: true, subtree: true, characterData: true });
    });
    seen.push(...await page.evaluate(() => [...(window as unknown as { texts: Set<string> }).texts]), await page.locator('body').ariaSnapshot());
    await done();
    server.closeAllConnections();
    server.close();
  }
  return seen;
};

// Both pages in a browser that is too old. `before` takes away what it does not have. Without it, the big script does not parse there.
export const openOld = async (browser: BrowserName, before?: () => void): Promise<Opened[]> => {
  const opened: Opened[] = [];
  for (const page of [await all, putData(await own, file('own-server'))]) {
    opened.push(await openAt(write(before ? page : withoutParsing(page)), browser, {}, before));
  }
  return opened;
};
const withoutParsing = (page: string): string => {
  const big = [...page.matchAll(/<script>([^]*?)<\/script>/g)][1]?.[1];
  assert.ok(big);
  // A script that the rule of the page does not name would not even be read.
  const hash = (text: string): string => createHash('sha256').update(text).digest('base64');
  const other = `${big}\n/(?<!/`;
  return page.replace(big, () => other).replace(hash(big), () => hash(other));
};

// The page with a file that is not in data/.
export const openData = (data: unknown, options: BrowserContextOptions = {}): Promise<Opened> => openText(JSON.stringify(data), options);
export const openText = async (data: string, options: BrowserContextOptions = {}): Promise<Opened> => {
  const json = `{"made":${data.replaceAll('<', '\\u003c')}}`;
  return openAt(write((await one).replace(/(id="files">)[^<]*/, (_, before: string) => before + json)), 'chromium', options);
};

export const tap = (page: Page, id: string): Promise<void> => page.locator(`[id="${id}"]`).click();
// On the phone one part is there at a time. At the desk all parts are there already, and nothing needs to be done.
export const toPart = async (page: Page, part: 'question' | 'worth' | 'map' | 'numbers'): Promise<void> => {
  if (!(await page.locator('.bottom-bar').isVisible())) {
    return;
  }
  if (await page.evaluate(() => document.body.dataset.part) === part) {
    return;
  }
  const link = page.locator(`.bottom-bar a[href="#${part}"]`);
  if (await link.count() === 0) {
    return;
  }
  await link.click();
  await page.waitForFunction(one => document.body.dataset.part === one, part);
};
export const button = (page: Page, name: string, inside = '#page'): Promise<void> => page.locator(inside).getByRole('button', { name, exact: true }).first().click();
export const textsIn = (page: Page, selector: string): Promise<string[]> =>
  page.locator(selector).evaluateAll(nodes => nodes.map(node => (node.textContent ?? '').replace(/\s+/g, ' ').trim()));
export const focus = (page: Page): Promise<string> => page.evaluate(() => document.activeElement?.id ?? '');
export const numbers = (page: Page): Promise<string[]> => textsIn(page, '.number');
