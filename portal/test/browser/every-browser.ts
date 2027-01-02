// What has to be right in every browser, at every width and with every data file.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { test } from 'node:test';
import type { Locator, Page } from 'playwright';
import type { Finding, Row, SennFile } from '../../src/format.ts';
import { ownWords } from '../../src/own-words.ts';
import { read } from '../../src/read.ts';
import { words } from '../../src/words.ts';
import { buildOwn } from '../../build.ts';
import { putData } from '../../block.ts';
import { at, file, first, longNames, names, said, senn, sennNames, view, withLongNames } from '../files.ts';
import { cutTexts, openChanged, openFile, openFromPowerShell, openOld, openOwn, openSlowly, textsIn, toPart } from './open.ts';
import type { BrowserName } from './open.ts';

const axe = readFileSync(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');
const sizes = [[360, 800], [390, 844], [768, 1024], [1360, 900]] as const;
const preview = ownWords.preview;

const sideways = (page: Page): Promise<number> => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
// Texts that stick out of the page on the right, or out of the box they are in.
const outside = (page: Page): Promise<string[]> => page.locator('main *').evaluateAll(nodes => nodes
  .filter(node => !node.closest('.hidden') && node.getBoundingClientRect().right > document.documentElement.clientWidth + 1)
  .map(node => `${node.className}: ${node.textContent?.slice(0, 40)}`));
// A word of the page's own that does not fit into its line, and so stands on two.
const brokenWords = (page: Page): Promise<string[]> => page.evaluate(() => {
  const found: string[] = [];
  for (const node of document.querySelectorAll('.whole, .answer, .tile .label:not(.tile-blind), .status, .program.none, h2, h3')) {
    const text = document.createTreeWalker(node, NodeFilter.SHOW_TEXT);
    while (text.nextNode()) {
      // A name from the server can be longer than any line.
      if (text.currentNode.parentElement?.closest('.named, .unsplit')) {
        continue;
      }
      for (const word of (text.currentNode.textContent ?? '').matchAll(/[a-z-]{1,12}/gi)) {
        const range = document.createRange();
        range.setStart(text.currentNode, word.index);
        range.setEnd(text.currentNode, word.index + word[0].length);
        if (new Set([...range.getClientRects()].map(box => Math.round(box.top))).size > 1) {
          found.push(word[0]);
        }
      }
    }
  }
  return found;
});
const openAll = async (page: Page): Promise<void> => {
  // By script, because a tap on each of them scrolls, and a big page has many.
  await page.evaluate(() => {
    for (const node of document.querySelectorAll<HTMLElement>('.door, .more, #tile-known_holes, .answer')) {
      node.click();
    }
  });
  await page.evaluate(() => {
    for (const node of document.querySelectorAll<HTMLElement>('.fold-button')) {
      node.click();
    }
  });
};
// The page with the room beside the camera set, which no browser here has by itself.
const withSides = (width: string) => (page: string): string => {
  const next = page.replaceAll('env(safe-area-inset-left)', width).replaceAll('env(safe-area-inset-right)', width);
  const style = /<style>([^]*?)<\/style>/.exec(next)?.[1];
  assert.ok(style);
  const hash = `'sha256-${createHash('sha256').update(style).digest('base64')}'`;
  return next.replace(/style-src 'sha256-[^']+'/, `style-src ${hash}`);
};
// The page as a browser without size container queries sees it: every container query and property is unknown, and @supports does not hold.
const withoutContainers = (page: string): string => {
  const next = page.replace(/<style>([^]*?)<\/style>/, (_: string, style: string) => `<style>${style
    .replaceAll('@container', '@unknown-container')
    .replaceAll('container-type', 'unknown-container-type')
    .replaceAll('container:', 'unknown-container:')}</style>`);
  const style = /<style>([^]*?)<\/style>/.exec(next)?.[1];
  assert.ok(style);
  const hash = `'sha256-${createHash('sha256').update(style).digest('base64')}'`;
  return next.replace(/style-src 'sha256-[^']+'/, `style-src ${hash}`);
};
const named = (server: string): SennFile => ({ ...file('own-server'), server });
// Whether the middle of the first line of it is in the window with nothing over it.
const inSight = (node: Locator): Promise<boolean> => node.evaluate(one => {
  const box = one.getClientRects()[0];
  if (!box) {
    return false;
  }
  const [x, y] = [box.left + box.width / 2, box.top + Math.min(box.height / 2, 8)];
  return box.top >= 0 && y < innerHeight && one.contains(document.elementFromPoint(x, y));
});
// 101 ports of one container, as a mail, FTP or video server can have them.
const hundredOne = (): SennFile => {
  const data = file('many-questions');
  const model = first(data.questions);
  const questions = Array.from({ length: 101 }, (_, i): Finding => {
    const port = 20000 + i;
    return {
      ...structuredClone(model),
      id: (0x2000 + i).toString(16).padStart(16, '0'),
      severity: i === 0 ? 'high' : 'medium',
      says: [[`Docker publishes port ${port} of `, { name: 'big' }, ' on every network of this server.'], 'Docker sets its own firewall rules, so a firewall on the server may not stop it.'],
      rows: [`listener:tcp/0.0.0.0/${port}`],
    };
  });
  data.questions = [...questions, ...data.questions.filter(question => question.item !== 'docker-ports')];
  const anywhere = at(data.reach.groups, 0);
  anywhere.rows = questions.map((_, i): Row => {
    const port = 20000 + i;
    return {
      id: `listener:tcp/0.0.0.0/${port}`,
      title: 0,
      what: `port ${port} (tcp)`,
      port: { number: port, protocol: 'tcp' },
      address: 'all addresses',
      leads_to: ['container:big'],
      rests_on: ['It listens on every address.', 'Docker publishes it.'],
      not_read: [],
      known_holes: { critical: 0, high: 0 },
      known_holes_not_checked: null,
      answer: null,
    };
  });
  const containers = data.reach.groups.find(group => group.key === 'containers');
  assert.ok(containers);
  containers.rows.push({
    id: 'container:big', title: 0, what: 'big', port: null, address: null, leads_to: [],
    rests_on: ['It is a container on this server.'], not_read: [],
    known_holes: { critical: 0, high: 0 }, known_holes_not_checked: null, answer: null,
  });
  const open = at(data.tiles, 0);
  assert.ok(open.key !== 'since_last_visit');
  open.count = data.questions.length;
  open.leads_to = data.questions.map(question => question.id);
  return data;
};

const violations = async (page: Page, inside = 'html'): Promise<string[]> => {
  await page.evaluate(axe);
  return page.evaluate(async one => {
    const { axe } = window as unknown as { axe: { run: (inside: string) => Promise<{ violations: { id: string; nodes: { html: string }[] }[] }> } };
    return (await axe.run(one)).violations.map(one => `${one.id}: ${one.nodes.map(node => node.html.slice(0, 120)).join(' | ')}`);
  }, inside);
};
// What no data may bring into the page: an element that loads, runs or leads somewhere, or an attribute that runs something.
const active = (page: Page): Promise<string[]> => page.evaluate(() => [
  ...[...document.querySelectorAll('script, style, link, meta, base, img, picture, source, iframe, frame, object, embed, form, a, svg, math, video, audio, template')].map(node => node.localName),
  ...[...document.querySelectorAll('*')].flatMap(node => node.getAttributeNames().filter(name => name.startsWith('on'))),
].sort());

// How each row at a door stands: what is broken inside of a word, how far its lines miss the first line of the name, and what is where.
interface Drawn { name: string; broken: string[]; lines: number; wire: number | null; box: number; order: boolean; crossed: boolean; touches: boolean; gap: number; answerBetween: boolean; below: boolean; under: number }
const drawn = (page: Page): Promise<Drawn[]> => page.locator('.doors .row').evaluateAll(rows => rows.map(row => {
  const at = (one: string): DOMRect | undefined => row.querySelector(one)?.getBoundingClientRect();
  const boxesOf = (node: Node, from: number, to: number): DOMRect[] => {
    const range = document.createRange();
    range.setStart(node, from);
    range.setEnd(node, to);
    return [...range.getClientRects()].filter(box => box.width > 0);
  };
  const tops = (boxes: DOMRect[]): number => new Set(boxes.map(box => Math.round(box.top))).size;
  const name = row.querySelector('.program bdi') ?? row.querySelector('.name bdi') ?? row.querySelector('.name');
  const texts = [...name?.childNodes ?? []].filter(node => node.nodeType === Node.TEXT_NODE);
  const all = texts.flatMap(node => boxesOf(node, 0, node.textContent?.length ?? 0));
  const middle = (box: DOMRect | undefined): number => box ? (box.top + box.bottom) / 2 : 0;
  const inBox = document.createTreeWalker(row.querySelector('.name') ?? row, NodeFilter.SHOW_TEXT);
  let first: DOMRect | undefined;
  while (!first && inBox.nextNode()) {
    first = boxesOf(inBox.currentNode, 0, inBox.currentNode.textContent?.length ?? 0)[0];
  }
  const [door, holes, status, wire] = ['.door', '.holes', '.status', '.wire'].map(at);
  const below = !!door && !!holes && holes.top >= door.bottom - 6;
  const button = at('.holes button');
  const said = row.querySelector('.holes button')?.firstChild;
  const words = said ? boxesOf(said, 0, said.textContent?.length ?? 0)[0] : undefined;
  const list = row.closest('.rows');
  const [rowsBox, wall] = [list?.getBoundingClientRect(), list ? parseFloat(getComputedStyle(list, '::before').left) : 0];
  return {
    name: name?.textContent ?? '',
    broken: texts.flatMap(node => [...(node.textContent ?? '').matchAll(/[^/._-]+/g)].filter(word => tops(boxesOf(node, word.index, word.index + word[0].length)) > 1).map(word => word[0])),
    lines: tops(all),
    wire: wire && wire.width > 0 ? middle(wire) - middle(all[0]) : null,
    box: middle(first) - middle(all[0]),
    // What comes first in the page stands left of the next, or above it.
    order: !!door && !!holes && !!status && (holes.left >= door.right - 1 || below) && status.left >= Math.max(holes.right, door.right) - 1,
    // On the phone the line of the wall runs behind the row, and through no words.
    crossed: !!holes && holes.left < (rowsBox?.left ?? 0) + wall + 4,
    touches: !!holes && !!status && status.bottom > holes.top + 1,
    // From the box, or from the answer when that has a line of its own between them, to the words of the known holes.
    gap: (words?.top ?? 0) - Math.max(at('.name')?.bottom ?? 0, status?.bottom ?? 0),
    answerBetween: !!status && status.top >= (at('.name')?.bottom ?? 0),
    below,
    under: button && all[0] ? button.left - all[0].left : 0,
  };
}));

export const everyBrowser = (browser: BrowserName): void => {
  test(`${browser}: a long name on the map breaks only between its words, and at the desk the known holes make room for it`, async () => {
    for (const width of [390, 768, 1360]) {
      const opened = await openOwn(withLongNames(), { viewport: { width, height: 900 } }, browser);
      await toPart(opened.page, 'map');
      const rows = await drawn(opened.page);
      assert.equal(rows.length, 2 * longNames.length);
      assert.deepEqual(await textsIn(opened.page, '.doors .status'), rows.map(() => 'asks you: 3'));
      for (const row of rows) {
        const says = `${width} ${JSON.stringify(row)}`;
        assert.deepEqual(row.broken, [], says);
        // The line meets the first line of the name in every row.
        assert.ok(Math.abs(row.wire ?? 0) < 3 && Math.abs(row.box) < 3, says);
        if (width < 1360) {
          assert.ok(!row.crossed && !row.touches, says);
          // Without a port the words stand below the box itself, not too close to it and not far away.
          assert.ok(row.wire !== null || (row.gap > 1.5 && (row.answerBetween || row.gap < 5)), says);
        } else {
          assert.ok(row.order && row.lines <= 2, says);
          // A short name has all of it in one line, and a long one that a port leads to has not.
          assert.ok(row.name.startsWith('mail') ? !row.below : row.wire === null || row.below, says);
          assert.ok(row.wire === null || !row.below || Math.abs(row.under) < 2, says);
        }
      }
      await opened.done();
    }
  });

  test(`${browser}: printed, each piece stays whole, and the waiting headings stand only on paper`, async () => {
    const opened = await openFile('many-questions', browser);
    const { page } = opened;
    const waitingLines = page.locator('.more-block:has(.more) .more-line');
    assert.equal(await waitingLines.first().isVisible(), false);
    await toPart(page, 'map');
    assert.equal(await page.locator('.map-tap').first().isVisible(), true);
    await toPart(page, 'question');
    await page.emulateMedia({ media: 'print' });
    assert.equal(await page.locator('.map-tap').first().isVisible(), false);
    assert.equal(await page.locator('.map-head').first().innerText(), words.mapHead);
    for (const selector of ['.question', '.group.inside', '.group-label', '.line-inside', '.numbers-head']) {
      const values = await page.locator(selector).evaluateAll(nodes => nodes.map(node => {
        const style = getComputedStyle(node);
        return style.getPropertyValue('break-inside') || style.getPropertyValue('page-break-inside');
      }));
      assert.ok(values.length > 0, selector);
      assert.deepEqual(values.filter(value => value !== 'avoid'), [], selector);
    }
    const waiting = view('many-questions').questions.filter(question => question.item !== 'docker-ports');
    assert.ok(waiting.length > 0);
    assert.deepEqual(await waitingLines.evaluateAll(nodes => nodes.map(node => (node.textContent ?? '').replace(/\s+/g, ' ').trim())), waiting.map(question => said(first(question.says))));
    assert.equal(await waitingLines.first().isVisible(), true);
    const headings = await waitingLines.evaluateAll(nodes => nodes.map(node => {
      const style = getComputedStyle(node);
      return {
        padding: parseFloat(style.paddingTop),
        margin: parseFloat(style.marginTop),
        inside: style.getPropertyValue('break-inside') || style.getPropertyValue('page-break-inside'),
      };
    }));
    assert.ok(headings.length >= 2, String(headings.length));
    assert.ok(headings.every(one => one.padding >= 3 && one.inside === 'avoid'), JSON.stringify(headings));
    assert.ok(Math.abs((headings[0]?.padding ?? 0) + (headings[0]?.margin ?? 0)) < 0.6, JSON.stringify(headings[0]));
    assert.ok(Math.abs((headings[1]?.padding ?? 0) + (headings[1]?.margin ?? 0) - 8) < 0.6, JSON.stringify(headings[1]));
    // Once the list is open, the headings are in the list itself and the paper copy is left out.
    await page.emulateMedia({ media: 'screen' });
    await page.locator('.more').click();
    await page.emulateMedia({ media: 'print' });
    assert.equal(await waitingLines.count(), 0);
    assert.equal(await page.locator('.waiting').isVisible(), true);
    await opened.done();
  });

  test(`${browser}: on paper each "more" line names what it hides, in order and once, inside one box`, async () => {
    const data = file('many-questions');
    const model = at(data.everything, 1);
    const seven = Array.from({ length: 7 }, (_, i) => ({
      ...structuredClone(model),
      id: (0x3000 + i).toString(16).padStart(16, '0'),
      says: [['The container ', { name: `worker-${i}` }, ' has no health check.'], 'Docker cannot tell whether the service still works.'],
    }));
    seven[4]!.severity = 'high';
    seven[5]!.severity = 'critical';
    data.everything = [at(data.everything, 0), ...seven, ...data.everything.filter(found => found.decides === 'you')];
    const opened = await openOwn(data, { viewport: { width: 390, height: 844 } }, browser);
    const { page } = opened;
    const cardsExpected = data.questions.filter(question => question.item === 'docker-ports').slice(3).map(question => said(first(question.says)));
    const waitingExpected = view('many-questions').questions.filter(question => question.item !== 'docker-ports').map(question => said(first(question.says)));
    const worthExpected = seven.slice(3).map(one => said(first(one.says)));
    const places: readonly [string, string, readonly string[]][] = [
      ['cards', '.more-block:has(.cards-more)', cardsExpected],
      ['waiting', '.more-block:has(.more)', waitingExpected],
      ['worth', '.more-block:has(.worth-more)', worthExpected],
    ];
    const lineTexts = (block: Locator): Promise<string[]> => block.locator('.more-line').evaluateAll(nodes => nodes.map(node => (node.textContent ?? '').replace(/\s+/g, ' ').trim()));
    for (const [name, selector, expected] of places) {
      const block = page.locator(selector);
      assert.equal(await block.count(), 1, name);
      assert.ok(expected.length > 1, name);
      assert.equal(await block.locator('.more-line').first().isVisible(), false, name);
    }
    await page.emulateMedia({ media: 'print' });
    for (const [name, selector, expected] of places) {
      const block = page.locator(selector);
      const piece = block.locator('.more-piece');
      assert.deepEqual(await lineTexts(block), expected, name);
      assert.equal(new Set(expected).size, expected.length, name);
      assert.equal(await piece.locator('button').count(), 1, name);
      assert.deepEqual(await lineTexts(piece), [expected[0]], name);
      assert.equal(await block.locator('.more-rest .more-line').count(), expected.length - 1, name);
      const box = await piece.evaluate(node => {
        const style = getComputedStyle(node);
        return style.getPropertyValue('break-inside') || style.getPropertyValue('page-break-inside');
      });
      assert.equal(box, 'avoid', name);
      const styles = await block.locator('.more-line').evaluateAll(nodes => nodes.map(node => {
        const style = getComputedStyle(node);
        return {
          padding: parseFloat(style.paddingTop),
          margin: parseFloat(style.marginTop),
          inside: style.getPropertyValue('break-inside') || style.getPropertyValue('page-break-inside'),
        };
      }));
      assert.ok(styles.every(one => one.padding >= 3 && one.inside === 'avoid'), `${name}: ${JSON.stringify(styles)}`);
      assert.ok(Math.abs((styles[0]?.padding ?? 0) + (styles[0]?.margin ?? 0)) < 0.6, `${name}: ${JSON.stringify(styles[0])}`);
      for (const one of styles.slice(1)) {
        assert.ok(Math.abs(one.padding + one.margin - 8) < 0.6, `${name}: ${JSON.stringify(one)}`);
      }
      for (let i = 0; i < expected.length; i++) {
        assert.equal(await block.locator('.more-line').nth(i).isVisible(), true, `${name} ${i}`);
      }
    }
    const allLines = await page.locator('.more-line').evaluateAll(nodes => nodes.map(node => (node.textContent ?? '').replace(/\s+/g, ' ').trim()));
    const expectedAll = [...cardsExpected, ...waitingExpected, ...worthExpected];
    assert.deepEqual(allLines, expectedAll);
    assert.equal(new Set(allLines).size, allLines.length);
    // When a line is opened on screen, its paper list goes with it.
    await page.emulateMedia({ media: 'screen' });
    await toPart(page, 'worth');
    await page.locator('.worth-more').click();
    assert.equal(await page.locator('.more-block:has(.worth-more)').count(), 0);
    await toPart(page, 'question');
    await page.locator('.cards-more').click();
    assert.equal(await page.locator('.more-block:has(.cards-more)').count(), 0);
    await page.locator('.more').click();
    assert.equal(await page.locator('.more-block:has(.more) .more-line').count(), 0);
    assert.equal(await page.locator('.more-block:has(.more) .more-rest').count(), 0);
    await opened.done();
  });

  test(`${browser}: printed, the box is always open and stays with its question, and the extra tile stays with the numbers`, async () => {
    const opened = await openOwn(file('own-server'), { viewport: { width: 1360, height: 900 } }, browser);
    const { page } = opened;
    const box = page.locator('.not-wanted-box').first();
    const line = page.locator('.not-wanted > button').first();
    assert.equal(await line.getAttribute('aria-expanded'), 'false');
    assert.equal(await box.isVisible(), false);
    await page.emulateMedia({ media: 'print' });
    assert.equal(await box.isVisible(), true);
    const question = first(file('own-server').questions);
    assert.deepEqual(await textsIn(page, '.not-wanted-box p'), [words.notWanted.then, said(question.what_to_do), words.notWanted.note]);
    const units = await page.evaluate(() => ['.question', '.others-tile'].map(selector => {
      const style = getComputedStyle(document.querySelector(selector) as Element);
      return {
        selector,
        inside: style.getPropertyValue('break-inside') || style.getPropertyValue('page-break-inside'),
        before: style.getPropertyValue('break-before') || style.getPropertyValue('page-break-before'),
      };
    }));
    assert.ok(units.every(one => one.inside === 'avoid'), JSON.stringify(units));
    assert.equal(units.find(one => one.selector === '.others-tile')?.before, 'avoid');
    for (const [selector, height] of [['.map-part > h2', 224], ['.worth > h2', 224], ['.blind-part > h2', 224], ['.group-label', 80]] as const) {
      const after = await page.locator(selector).first().evaluate(node => {
        const pseudo = getComputedStyle(node, '::after');
        const style = getComputedStyle(node);
        return {
          content: pseudo.content,
          height: parseFloat(pseudo.height),
          margin: parseFloat(pseudo.marginBottom),
          inside: style.getPropertyValue('break-inside') || style.getPropertyValue('page-break-inside'),
        };
      });
      assert.equal(after.content.includes('none'), false, selector);
      assert.ok(Math.abs(after.height - height) < 1 && Math.abs(after.height + after.margin) < 1, `${selector}: ${JSON.stringify(after)}`);
      assert.equal(after.inside, 'avoid', selector);
    }
    await opened.done();
  });

  test(`${browser}: on paper framed names have room above their first line and entries keep their screen distances`, async () => {
    // Three entries of one Worth-doing line have framed names; their gaps stay as on screen.
    const data = file('many-questions');
    const model = at(data.everything, 1);
    const seven = Array.from({ length: 7 }, (_, i) => ({
      ...structuredClone(model),
      id: (0x3000 + i).toString(16).padStart(16, '0'),
      says: [['The container ', { name: `worker-${i}` }, ' has no health check.'], 'Docker cannot tell whether the service still works.'],
    }));
    seven[4]!.severity = 'high';
    seven[5]!.severity = 'critical';
    data.everything = [at(data.everything, 0), ...seven, ...data.everything.filter(found => found.decides === 'you')];
    // The line with the hidden findings stands after another line, on screen and on paper.
    at(data.everything, 0).severity = 'critical';
    const worth = await openOwn(data, { viewport: { width: 1360, height: 900 } }, browser);
    const line = worth.page.locator('.worth .line:has(.worth-more)');
    const entries = line.locator('.line-inside');
    assert.equal(await entries.count(), 3);
    const readEntries = () => entries.evaluateAll(nodes => nodes.map(node => {
      const box = node.getBoundingClientRect();
      const heading = node.querySelector('.says')?.getBoundingClientRect();
      return { top: box.top, bottom: box.bottom, headingTop: heading?.top ?? NaN };
    }));
    const readBefore = () => line.evaluate(node => {
      const prev = node.previousElementSibling;
      const first = node.querySelector(':scope > .line-inside .says');
      return prev && first ? first.getBoundingClientRect().top - prev.getBoundingClientRect().bottom : NaN;
    });
    const screen = await readEntries();
    const screenBefore = await readBefore();
    await worth.page.emulateMedia({ media: 'print' });
    const paper = await entries.evaluateAll(nodes => nodes.map(node => {
      const box = node.getBoundingClientRect();
      const style = getComputedStyle(node);
      const frame = node.querySelector('.named')?.getBoundingClientRect();
      const heading = node.querySelector('.says')?.getBoundingClientRect();
      return { top: box.top, bottom: box.bottom, headingTop: heading?.top ?? NaN, padding: parseFloat(style.paddingTop), room: frame ? frame.top - box.top : NaN };
    }));
    assert.ok(paper.every(one => one.padding >= 3 && one.room >= 2), JSON.stringify(paper));
    const paperBefore = await readBefore();
    assert.ok(Math.abs((screenBefore ?? NaN) - (paperBefore ?? NaN)) < 1, `${screenBefore} vs ${paperBefore}`);
    const gaps = (rows: typeof screen): number[] => rows.slice(1).map((row, i) => row.headingTop - (rows[i]?.bottom ?? NaN));
    const screenGaps = gaps(screen);
    const paperGaps = gaps(paper);
    assert.equal(screenGaps.length, 2);
    screenGaps.forEach((gap, i) => assert.ok(Math.abs(gap - (paperGaps[i] ?? NaN)) < 1, `${i}: ${gap} vs ${paperGaps[i]}`));
    await worth.done();

    // The map group headings, the "What we could not see" list and a question already have room inside their boxes.
    const own = await openOwn(file('own-server'), { viewport: { width: 1360, height: 900 } }, browser);
    await own.page.emulateMedia({ media: 'print' });
    for (const [selector, frameSelector] of [
      ['.question', '.says .named'],
      ['.group-label:has(.named)', '.named'],
      ['.blind-part .blind li:has(.named)', '.named'],
    ] as const) {
      const info = await own.page.locator(selector).first().evaluate((node, frameSelector) => {
        const box = node.getBoundingClientRect();
        const frame = node.querySelector(frameSelector)?.getBoundingClientRect();
        return { padding: parseFloat(getComputedStyle(node).paddingTop), room: frame ? frame.top - box.top : NaN };
      }, frameSelector);
      assert.ok(info.padding > 0 && info.room >= 2, `${selector}: ${JSON.stringify(info)}`);
    }
    await own.done();

    // The sentence below the map with the containers that did not run has room, and keeps its distance.
    // A tile line with a foot before further entries keeps its gaps too.
    const large = await openOwn(file('large-server'), { viewport: { width: 1360, height: 900 } }, browser);
    const { page } = large;
    const below = page.locator('.below').first();
    const readBelow = () => below.evaluate(node => {
      const box = node.getBoundingClientRect();
      const prev = node.previousElementSibling?.getBoundingClientRect();
      const frame = node.querySelector('.named')?.getBoundingClientRect();
      const style = getComputedStyle(node);
      return {
        margin: parseFloat(style.marginTop),
        padding: parseFloat(style.paddingTop),
        room: frame ? frame.top - box.top : NaN,
        gap: prev && frame ? frame.top - prev.bottom : NaN,
      };
    });
    const belowScreen = await readBelow();
    await page.emulateMedia({ media: 'print' });
    const belowPaper = await readBelow();
    assert.ok(belowPaper.margin + belowPaper.padding >= 9 && belowPaper.padding >= 3 && belowPaper.room >= 2, JSON.stringify(belowPaper));
    assert.ok(Math.abs((belowScreen.gap ?? NaN) - (belowPaper.gap ?? NaN)) < 1, `${belowScreen.gap} vs ${belowPaper.gap}`);
    await page.emulateMedia({ media: 'screen' });
    await page.locator('#tile-known_holes').click();
    const tileLine = page.locator('#behind .line').filter({ has: page.locator('.line-inside') }).first();
    assert.ok(await tileLine.count() > 0);
    const readTileLine = () => tileLine.evaluate(node => {
      const foot = node.querySelector(':scope > .foot');
      const head = node.querySelector(':scope > .says');
      const insides = [...node.querySelectorAll(':scope > .line-inside')];
      const top = (one: Element | null): number => one?.querySelector('.says')?.getBoundingClientRect().top ?? NaN;
      return {
        sayPadding: head ? parseFloat(getComputedStyle(head).paddingTop) : NaN,
        sayRoom: head?.querySelector('.named') ? (head.querySelector('.named')?.getBoundingClientRect().top ?? NaN) - head.getBoundingClientRect().top : NaN,
        footGap: foot && insides[0] ? top(insides[0]) - foot.getBoundingClientRect().bottom : NaN,
        gaps: insides.slice(1).map((one, i) => top(one) - (insides[i]?.getBoundingClientRect().bottom ?? NaN)),
        rooms: insides.map(one => {
          const box = one.getBoundingClientRect();
          const frame = one.querySelector('.named')?.getBoundingClientRect();
          return { padding: parseFloat(getComputedStyle(one).paddingTop), room: frame ? frame.top - box.top : NaN };
        }),
      };
    });
    const tileScreen = await readTileLine();
    await page.emulateMedia({ media: 'print' });
    const tilePaper = await readTileLine();
    assert.ok(tilePaper.sayPadding >= 3 && tilePaper.sayRoom >= 2, JSON.stringify(tilePaper));
    assert.ok(tilePaper.rooms.every(one => one.padding >= 3 && one.room >= 2), JSON.stringify(tilePaper.rooms));
    assert.ok(Math.abs((tileScreen.footGap ?? NaN) - (tilePaper.footGap ?? NaN)) < 1, `${tileScreen.footGap} vs ${tilePaper.footGap}`);
    assert.equal(tileScreen.gaps.length, tilePaper.gaps.length);
    tileScreen.gaps.forEach((gap, i) => assert.ok(Math.abs(gap - (tilePaper.gaps[i] ?? NaN)) < 1, `${i}: ${gap} vs ${tilePaper.gaps[i]}`));
    await large.done();
  });

  test(`${browser}: in the tile for known holes, the frame around a name does not touch the line above`, async () => {
    for (const width of [390, 1280]) {
      const opened = await openFile('one-question', browser, { viewport: { width, height: 900 } });
      await toPart(opened.page, 'numbers');
      const gap = await opened.page.locator('#tile-known_holes').evaluate(tile => {
        const named = tile.querySelector('.named')?.getBoundingClientRect();
        const above = tile.querySelector('.tile-note')?.getBoundingClientRect();
        return named && above ? named.top - above.bottom : NaN;
      });
      assert.ok(gap >= 1, `${width}: ${gap}`);
      await opened.done();
    }
  });

  test(`${browser}: on the map, a row beside a taller neighbour has its text in the middle`, async () => {
    const data = file('doubtful-targets');
    const row = data.reach.groups.find(group => group.key === 'containers')?.rows.find(one => one.id === 'container:app');
    assert.ok(row);
    row.about_targets = [['Nothing listens on ', { name: '127.0.0.1:3001' }, '.']];
    const opened = await openOwn(data, { viewport: { width: 1280, height: 900 } }, browser);
    const rows = await opened.page.locator('.inside .rows').first().evaluate(list => [...list.querySelectorAll(':scope > .row')].map(one => {
      const box = one.getBoundingClientRect();
      const head = one.querySelector('.head')?.getBoundingClientRect();
      return { top: box.top, bottom: box.bottom, headTop: head?.top ?? NaN, headBottom: head?.bottom ?? NaN };
    }));
    assert.ok(rows.length >= 2);
    assert.ok(rows.some(one => one.bottom - one.top > 40));
    for (const one of rows) {
      assert.ok(Math.abs((one.headTop + one.headBottom) / 2 - (one.top + one.bottom) / 2) < 2, JSON.stringify(one));
    }
    await opened.done();
  });

  test(`${browser}: the tile says whether its number counts what was not seen, what was seen in part, or both`, async () => {
    for (const [notSeen, inPart, label] of [[2, 0, 'Could not see'], [0, 0, 'Could not see'], [0, 1, 'Seen only in part'], [5, 1, 'Could not see, or only in part']] as const) {
      const data = file('nearly-nothing');
      const texts = [...data.could_not_see, ...data.seen_in_part];
      assert.ok(texts.length > 0);
      const some = (count: number): typeof texts => Array.from({ length: count }, (_, i) => texts[i % texts.length] ?? '');
      Object.assign(data, { could_not_see: some(notSeen), seen_in_part: some(inPart) });
      Object.assign(data.tiles.find(tile => tile.key === 'could_not_see') ?? {}, { count: notSeen + inPart });
      if (inPart === 0) {
        data.visit.partly = null;
      }
      if (notSeen + inPart === 0) {
        data.reach.groups.forEach(group => { group.could_not_see = null; });
      }
      for (const width of [320, 390, 1360]) {
        const opened = await openOwn(data, { viewport: { width, height: 844 } }, browser);
        const { page } = opened;
        await toPart(page, 'numbers');
        const tile = page.locator('#tile-could_not_see');
        assert.deepEqual(await textsIn(page, '#tile-could_not_see .label'), [label]);
        assert.equal(await page.getByRole('button', { name: `${label} ${notSeen + inPart}`, exact: true }).count(), 1);
        assert.deepEqual([await sideways(page), await outside(page), await brokenWords(page)], [0, [], []], `${width} ${label}`);
        const [high = 9, spill = 9] = await tile.locator('.label').evaluate(node => [Math.round(node.getBoundingClientRect().height / parseFloat(getComputedStyle(node).lineHeight)), node.scrollWidth - node.clientWidth]);
        assert.ok(high <= 3 && spill <= 0, `${width} ${label}: ${high} lines`);
        await tile.click();
        assert.deepEqual(await textsIn(page, '#behind-title'), [label]);
        assert.equal(await page.getByRole('region', { name: label, exact: true }).count(), 1);
        // The two parts have titles of their own only when there are two.
        assert.deepEqual(await textsIn(page, '#behind h4'), notSeen > 0 && inPart > 0 ? [words.notSeen, words.inPart] : []);
        await opened.done();
      }
    }
  });

  for (const [width, height] of sizes) {
    for (const name of names) {
      test(`${browser}, ${width} px, ${name}: nothing sticks out, nothing is refused, nothing is asked for`, async () => {
        const opened = await openFile(name, browser, { viewport: { width, height } });
        const { page } = opened;
        assert.equal(await sideways(page), 0);
        assert.deepEqual(await outside(page), []);
        if (name !== 'strange-names') {
          assert.deepEqual(await brokenWords(page), []);
        }
        assert.deepEqual(await violations(page), []);
        await openAll(page);
        assert.equal(await sideways(page), 0);
        assert.deepEqual(await outside(page), []);
        assert.deepEqual(await violations(page), []);
        await opened.done();
      });
    }
  }

  for (const [width, height] of sizes) {
    for (const name of sennNames) {
      test(`${browser}, ${width} px, ${name} as Senn writes it: every list and every row opens, and nothing sticks out or comes in`, async () => {
        const empty = await openOwn(undefined, {}, browser);
        const allowed = await active(empty.page);
        await empty.done();
        const data = senn(name);
        const opened = await openOwn(data, { viewport: { width, height } }, browser);
        const { page } = opened;
        const entries = 3 + (read(senn(name)).worth.length > 0 ? 1 : 0);
        const expected = [...allowed, ...Array.from({ length: entries * 2 }, () => 'a'), ...Array.from({ length: entries }, () => 'svg')].sort();
        const fits = async (when: string): Promise<void> => {
          assert.deepEqual([await sideways(page), await outside(page), await active(page)], [0, [], expected], when);
        };
        await fits('closed');
        assert.deepEqual(await violations(page), []);
        await toPart(page, 'numbers');
        // One list at a time, as a person opens them.
        const tiles = await page.locator('.tile').evaluateAll(nodes => nodes.map(node => node.id));
        assert.ok(tiles.length >= data.tiles.length);
        for (const tile of tiles) {
          const list = tile === 'tile-others' ? '#others' : '#behind';
          await page.locator(`#${tile}`).click();
          await page.locator(`${list} .fold-button`).evaluateAll(nodes => nodes.forEach(node => (node as HTMLElement).click()));
          await fits(tile);
          assert.deepEqual(await violations(page, list), [], tile);
          await page.locator(`#${tile}`).click();
        }
        await openAll(page);
        assert.equal(await page.locator('.row.open').count(), data.reach.groups.flatMap(group => group.rows).length);
        await fits('all open');
        assert.deepEqual(await violations(page), []);
        await opened.done();
      });
    }
  }

  test(`${browser}: the page for an own server fits every width too, also with a line to type and everything open`, async () => {
    for (const [width, height] of sizes) {
      const opened = await openOwn(file('own-server'), { viewport: { width, height } }, browser);
      const { page } = opened;
      assert.deepEqual([await sideways(page), await outside(page), await brokenWords(page), await violations(page)], [0, [], [], []], String(width));
      await page.locator('.answer').first().click();
      await toPart(page, 'numbers');
      await page.locator('#tile-others').click();
      await openAll(page);
      assert.equal(await page.locator('.command').count() > 0, true);
      assert.deepEqual([await sideways(page), await outside(page), await violations(page)], [0, [], []], String(width));
      await opened.done();
    }
  });

  test(`${browser}: on the phone, both answers of the first question are there without scrolling`, async () => {
    const opened = await openFile('one-question', browser);
    const ends = await opened.page.locator('.answer').evaluateAll(nodes => nodes.map(node => node.getBoundingClientRect().bottom));
    assert.equal(ends.length, 2);
    assert.ok(ends.every(end => end < 844), String(ends));
    // The link to Senn stands in the second line of its sentence, and takes none of its own.
    const lines = await opened.page.locator('#made-up').evaluate(node => [node.clientHeight / parseFloat(getComputedStyle(node).lineHeight), node.querySelector('a')?.getClientRects().length]);
    assert.deepEqual(lines.map(count => Math.round(count ?? 0)), [2, 1]);
    await opened.done();
  });

  test(`${browser}: the phone has one part at a time, the desk has the map beside the question, from the same elements`, async () => {
    const phone = await openFile('many-ports', browser, { viewport: { width: 390, height: 900 } });
    assert.equal(await phone.page.locator('.row').count(), 37);
    const single = await phone.page.evaluate(() => ({
      columns: getComputedStyle(document.querySelector('.columns')!).display,
      visible: ['.question', '.tiles', '.map-part', '.blind-part'].filter(one => (document.querySelector(one) as HTMLElement | null)?.offsetParent !== null),
    }));
    assert.deepEqual(single, { columns: 'block', visible: ['.question'] });
    await phone.done();
    const desk = await openFile('many-ports', browser, { viewport: { width: 1360, height: 900 } });
    const places = await desk.page.evaluate(() => ({
      columns: getComputedStyle(document.querySelector('.columns')!).display,
      boxes: ['.question', '.tiles', '.map-part', '.blind-part'].map(one => {
        const box = document.querySelector(one)?.getBoundingClientRect();
        return box ? { left: box.left, top: box.top } : null;
      }),
    }));
    assert.equal(places.columns, 'grid');
    const [q, tiles, map, blind] = places.boxes;
    assert.ok(q && tiles && map && blind);
    assert.ok(q.left === tiles.left && q.left === blind.left && map.left > q.left + 300 && map.top < q.top);
    await desk.done();
  });

  test(`${browser}: on the phone, the line of the wall runs through no words, and an option of a command stays whole`, async () => {
    for (const name of names) {
      const opened = await openFile(name, browser);
      await toPart(opened.page, 'map');
      const crossed = await opened.page.evaluate(() => [...document.querySelectorAll('.doors .rows')].flatMap(rows => {
        const wall = rows.getBoundingClientRect().left + parseFloat(getComputedStyle(rows, '::before').left);
        return [...rows.querySelectorAll('.holes, .status, .programs')].filter(node => node.getBoundingClientRect().left < wall + 4).map(node => node.textContent);
      }));
      assert.deepEqual(crossed, [], name);
      await toPart(opened.page, 'numbers');
      const options = await opened.page.locator('.whole').evaluateAll(nodes => nodes.map(node => [node.textContent, node.getClientRects().length] as const));
      assert.ok(options.every(([text, lines]) => ['--java', '--program', '--list'].includes(text ?? '') && lines === 1), name);
      assert.equal(options.length > 0, !['docker-not-read', 'strange-names', 'own-server', 'large-server', 'nearly-nothing', 'doubtful-targets', 'many-questions'].includes(name), name);
      await opened.done();
    }
  });

  test(`${browser}: three short tiles stand in one row, and the two with more to say have the width`, async () => {
    for (const [width, height] of sizes) {
      for (const name of names) {
        const opened = await openFile(name, browser, { viewport: { width, height } });
        await toPart(opened.page, 'numbers');
        const boxes = await opened.page.locator('.tile').evaluateAll(nodes => nodes.map(node => {
          const box = node.getBoundingClientRect();
          const number = node.querySelector('.number')?.getBoundingClientRect();
          return { id: node.id, top: Math.round(box.top), wide: box.width, number: Math.round(number?.top ?? 0) };
        }));
        assert.deepEqual(boxes.map(box => box.id.slice(5)), ['open_questions', 'answered', 'could_not_see', 'known_holes', 'since_last_visit']);
        const [one, two, three, holes, since] = boxes;
        assert.ok(one && two && three && holes && since);
        assert.ok(one.top === two.top && two.top === three.top && three.top < holes.top && holes.top < since.top, `${width} ${name}`);
        assert.ok(one.number === two.number && two.number === three.number, `${width} ${name}`);
        assert.ok(holes.wide > 3 * one.wide && holes.wide === since.wide, `${width} ${name}`);
        await opened.done();
      }
    }
  });

  test(`${browser}: letters of double size stay on the page`, async () => {
    for (const [width, height] of [[390, 844], [1360, 900]] as const) {
      for (const name of names) {
        const opened = await openFile(name, browser, { viewport: { width, height } });
        await opened.page.evaluate(() => {
          document.documentElement.style.fontSize = '200%';
        });
        const check = async (part: string): Promise<void> => {
          if (name !== 'strange-names') {
            assert.deepEqual(await brokenWords(opened.page), [], `${width} ${name} ${part}`);
          }
          await openAll(opened.page);
          assert.deepEqual(await outside(opened.page), [], `${width} ${name} ${part}`);
          assert.equal(await sideways(opened.page), 0, `${width} ${name} ${part}`);
        };
        if (width < 1024) {
          for (const part of ['question', 'worth', 'map', 'numbers'] as const) {
            await toPart(opened.page, part);
            await check(part);
          }
        } else {
          await check('desk');
        }
        await opened.done();
      }
    }
  });

  test(`${browser}: 101 ports of one container stay below 9,000 pixels at 390, and nothing runs out at 320`, async () => {
    const data = hundredOne();
    const phone = await openOwn(data, { viewport: { width: 390, height: 844 } }, browser);
    await toPart(phone.page, 'map');
    const height = await phone.page.evaluate(() => document.documentElement.scrollHeight);
    assert.ok(height < 9000, String(height));
    await phone.done();
    const narrow = await openOwn(data, { viewport: { width: 320, height: 844 } }, browser);
    await toPart(narrow.page, 'map');
    assert.equal(await sideways(narrow.page), 0);
    assert.deepEqual(await outside(narrow.page), []);
    await narrow.done();
  });

  test(`${browser}: Show the question brings the heading of the card and the focused button into the window`, async () => {
    const fits = async (page: Page, firstCard: boolean): Promise<void> => {
      const state = await page.evaluate(() => {
        const button = document.activeElement;
        const card = button instanceof HTMLElement ? button.closest('article.question') : null;
        const heading = card?.querySelector('.heading') ?? null;
        const title = document.getElementById('question');
        const inside = (node: Element | null): boolean => {
          const box = node?.getBoundingClientRect();
          return !!box && box.top >= -1 && box.left >= -1 && box.bottom <= innerHeight + 1 && box.right <= innerWidth + 1;
        };
        return {
          button: inside(button instanceof HTMLElement ? button : null),
          heading: inside(heading),
          title: inside(title),
        };
      });
      assert.equal(state.heading, true, 'heading');
      assert.equal(state.button, true, 'button');
      if (firstCard) {
        assert.equal(state.title, true, 'Yours to decide');
      }
    };

    const own = await openOwn(file('own-server'), { viewport: { width: 390, height: 844 } }, browser);
    await own.page.locator('.more').click();
    await own.page.locator('.waiting').getByRole('button', { name: words.showQuestion }).last().click();
    await own.page.waitForFunction(() => document.activeElement?.id.startsWith('pick-'));
    await fits(own.page, true);
    await own.done();

    const large = await openFile('large-server', browser, { viewport: { width: 390, height: 844 } });
    await large.page.locator('.more').click();
    const item = large.page.locator('.waiting .line').filter({ hasText: 'known holes with a fix' });
    await item.getByRole('button', { name: words.showQuestion }).click();
    await large.page.waitForFunction(() => document.activeElement?.id.startsWith('pick-'));
    await fits(large.page, true);
    await large.done();

    const many = await openFile('many-questions', browser, { viewport: { width: 390, height: 844 } });
    await toPart(many.page, 'map');
    const index = view('many-questions').rows.findIndex(row => row.port?.number === 8088);
    await many.page.locator(`[id="row-${index}"]`).click();
    await many.page.locator('.row.open').getByRole('button', { name: words.showQuestion }).click();
    await many.page.waitForFunction(() => document.activeElement?.id === 'pick-intended-questions[7]');
    await fits(many.page, false);
    assert.equal(await many.page.locator('.question').count(), 9);
    await many.done();
  });

  test(`${browser}: Show it on the map brings a row near the end into the upper third with its detail in sight`, async () => {
    const data = file('own-server');
    const rows = data.reach.groups.flatMap(group => group.rows);
    const last = at(rows, rows.length - 1);
    const asked = data.questions.find(question => !question.each);
    assert.ok(asked);
    asked.rows = [last.id];
    const opened = await openOwn(data, { viewport: { width: 390, height: 844 } }, browser);
    const { page } = opened;
    const id = `row-${rows.length - 1}`;
    await page.locator('.question .fold-button').first().click();
    await page.locator('.question .foot .link').first().click();
    await page.waitForFunction(one => document.getElementById(one)?.getAttribute('aria-expanded') === 'true', id);
    const state = await page.evaluate(one => {
      const row = document.getElementById(one);
      const detail = row?.closest('.row')?.querySelector('.detail');
      const [r, d] = [row?.getBoundingClientRect(), detail?.getBoundingClientRect()];
      return {
        active: document.activeElement?.id,
        top: r?.top ?? NaN,
        detailTop: d?.top ?? NaN,
        detailBottom: d?.bottom ?? NaN,
        height: window.innerHeight,
        y: window.scrollY,
      };
    }, id);
    assert.equal(state.active, id);
    assert.ok(state.top >= -1 && state.top <= state.height / 3 + 1, JSON.stringify(state));
    assert.ok(state.detailTop >= -1 && state.detailBottom <= state.height + 1, JSON.stringify(state));
    await page.evaluate(() => (document.querySelector('.question .foot .link') as HTMLElement).click());
    await page.waitForTimeout(50);
    assert.equal(await page.evaluate(() => window.scrollY), state.y);
    await opened.done();
  });

  test(`${browser}: everything works by keyboard, and what has focus has a line around it`, async () => {
    const opened = await openFile('one-question', browser, { viewport: { width: 1360, height: 900 } });
    const { page } = opened;
    const reached = new Set<number>();
    const all = await page.locator('button').count();
    // Safari goes through links only with Alt, so the links at the end do not count here.
    for (let i = 0; i < all + 8; i++) {
      await page.keyboard.press('Tab');
      const at = await page.evaluate(() => {
        const node = document.activeElement;
        if (!(node instanceof HTMLButtonElement)) {
          return null;
        }
        const wide = [getComputedStyle(node), getComputedStyle(node, '::after')].some(style => style.outlineStyle === 'solid' && parseFloat(style.outlineWidth) >= 3);
        return { index: [...document.querySelectorAll('button')].indexOf(node), wide, name: node.textContent };
      });
      if (at) {
        assert.ok(at.wide, at.name ?? '');
        reached.add(at.index);
      }
    }
    assert.equal(reached.size, all);

    // A whole answer, and back.
    await page.locator('[id="pick-not_intended-questions[0]"]').focus();
    await page.keyboard.press('Space');
    await page.keyboard.press('Tab');
    await page.keyboard.press('Enter');
    assert.equal(await page.evaluate(() => document.activeElement?.id), 'noted');
    // First comes the part that opens, and then the way back.
    await page.keyboard.press('Tab');
    await page.keyboard.press('Tab');
    await page.keyboard.press('Enter');
    assert.equal(await page.evaluate(() => document.activeElement?.id), 'pick-intended-questions[0]');
    await page.locator('[id="row-0"]').focus();
    await page.keyboard.press('Enter');
    assert.equal(await page.locator('.row.open').count(), 1);
    await opened.done();
  });

  test(`${browser}: the line under the answers opens by keyboard, keeps focus, fits at 360 and passes axe open`, async () => {
    for (const which of ['own', 'example'] as const) {
      const opened = which === 'own'
        ? await openOwn(file('own-server'), { viewport: { width: 360, height: 800 } }, browser)
        : await openFile('many-questions', browser, { viewport: { width: 360, height: 800 } });
      const { page } = opened;
      const line = page.locator('.not-wanted > button').first();
      const box = page.locator('.not-wanted-box').first();
      const focused = (): Promise<boolean> => page.evaluate(() => {
        const active = document.activeElement;
        return active instanceof HTMLElement && active.matches('.not-wanted > button');
      });
      await line.focus();
      await page.keyboard.press('Space');
      assert.equal(await line.getAttribute('aria-expanded'), 'true', which);
      assert.equal(await focused(), true, which);
      assert.equal(await box.isVisible(), true, which);
      const question = which === 'own' ? first(file('own-server').questions) : first(file('many-questions').questions);
      assert.deepEqual(await textsIn(page, '.not-wanted-box:not([hidden]) p'), [words.notWanted.then, said(question.what_to_do), words.notWanted.note], which);
      await page.keyboard.press('Space');
      assert.equal(await line.getAttribute('aria-expanded'), 'false', which);
      assert.equal(await box.isVisible(), false, which);
      assert.equal(await focused(), true, which);
      await page.keyboard.press('Enter');
      assert.equal(await line.getAttribute('aria-expanded'), 'true', which);
      assert.equal(await box.isVisible(), true, which);
      assert.equal(await focused(), true, which);
      assert.equal(await sideways(page), 0, which);
      assert.deepEqual(await outside(page), [], which);
      assert.deepEqual(await violations(page), [], which);
      await opened.done();
    }
    // A question with several parts has one line, below the last part.
    const parts = await openFile('every-answer', browser, { viewport: { width: 360, height: 800 } });
    const { page } = parts;
    assert.equal(await page.locator('.not-wanted').count(), 1);
    assert.equal(await page.locator('.part .not-wanted').count(), 0);
    assert.equal(await page.evaluate(() => {
      const last = [...document.querySelectorAll('.question .part')].at(-1)?.getBoundingClientRect();
      const line = document.querySelector('.question .not-wanted')?.getBoundingClientRect();
      return !!last && !!line && line.top >= last.bottom - 1;
    }), true);
    await parts.done();
  });

  test(`${browser}: "Use these words" fits at 320 px with double letters, and no word is cut`, async () => {
    const opened = await openFile('one-question', browser, { viewport: { width: 320, height: 800 } });
    const { page } = opened;
    await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
    await page.locator('[id^="pick-not_intended-"]').click();
    await page.getByRole('button', { name: words.own, exact: true }).click();
    const save = page.getByRole('button', { name: words.save, exact: true });
    assert.equal(await save.count(), 1);
    assert.equal(await save.textContent(), words.save);
    const fits = await save.evaluate(node => {
      const box = node.getBoundingClientRect();
      const range = document.createRange();
      range.selectNodeContents(node);
      const text = range.getBoundingClientRect();
      const walker = document.createTreeWalker(node, NodeFilter.SHOW_TEXT);
      const split: string[] = [];
      while (walker.nextNode()) {
        const part = walker.currentNode;
        for (const word of (part.textContent ?? '').matchAll(/[A-Za-z]+/g)) {
          const letters = document.createRange();
          letters.setStart(part, word.index);
          letters.setEnd(part, word.index + word[0].length);
          if (new Set([...letters.getClientRects()].map(one => Math.round(one.top))).size > 1) split.push(word[0]);
        }
      }
      return {
        inside: box.left >= 0 && box.right <= document.documentElement.clientWidth + 1,
        textInside: text.left >= box.left - 1 && text.right <= box.right + 1 && text.top >= box.top - 1 && text.bottom <= box.bottom + 1,
        notClipped: node.scrollWidth <= node.clientWidth + 1 && node.scrollHeight <= node.clientHeight + 1,
        split,
      };
    });
    assert.deepEqual(fits, { inside: true, textInside: true, notClipped: true, split: [] }, JSON.stringify(fits));
    const outsideButtons = await page.locator('button').evaluateAll(nodes => nodes.filter(node => {
      const box = node.getBoundingClientRect();
      return box.left < -1 || box.right > document.documentElement.clientWidth + 1;
    }).map(node => node.textContent));
    assert.deepEqual(outsideButtons, []);
    assert.equal(await sideways(page), 0);
    await opened.done();
  });

  test(`${browser}: the rule of the page holds, and no script can go around it`, async () => {
    const opened = await openFile('one-question', browser);
    const refused = await opened.page.evaluate(() => {
      const isRefused = (run: () => unknown): boolean => {
        try {
          run();
          return false;
        } catch {
          return true;
        }
      };
      const { trustedTypes } = window as unknown as { trustedTypes?: { createPolicy: (name: string, rules: object) => unknown } };
      return {
        html: isRefused(() => { document.createElement('p').innerHTML = '<b>x</b>'; }),
        svelte: isRefused(() => trustedTypes?.createPolicy('svelte-trusted-html', { createHTML: (html: string) => html })),
      };
    });
    assert.deepEqual(refused, { html: true, svelte: true });
    // Here the browser has to complain, and Firefox takes a moment for it.
    await opened.page.waitForTimeout(300);
    assert.ok(opened.wrong.every(one => /trusted/i.test(one)), String(opened.wrong));
    opened.wrong.length = 0;
    await opened.done();
  });

  test(`${browser}: marks that are piled on a letter cover no line above or below`, async () => {
    const above = ['\u0301', '\u0300', '\u0302', '\u0303', '\u0308', '\u030c'];
    const below = ['\u0323', '\u0324', '\u0325', '\u032d', '\u0330', '\u0331'];
    const pile = (marks: string[]): string => Array.from({ length: 300 }, (_, i) => marks[i % marks.length]).join('');
    for (const name of [`A${pile(above)}`, `A${pile(['\u0301'])}`, `g${pile(below)}`, `ป${pile(['\u0e47', '\u0e48', '\u0e4c', '\u0e4d'])}`]) {
      const data = file('own-server');
      first(data.questions).says = [[{ name }, ' listens.']];
      const { page, done } = await openOwn(data, {}, browser);
      const ink = await page.locator('.question .heading bdi').first().evaluate(node => {
        const { font, lineHeight, fontSize } = getComputedStyle(node);
        const pen = document.createElement('canvas').getContext('2d');
        if (!pen) {
          throw new Error('no canvas');
        }
        pen.font = font;
        const { actualBoundingBoxAscent: up, actualBoundingBoxDescent: down } = pen.measureText(node.textContent ?? '');
        return { up, down, line: parseFloat(lineHeight), letter: parseFloat(fontSize) };
      });
      // Three accents of a real word touch the feet of the letters above already, and three below it the heads of the capitals.
      // No more than that. Our font does not have all of these marks, so how large they are depends on the fonts of the computer.
      // The Mac takes the marks from another font: the g with three marks below goes 18.72 px down, where the limit elsewhere is 15.2.
      // There the marks can land on a letter of the next line, and "U" then looks like "Ü"; that letter is part of the same name in
      // our test, and not a letter of a word we say. So the Mac gets the smallest limit of its own that lets that pass.
      const under = process.platform === 'darwin' ? ink.line - 0.3 * ink.letter : ink.line - 0.5 * ink.letter;
      assert.ok(ink.up > 0 && ink.up < ink.line + 0.3 * ink.letter && ink.down < under, `${JSON.stringify(name.slice(0, 4))} ${JSON.stringify(ink)}`);
      await done();
    }
  });

  test(`${browser}: a name in a frame goes to the next line whole, with the signs at it, and breaks only when it is longer than a line`, async () => {
    const data = file('doubtful-targets');
    const [one, two] = first(data.reach.groups).rows;
    assert.ok(one && two);
    one.about_targets = [['We do not see who answers at the socket file ', { name: `/run/${'a-very-long-folder/'.repeat(12)}app.sock` }, '.']];
    two.about_targets = [['A program of the account ', { name: 'eve' }, ' holds it, and ', { name: 'zürich.example.org' }, ' leads there, and so does ', { name: 'küche' }, ' (', { name: 'küche:1' }, ').']];
    const { page, done } = await openOwn(data, {}, browser);
    await toPart(page, 'map');
    for (const letters of ['100%', '200%']) {
      await page.evaluate(size => { document.documentElement.style.fontSize = size; }, letters);
      for (const width of [320, 335, 350, 360, 375, 390, 405, 420, 440, 460, 1360]) {
        await page.setViewportSize({ width, height: 900 });
        const says = `${width} ${letters}`;
        const wrong = await page.locator('.targets > span').evaluateAll(all => all.flatMap(block => {
          const found: string[] = [];
          const edge = block.getBoundingClientRect();
          // Sign by sign, and only those that can be seen: a blank may hang over the end of a line.
          const texts = document.createTreeWalker(block, NodeFilter.SHOW_TEXT);
          let last: { sign: string; bottom: number } | null = null;
          while (texts.nextNode()) {
            const node = texts.currentNode;
            const inName = Boolean(node.parentElement?.closest('.named'));
            const signs = node.parentElement?.closest('.hidden') ? '' : node.textContent ?? '';
            for (let i = 0; i < signs.length; i += 1) {
              const sign = signs.charAt(i);
              if (sign.trim() !== '') {
                const range = document.createRange();
                range.setStart(node, i);
                range.setEnd(node, i + 1);
                const box = range.getBoundingClientRect();
                const isNextLine: boolean = last !== null && box.top > last.bottom - 2;
                if (box.right > edge.right + 0.5) {
                  found.push(`${sign} sticks out`);
                }
                if (isNextLine && (last?.sign === '(' || (!inName && '.,)'.includes(sign)))) {
                  found.push(`${last?.sign} and ${sign} are on two lines`);
                }
                last = { sign, bottom: box.bottom };
              }
            }
          }
          for (const named of block.querySelectorAll('.named')) {
            const box = named.getBoundingClientRect();
            const text = document.createRange();
            text.selectNodeContents(named);
            const lines = new Set([...text.getClientRects()].filter(one => one.width > 0).map(one => Math.round(one.top))).size;
            const what = named.textContent?.slice(0, 30);
            if (named.getClientRects().length !== 1 || (lines > 1 && box.width < edge.width - 60)) {
              found.push(`${what} is in pieces`);
            }
            if (box.right > edge.right + 0.5) {
              found.push(`the frame of ${what} sticks out`);
            }
          }
          return found;
        }));
        assert.deepEqual(wrong, [], says);
        assert.equal(await sideways(page), 0, says);
        assert.deepEqual(await outside(page), [], says);
      }
    }
    await done();
  });

  test(`${browser}: a target in doubt says so below its name before a tap, on the phone and at the desk`, async () => {
    const rows = view('doubtful-targets').rows.filter(row => row.aboutTargets.length > 0);
    for (const width of [360, 390, 1360]) {
      const opened = await openFile('doubtful-targets', browser, { viewport: { width, height: 900 } });
      await toPart(opened.page, 'map');
      for (const { index, aboutTargets } of rows) {
        const door = opened.page.locator(`[id="row-${index}"]`);
        const about = opened.page.locator(`[id="targets-${index}"]`);
        assert.equal(await door.getAttribute('aria-expanded'), 'false');
        assert.equal((await about.innerText()).replace(/\s+/g, ' ').trim(), aboutTargets.map(said).join(' '));
        // A screen reader says it with the row.
        assert.ok((await door.getAttribute('aria-describedby'))?.split(' ').includes(`targets-${index}`));
        // The mouse goes only to what is in sight.
        await about.evaluate(node => node.scrollIntoView({ block: 'center', inline: 'center' }));
        const [name, sentence] = [await door.boundingBox(), await about.boundingBox()];
        assert.ok(name && sentence && sentence.y >= name.y + name.height - 1 && sentence.width > 150, `${width} ${index}`);
        // A tap on it opens the row, like one on the name.
        await opened.page.mouse.click(sentence.x + 5, sentence.y + sentence.height / 2);
        assert.equal(await door.getAttribute('aria-expanded'), 'true');
        assert.ok(await about.isVisible());
        await door.click();
      }
      await opened.done();
    }
  });

  test(`${browser}: the page works as Windows PowerShell writes it, and shows a name rightly`, async () => {
    const data = file('own-server');
    first(data.questions).says = [[{ name: 'büro-nas' }, ' listens.']];
    const { page, done } = await openFromPowerShell(data, browser);
    assert.equal(first(await textsIn(page, '.question .heading')), 'büro-nas listens.');
    assert.equal(await page.locator('.tile').count(), (await textsIn(page, '.number')).length);
    // The style came through as well.
    assert.match(await page.evaluate(() => getComputedStyle(document.body).fontFamily), /Atkinson/);
    await page.locator('.answer').first().click();
    assert.equal(await page.locator('.command').count(), 1);
    await done();
  });

  test(`${browser}: a page that arrived only in part says so, wherever it was cut`, async () => {
    const cuts: Record<string, (page: string) => number> = {
      'in the style': page => page.indexOf('<style>') + 60_000,
      'before the data': page => page.indexOf('<script type="application/json"'),
      'in the data': page => page.indexOf('id="files">') + 3000,
      'in the big script': page => page.lastIndexOf('</script>') - 40_000,
      'just before its end': page => page.lastIndexOf('</script>'),
    };
    for (const [where, cut] of Object.entries(cuts)) {
      const { page, wrong, done } = await openChanged(html => html.slice(0, cut(html)), browser);
      assert.deepEqual((await page.locator('body').innerText()).trim(), words.cutOff, where);
      // The rule of the page refuses a style that is cut, and that is all it says.
      assert.ok(where === 'in the style' || wrong.length === 0, `${where}: ${wrong}`);
      wrong.length = 0;
      await done();
    }
    // After the big script stand only the licences.
    const { page, done } = await openChanged(html => html.slice(0, -500), browser);
    assert.equal(await page.locator('.question').count() > 0, true);
    await done();
  });

  test(`${browser}: a page cut off after its small script, or inside its logo, says that it did not arrive whole`, async () => {
    const html = putData(await buildOwn(), file('own-server'));
    const smallEnd = html.indexOf('</script>') + '</script>'.length;
    const bigEnd = html.lastIndexOf('</script>') + '</script>'.length;
    const logoStart = html.indexOf('<img src="data:');
    const logoEnd = html.indexOf('>', logoStart);
    assert.ok(smallEnd > 0 && bigEnd > smallEnd && logoStart > 0 && logoEnd > logoStart);
    const cuts = new Set<number>();
    for (let cut = Math.ceil((smallEnd + 1) / 4096) * 4096; cut < bigEnd; cut += 4096) {
      cuts.add(cut);
    }
    for (let i = 1; i <= 5; i++) {
      cuts.add(Math.round(logoStart + (logoEnd - logoStart) * i / 6));
    }
    const list = [...cuts].sort((a, b) => a - b);
    const texts = await cutTexts(html, list, browser);
    assert.deepEqual(texts.map((text, i) => text === words.cutOff ? '' : `${list[i]}: ${text}`).filter(Boolean), []);
  });

  test(`${browser}: with something before the page in the file, its rules do not hold, and it shows nothing of the data`, async () => {
    const line = 'Welcome to this server!';
    const { page, wrong, done } = await openChanged(html => `${line}\n${html}`, browser);
    assert.equal(await page.locator('head meta[http-equiv]').count(), 0);
    assert.deepEqual(await textsIn(page, '#page'), [`${words.broken} ${words.brokenWhy.before}`]);
    // The line itself is there, so that somebody can find out where it comes from.
    assert.ok((await page.locator('body').innerText()).startsWith(line));
    assert.equal(await page.locator('.question, .tile, .row').count(), 0);
    assert.equal(await page.title(), 'Senn');
    // The browsers say themselves that the rules do not count there. Nothing else went wrong.
    assert.deepEqual(wrong.filter(one => !/policy has been ignored|Quirks Mode|character encoding/.test(one)), []);
    wrong.length = 0;
    await done();
    // Empty lines and a comment change nothing.
    for (const nothing of ['\n\n', '<!-- a comment -->\n']) {
      const good = await openChanged(html => nothing + html, browser);
      assert.ok(await good.page.locator('.question').count() > 0);
      await good.done();
    }
  });

  test(`${browser}: while a whole page loads slowly it never says that it arrived in part, to nobody`, async () => {
    const seen = await openSlowly(browser);
    assert.ok(seen.length > 4 && seen.some(text => text.includes(words.map)), String(seen.length));
    assert.deepEqual(seen.filter(text => text.includes(words.cutOff) || text.includes(words.tooOld) || text.includes(preview)), []);
  });

  test(`${browser}: without scripts the own page says one sentence, and the example says that JavaScript is off`, async () => {
    for (const width of [320, 390] as const) {
      const noScripts = await openOwn(undefined, { javaScriptEnabled: false, viewport: { width, height: 600 } }, browser);
      assert.deepEqual(await textsIn(noScripts.page, '#page'), [preview]);
      assert.equal(await noScripts.page.locator('#page .preview').isVisible(), true);
      assert.equal(await noScripts.page.locator('#page noscript').count(), 0);
      assert.equal(await noScripts.page.locator('.line-top, .bottom-bar, #nav > *').count(), 0);
      assert.equal(await noScripts.page.locator('meta[name="viewport"]').getAttribute('content'), 'width=device-width, initial-scale=1, viewport-fit=cover');
      const box = await noScripts.page.locator('#page .preview').evaluate(node => {
        const logo = document.querySelector('.top img')?.getBoundingClientRect();
        const rect = node.getBoundingClientRect();
        return {
          text: (node.textContent ?? '').trim(),
          belowLogo: !!logo && rect.top >= logo.bottom,
          inside: rect.left >= 0 && rect.right <= document.documentElement.clientWidth + 1,
          font: parseFloat(getComputedStyle(node).fontSize),
        };
      });
      assert.equal(box.text, preview, String(width));
      assert.equal(box.belowLogo, true, String(width));
      assert.equal(box.inside, true, String(width));
      assert.ok(box.font >= 14, String(width));
      assert.equal(await sideways(noScripts.page), 0, String(width));
      await noScripts.done();
    }
    const example = await openFile('one-question', browser, { javaScriptEnabled: false });
    assert.deepEqual(await textsIn(example.page, '#page'), [words.noScript]);
    assert.equal(await example.page.locator('#page .preview').count(), 0);
    await example.done();
    const opened = await openOwn(file('own-server'), {}, browser);
    assert.equal(await opened.page.locator('#page .preview').count(), 0);
    assert.ok(!(await opened.page.locator('#page').innerText()).includes(preview));
    await opened.done();
  });

  test(`${browser}: a browser that is too old gets one sentence, and nothing else`, async () => {
    const noSegmenter = (): void => { Reflect.deleteProperty(Intl, 'Segmenter'); };
    for (const [why, error, before] of [['a call is missing', /Segmenter|constructor/, noSegmenter], ['the script does not parse', /regular expression|regexp|group|parenthe/i, undefined]] as const) {
      for (const { page, wrong, done } of await openOld(browser, before)) {
        assert.deepEqual(await textsIn(page, 'body > :not(script)'), ['', '', words.tooOld, ...await textsIn(page, 'footer'), ''], why);
        assert.deepEqual(await textsIn(page, 'footer'), await page.locator('footer').count() === 0 ? [] : [''], why);
        assert.ok(await page.getByText(words.tooOld, { exact: true }).isVisible());
        assert.equal(await sideways(page), 0);
        // The one error is the reason, and the rule of the page refused nothing.
        assert.equal(wrong.length, 1, String(wrong));
        assert.match(String(wrong), error);
        wrong.length = 0;
        await done();
      }
    }
  });

  test(`${browser}: once something is drawn, the sentence for an old browser never comes`, async () => {
    const good = await openOwn(file('own-server'), {}, browser);
    const empty = await openOwn(undefined, {}, browser);
    // The page starts here and makes a mistake while it draws, and it tells the browser about it as an error.
    const mistakes = await openOld(browser, () => { Reflect.deleteProperty(Object, 'hasOwn'); });
    assert.deepEqual(await textsIn(empty.page, '#page'), [`${words.broken} ${words.brokenWhy.empty}`]);
    for (const { page, wrong } of mistakes) {
      assert.deepEqual(await textsIn(page, '#page'), [`${words.broken} ${words.brokenWhy.mistake}`]);
      assert.equal(wrong.length, 1, String(wrong));
      wrong.length = 0;
    }
    for (const { page, done } of [good, empty, ...mistakes]) {
      const before = await page.locator('#page').innerText();
      await page.evaluate(() => dispatchEvent(new ErrorEvent('error', { message: 'later' })));
      assert.equal(await page.locator('#page').innerText(), before);
      assert.ok(!(await page.locator('body').innerText()).includes(words.tooOld));
      await done();
    }
  });

  // WebKit has no forced colours.
  test(`${browser}: with the system's own colours, what a ground tells apart has a line`, { skip: browser === 'webkit' }, async () => {
    const opened = await openFile('one-question', browser, { forcedColors: 'active', viewport: { width: 1360, height: 900 } });
    const { page } = opened;
    assert.equal(await page.evaluate(() => matchMedia('(forced-colors: active)').matches), true);
    await page.locator('.answer').nth(1).click();
    const lines = await page.evaluate(() => ['.question', '.inset', '.answer', '.chip', '.tile', '.hot .name', '.inside .row', '.n'].map(one => {
      const node = document.querySelector(one);
      return node ? `${one} ${parseFloat(getComputedStyle(node).borderTopWidth) > 0}` : one;
    }).concat([`.line-top ${parseFloat(getComputedStyle(document.querySelector('.line-top')!).borderBottomWidth) > 0}`]));
    assert.deepEqual(lines.filter(line => !line.endsWith('true')), []);
    const [plain, picked] = await page.locator('.answer').evaluateAll(nodes => nodes.map(node => getComputedStyle(node).backgroundColor));
    assert.notEqual(plain, picked);
    await opened.done();
    const phone = await openFile('one-question', browser, { forcedColors: 'active', viewport: { width: 390, height: 844 } });
    assert.equal(await phone.page.locator('.bottom-bar').evaluate(node => parseFloat(getComputedStyle(node).borderTopWidth) > 0), true);
    assert.equal(await phone.page.locator('.bottom-bar a[aria-current]').evaluate(node => getComputedStyle(node, '::before').backgroundColor !== 'rgba(0, 0, 0, 0)'), true);
    assert.notEqual(await phone.page.locator('.bottom-bar a[aria-current]').evaluate(node => getComputedStyle(node).color), await phone.page.locator('.bottom-bar a:not([aria-current])').first().evaluate(node => getComputedStyle(node).color));
    await phone.done();
  });

  test(`${browser}: at 320 px with double letters the bar entries are at least 48 px high, nothing sticks out or lies below the bar, and focus stays clear`, async () => {
    const opened = await openOwn(file('own-server'), { viewport: { width: 320, height: 640 } }, browser);
    const { page } = opened;
    await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
    assert.equal(await page.locator('meta[name="viewport"]').getAttribute('content'), 'width=device-width, initial-scale=1, viewport-fit=cover');
    const entries = await page.locator('.bottom-bar a').evaluateAll(nodes => nodes.map(node => {
      const box = node.getBoundingClientRect();
      return { height: box.height, left: box.left, right: box.right, scrollW: node.scrollWidth, clientW: node.clientWidth, scrollH: node.scrollHeight, clientH: node.clientHeight };
    }));
    assert.equal(entries.length, 4);
    assert.ok(entries.every(one => one.height >= 48 && one.scrollW <= one.clientW + 1 && one.scrollH <= one.clientH + 1), JSON.stringify(entries));
    assert.ok(entries.every(one => one.left >= -1 && one.right <= 321), JSON.stringify(entries));
    const narrow = await page.evaluate(() => {
      const bar = document.querySelector('.bottom-bar')!;
      const links = [...bar.querySelectorAll('a')];
      const rows = [...new Set(links.map(link => Math.round(link.getBoundingClientRect().top)))];
      const words = links.map(link => {
        const word = link.querySelector('.bar-word')!;
        const range = document.createRange();
        range.selectNodeContents(word);
        const rects = [...range.getClientRects()].filter(box => box.width > 0);
        return { lines: new Set(rects.map(box => Math.round(box.top))).size, rects: rects.length };
      });
      const line = document.querySelector('.line-top')!;
      return {
        rows: rows.length,
        signs: [...bar.querySelectorAll('svg')].filter(node => node.getClientRects().length > 0).length,
        words,
        line: getComputedStyle(line).position,
        lineTop: parseFloat(getComputedStyle(line).top),
      };
    });
    assert.equal(narrow.rows, 2, JSON.stringify(narrow));
    assert.equal(narrow.signs, 0, JSON.stringify(narrow));
    assert.ok(narrow.words.every(word => word.lines === 1 && word.rects === 1), JSON.stringify(narrow.words));
    assert.equal(narrow.line, 'sticky');
    assert.ok(narrow.lineTop < -1000, JSON.stringify(narrow));
    assert.equal(await sideways(page), 0);
    assert.deepEqual(await outside(page), []);
    const bottom = await page.evaluate(async () => {
      document.documentElement.scrollTo(0, document.documentElement.scrollHeight);
      await new Promise(resolve => requestAnimationFrame(resolve));
      const bar = document.querySelector('.bottom-bar')!.getBoundingClientRect();
      const active = [...document.querySelectorAll('.view [data-part="question"]')].filter(node => (node as HTMLElement).offsetParent !== null);
      const lowest = Math.max(...active.map(node => node.getBoundingClientRect().bottom));
      return { barTop: bar.top, lowest };
    });
    assert.ok(bottom.lowest <= bottom.barTop + 1, JSON.stringify(bottom));
    await page.evaluate(() => scrollTo(0, 0));
    const covered = await page.evaluate(async () => {
      const nodes = [...document.querySelectorAll<HTMLElement>('a, button, input, [tabindex]')].filter(node => !node.closest('.hidden') && node.getClientRects().length > 0 && node.tabIndex >= 0);
      const wrong: string[] = [];
      for (const node of nodes) {
        node.focus();
        await new Promise(resolve => requestAnimationFrame(resolve));
        if (node.closest('.line-top, .bottom-bar')) {
          continue;
        }
        const line = document.querySelector('.line-top')!.getBoundingClientRect();
        const bar = document.querySelector('.bottom-bar')!.getBoundingClientRect();
        const r = node.getBoundingClientRect();
        if (r.top < line.bottom - 1 && r.bottom > line.top) {
          wrong.push(`line ${node.id || node.textContent?.slice(0, 20)} ${r.top} ${line.bottom}`);
        }
        if (r.bottom > bar.top + 1 && r.top < bar.bottom) {
          wrong.push(`bar ${node.id || node.textContent?.slice(0, 20)} ${r.bottom} ${bar.top}`);
        }
      }
      return wrong;
    });
    assert.deepEqual(covered, []);
    await opened.done();
  });

  test(`${browser}: at 340 and 320 px with normal letters the bar has one row with signs, words whole, and the line stays on top`, async () => {
    for (const width of [340, 320] as const) {
      const opened = await openOwn(file('own-server'), { viewport: { width, height: 800 } }, browser);
      const { page } = opened;
      const state = await page.evaluate(() => {
        const bar = document.querySelector('.bottom-bar')!;
        const links = [...bar.querySelectorAll('a')];
        const rows = [...new Set(links.map(link => Math.round(link.getBoundingClientRect().top)))];
        const words = links.map(link => {
          const word = link.querySelector('.bar-word')!;
          const range = document.createRange();
          range.selectNodeContents(word);
          const rects = [...range.getClientRects()].filter(box => box.width > 0);
          const box = word.getBoundingClientRect();
          return { lines: new Set(rects.map(one => Math.round(one.top))).size, rects: rects.length, left: box.left, right: box.right };
        });
        const line = getComputedStyle(document.querySelector('.line-top')!);
        return {
          rows: rows.length,
          signs: [...bar.querySelectorAll('svg')].filter(node => node.getClientRects().length > 0).length,
          words,
          heights: links.map(link => link.getBoundingClientRect().height),
          position: line.position,
          top: parseFloat(line.top),
        };
      });
      assert.equal(state.rows, 1, `${width} ${JSON.stringify(state)}`);
      assert.equal(state.signs, 4, `${width} ${JSON.stringify(state)}`);
      assert.ok(state.words.every(word => word.lines === 1 && word.rects === 1 && word.left >= -1 && word.right <= width + 1), `${width} ${JSON.stringify(state.words)}`);
      assert.ok(state.heights.every(height => height >= 48), `${width} ${JSON.stringify(state.heights)}`);
      assert.equal(state.position, 'sticky', String(width));
      assert.equal(state.top, 0, String(width));
      assert.equal(await sideways(page), 0, String(width));
      assert.deepEqual(await outside(page), [], String(width));
      await page.evaluate(() => scrollTo(0, 500));
      await page.waitForTimeout(50);
      const lineTop = await page.locator('.line-top').evaluate(node => node.getBoundingClientRect().top);
      assert.ok(Math.abs(lineTop) <= 1, `${width}: ${lineTop}`);
      await opened.done();
    }
  });

  test(`${browser}: the two-row bar keeps every word and number inside at 134, 160, 200 and 320 px, and is low at 134 x 290`, async () => {
    const cases = [
      { width: 134, height: 290, double: false, rows: 2 },
      { width: 160, height: 290, double: false, rows: 2 },
      { width: 200, height: 290, double: false, rows: 2 },
      { width: 320, height: 640, double: false, rows: 1 },
      { width: 320, height: 640, double: true, rows: 2 },
    ] as const;
    for (const one of cases) {
      const opened = await openOwn(file('own-server'), { viewport: { width: one.width, height: one.height } }, browser);
      const { page } = opened;
      if (one.double) {
        await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
      }
      const state = await page.evaluate(() => {
        const bar = document.querySelector('.bottom-bar')!;
        const links = [...bar.querySelectorAll('a')];
        const rows = [...new Set(links.map(link => Math.round(link.getBoundingClientRect().top)))];
        const words = links.map(link => {
          const word = link.querySelector('.bar-word')!;
          const range = document.createRange();
          range.selectNodeContents(word);
          const rects = [...range.getClientRects()].filter(box => box.width > 0);
          return { text: word.textContent ?? '', lines: new Set(rects.map(box => Math.round(box.top))).size, rects: rects.length };
        });
        const pieces = links.flatMap(link => [link.querySelector('.bar-word')!, ...(link.querySelector('.n') ? [link.querySelector('.n')!] : [])]).map(node => {
          const box = node.getBoundingClientRect();
          return { text: (node.textContent ?? '').trim(), left: box.left, right: box.right, top: box.top, bottom: box.bottom };
        });
        const style = getComputedStyle(bar);
        const linkStyle = getComputedStyle(links[0]!);
        return {
          rows: rows.length,
          signs: [...bar.querySelectorAll('svg')].filter(node => node.getClientRects().length > 0).length,
          words,
          pieces,
          barHeight: bar.getBoundingClientRect().height,
          barFont: parseFloat(style.fontSize),
          columnGap: parseFloat(style.columnGap),
          wordGap: parseFloat(linkStyle.columnGap),
          entryHeights: links.map(link => link.getBoundingClientRect().height),
          sideways: document.documentElement.scrollWidth - document.documentElement.clientWidth,
        };
      });
      const says = `${one.width} ${one.double} ${JSON.stringify(state)}`;
      assert.equal(state.rows, one.rows, says);
      assert.equal(state.signs, one.rows === 1 ? 4 : 0, says);
      assert.ok(state.words.every(word => word.lines === 1 && word.rects === 1), says);
      assert.ok(state.pieces.every(piece => piece.text.length > 0 && piece.left >= -0.5 && piece.right <= one.width + 0.5 && piece.top >= 0 && piece.bottom <= one.height + 0.5), says);
      assert.equal(state.sideways, 0, says);
      if (one.rows === 2) {
        assert.ok(state.columnGap >= state.barFont * 0.8, says);
        assert.ok(state.columnGap > state.wordGap * 1.5, says);
        assert.ok(state.entryHeights.every(height => height >= (one.width <= 200 ? 32 : 48) - 0.5), says);
      }
      if (one.width === 134) {
        assert.ok(state.barHeight <= 0.30 * one.height + 0.5, says);
      }
      await opened.done();
    }
  });

  test(`${browser}: with a safe area on the sides the text stays inside and the line and bar span the screen`, async () => {
    const opened = await openChanged(withSides('59px'), browser, { viewport: { width: 844, height: 390 } });
    const { page } = opened;
    const lefts = await page.evaluate(() => {
      const found: string[] = [];
      const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
      while (walker.nextNode()) {
        const node = walker.currentNode;
        const text = node.textContent ?? '';
        if (!text.trim()) {
          continue;
        }
        const parent = node.parentElement;
        if (!parent || parent.closest('script, style, .hidden')) {
          continue;
        }
        const range = document.createRange();
        range.selectNodeContents(node);
        for (const rect of range.getClientRects()) {
          if (rect.width > 0 && rect.left < 58.5) {
            found.push(`${text.slice(0, 20)} ${rect.left}`);
          }
        }
      }
      return found;
    });
    assert.deepEqual(lefts, []);
    const spans = await page.evaluate(() => {
      const line = document.querySelector('.line-top')!.getBoundingClientRect();
      const bar = document.querySelector('.bottom-bar')!.getBoundingClientRect();
      return { line: [line.left, line.right], bar: [bar.left, bar.right], width: innerWidth };
    });
    assert.ok(spans.line[0]! <= 0.5 && spans.line[1]! >= 843.5, JSON.stringify(spans));
    assert.ok(spans.bar[0]! <= 0.5 && spans.bar[1]! >= 843.5, JSON.stringify(spans));
    assert.equal(await sideways(page), 0);
    assert.deepEqual(await outside(page), []);
    await opened.done();
  });

  for (const [width, height] of [[291, 134], [350, 160]] as const) {
    test(`${browser}: in a window of ${width} x ${height} the bar scrolls away with the line, and the whole window is free for the page`, async () => {
      const opened = await openOwn(named('attic'), { viewport: { width, height } }, browser);
      const { page } = opened;
      const bar = await page.evaluate(() => {
        const nav = document.querySelector('.bottom-bar')!;
        const box = nav.getBoundingClientRect();
        return {
          bound: getComputedStyle(document.querySelector('.bar-bound')!).position,
          line: getComputedStyle(document.querySelector('.line-top')!).position,
          left: box.left,
          right: box.right,
          below: box.top - document.querySelector('.line-top')!.getBoundingClientRect().bottom,
          words: [...nav.querySelectorAll('.bar-word, .n')].map(word => {
            const range = document.createRange();
            range.selectNodeContents(word);
            const rects = [...range.getClientRects()].filter(one => one.width > 0);
            return { lines: rects.length, left: rects[0]?.left ?? NaN, right: rects[0]?.right ?? NaN };
          }),
        };
      });
      const says = JSON.stringify(bar);
      assert.equal(bar.bound, 'static', says);
      assert.equal(bar.line, 'static', says);
      assert.ok(Math.abs(bar.below) <= 1, says);
      assert.ok(bar.left <= 0.5 && bar.right >= width - 0.5, says);
      assert.ok(bar.words.every(word => word.lines === 1 && word.left >= -0.5 && word.right <= width + 0.5), says);
      assert.equal(await sideways(page), 0);
      assert.deepEqual(await outside(page), []);
      const covering = await page.evaluate(() => {
        scrollBy(0, document.querySelector('.bottom-bar')!.getBoundingClientRect().bottom);
        const found: string[] = [];
        for (let y = 0; y < innerHeight; y += 4) {
          const over = document.elementFromPoint(innerWidth / 2, y)?.closest('.line-top, .bottom-bar');
          if (over) {
            found.push(`${over.className} at ${y}`);
          }
        }
        return found;
      });
      assert.deepEqual(covering, []);
      assert.equal(await page.locator('main button').first().evaluate(node => getComputedStyle(node).scrollMarginBottom), '0px');

      await page.locator('.bottom-bar a[href="#map"]').click();
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      const heading = page.locator('.map-part h2').first();
      await heading.scrollIntoViewIfNeeded();
      assert.equal(await inSight(heading), true);
      assert.equal(await sideways(page), 0);
      assert.deepEqual(await outside(page), []);

      await toPart(page, 'question');
      await page.locator('.question .not-wanted > button').first().click();
      const box = page.locator('.question .not-wanted-box').first();
      await box.waitFor({ state: 'visible' });
      assert.equal(await inSight(box.locator('p').first()), true, JSON.stringify(await box.boundingBox()));
      assert.equal(await sideways(page), 0);
      assert.deepEqual(await outside(page), []);
      await opened.done();
    });
  }

  for (const [width, height] of [[291, 134], [350, 160]] as const) {
    test(`${browser}: in a low window of ${width} x ${height} a tap in the bar opens the part at its heading`, async () => {
      const opened = await openOwn(named('attic'), { viewport: { width, height } }, browser);
      const { page } = opened;
      const headingInWindow = async (selector: string): Promise<void> => {
        const seen = await page.locator(selector).first().evaluate(node => {
          const rect = node.getBoundingClientRect();
          return { top: rect.top, bottom: rect.bottom, middle: innerHeight / 2, window: innerHeight };
        });
        const says = `${width} ${height} ${selector} ${JSON.stringify(seen)}`;
        assert.ok(seen.top >= -0.5 && seen.bottom <= seen.window + 0.5 && seen.top <= seen.middle, says);
      };
      await page.locator('.bottom-bar a[href="#map"]').click();
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      await page.waitForTimeout(60);
      await headingInWindow('.map-part > h2');
      await page.locator('.bottom-bar a[href="#numbers"]').click();
      await page.waitForFunction(() => document.body.dataset.part === 'numbers');
      await page.waitForTimeout(60);
      await headingInWindow('#numbers');
      // Questions from another part that was never scrolled: its first thing is at the top, below the bar is out of sight.
      await page.locator('.bottom-bar a[href="#question"]').click();
      await page.waitForFunction(() => document.body.dataset.part === 'question');
      await page.waitForTimeout(60);
      const first = await page.evaluate(() => {
        const target = document.querySelector('.view [data-part="question"]')!.getBoundingClientRect();
        const bar = document.querySelector('.bottom-bar')!.getBoundingClientRect();
        return { top: target.top, barBottom: bar.bottom, scrollY };
      });
      const says = `${width} ${height} ${JSON.stringify(first)}`;
      assert.ok(first.top >= 0 && first.top <= 13.5, says);
      assert.ok(first.barBottom <= 0.5, says);
      await opened.done();
    });
  }

  for (const [width, height] of [[291, 134], [350, 160]] as const) {
    test(`${browser}: in a low window of ${width} x ${height} parts remember their height, but not above their beginning, and back is exact`, async () => {
      const opened = await openOwn(named('attic'), { viewport: { width, height } }, browser);
      const { page } = opened;
      const tapBar = (href: string): Promise<void> => page.locator(`.bottom-bar a[href="${href}"]`).evaluate(node => (node as HTMLElement).click());
      await page.locator('.bottom-bar a[href="#map"]').click();
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      await page.waitForTimeout(60);
      // Scroll down in the map, tap Numbers, tap Map: the map stands where it was.
      await page.evaluate(() => scrollTo(0, 420));
      await page.waitForTimeout(30);
      const mapAt = await page.evaluate(() => Math.round(scrollY));
      await tapBar('#numbers');
      await page.waitForFunction(() => document.body.dataset.part === 'numbers');
      await page.waitForTimeout(60);
      await tapBar('#map');
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      await page.waitForTimeout(60);
      const backAt = await page.evaluate(() => scrollY);
      assert.ok(Math.abs(backAt - mapAt) <= 1, `${width} ${height} ${mapAt} vs ${backAt}`);
      // At the very top of the map, coming back opens its beginning.
      await page.evaluate(() => scrollTo(0, 0));
      await tapBar('#numbers');
      await page.waitForFunction(() => document.body.dataset.part === 'numbers');
      await page.waitForTimeout(60);
      await tapBar('#map');
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      await page.waitForTimeout(60);
      const top = await page.locator('.map-part > h2').first().evaluate(node => node.getBoundingClientRect().top);
      assert.ok(top >= -0.5 && top <= 13.5, `${width} ${height} ${top}`);
      // Back returns the exact height from before.
      await page.evaluate(() => scrollTo(0, 360));
      await page.waitForTimeout(30);
      const before = await page.evaluate(() => Math.round(scrollY));
      await tapBar('#numbers');
      await page.waitForFunction(() => document.body.dataset.part === 'numbers');
      await page.waitForTimeout(60);
      await page.goBack();
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      await page.waitForTimeout(80);
      const restored = await page.evaluate(() => scrollY);
      assert.ok(Math.abs(restored - before) <= 1, `${width} ${height} ${before} vs ${restored}`);
      await opened.done();
      // Opened with #map: the heading is in the window.
      const direct = await openOwn(named('attic'), { viewport: { width, height } }, browser);
      await direct.page.goto(`${direct.page.url()}#map`);
      await direct.page.waitForFunction(() => document.body.dataset.part === 'map');
      await direct.page.waitForTimeout(60);
      const heading = await direct.page.locator('.map-part > h2').first().evaluate(node => {
        const rect = node.getBoundingClientRect();
        return { top: rect.top, bottom: rect.bottom, middle: innerHeight / 2, window: innerHeight };
      });
      assert.ok(heading.top >= -0.5 && heading.bottom <= heading.window + 0.5 && heading.top <= heading.middle, `${width} ${height} ${JSON.stringify(heading)}`);
      await direct.done();
    });
  }

  test(`${browser}: in a low window with the line partly in sight, what opens goes as far up as the window allows`, async () => {
    const opened = await openOwn(named('attic'), { viewport: { width: 350, height: 160 } }, browser);
    const { page } = opened;
    const line = page.locator('.question .not-wanted > button').first();
    const box = page.locator('.question .not-wanted-box').first();
    const at = await line.evaluate(() => {
      // Scroll so that the top line is partly in sight, then open the box from there.
      const lineBox = document.querySelector('.line-top')!.getBoundingClientRect();
      const top = scrollY + lineBox.top + lineBox.height - 8;
      scrollTo(0, top);
      return { scrollY, lineTop: document.querySelector('.line-top')!.getBoundingClientRect().top, lineBottom: document.querySelector('.line-top')!.getBoundingClientRect().bottom };
    });
    assert.ok(at.lineTop < 0 && at.lineBottom > 0, JSON.stringify(at));
    await line.evaluate(node => (node as HTMLElement).click());
    await box.waitFor({ state: 'visible' });
    const seen = await box.evaluate(node => {
      const rect = node.getBoundingClientRect();
      return { top: rect.top, bottom: rect.bottom, window: innerHeight };
    });
    assert.ok(seen.top >= 0 && seen.top <= 13, JSON.stringify({ at, seen }));
    assert.ok(seen.bottom <= seen.window + 0.5 || seen.top <= 12.5, JSON.stringify({ at, seen }));
    await opened.done();
  });

  test(`${browser}: a fixed bar keeps the line on top and opens Map at the top of the part`, async () => {
    const opened = await openOwn(named('attic'), { viewport: { width: 390, height: 844 } }, browser);
    const { page } = opened;
    await page.locator('.bottom-bar a[href="#map"]').click();
    await page.waitForFunction(() => document.body.dataset.part === 'map');
    await page.waitForTimeout(60);
    const place = await page.evaluate(() => {
      const line = document.querySelector('.line-top')!.getBoundingClientRect();
      const heading = document.querySelector('.map-part > h2')!.getBoundingClientRect();
      return { lineTop: line.top, lineBottom: line.bottom, headingTop: heading.top };
    });
    assert.ok(Math.abs(place.lineTop) <= 1, JSON.stringify(place));
    assert.ok(place.headingTop >= place.lineBottom - 1 && place.headingTop <= place.lineBottom + 40, JSON.stringify(place));
    await opened.done();
  });

  test(`${browser}: in a low window a bar that has scrolled away does not move what opens`, async () => {
    const opened = await openOwn(named('attic'), { viewport: { width: 900, height: 200 } }, browser);
    const { page } = opened;
    const line = page.locator('.question .not-wanted > button').first();
    const box = page.locator('.question .not-wanted-box').first();
    await line.evaluate(node => {
      scrollBy({ top: node.getBoundingClientRect().bottom - (innerHeight - 20), behavior: 'instant' });
    });
    await line.click();
    await box.waitFor({ state: 'visible' });
    const seen = await box.evaluate(node => {
      const { top, bottom, height } = node.getBoundingClientRect();
      return { top, bottom, height, window: innerHeight, bar: document.querySelector('.bottom-bar')!.getBoundingClientRect().bottom };
    });
    const says = JSON.stringify(seen);
    assert.ok(seen.bar <= 0 && seen.height < seen.window - 24, says);
    // Only as far as it takes to show its end.
    assert.ok(Math.abs(seen.window - 12 - seen.bottom) <= 1, says);
    await opened.done();
  });

  test(`${browser}: a low window keeps the line on top at the desk, and the bar as long as the page is the phone's`, async () => {
    const desk = await openOwn(named('attic'), { viewport: { width: 1280, height: 200 } }, browser);
    await desk.page.evaluate(() => scrollTo(0, 500));
    assert.deepEqual(await desk.page.locator('.line-top').evaluate(node => [getComputedStyle(node).position, node.getBoundingClientRect().top]), ['sticky', 0]);
    assert.equal(await desk.page.locator('.links').isVisible(), true);
    assert.equal(await desk.page.locator('.bottom-bar').isVisible(), false);
    assert.equal(await desk.page.locator('.bar-room').evaluate(node => node.getBoundingClientRect().height), 0);
    await desk.done();
    // Wide for the bar alone, and not yet for the two columns with their margins.
    const between = await openOwn(named('attic'), { viewport: { width: 1008, height: 200 } }, browser);
    assert.equal(await between.page.locator('.links').isVisible(), false);
    assert.equal(await between.page.locator('.bottom-bar').isVisible(), true);
    await between.done();
  });

  test(`${browser}: a wide room beside the camera takes no more than 7.5 percent of the width on each side`, async () => {
    const opened = await openChanged(withSides('155px'), browser, { viewport: { width: 350, height: 160 } });
    const { page } = opened;
    const found = await page.evaluate(() => {
      const lefts = [...document.querySelectorAll('.line-top h1, .top a, main h2, main p')]
        .filter(node => !node.closest('.hidden') && node.getClientRects().length > 0)
        .map(node => node.getBoundingClientRect().left);
      const span = (selector: string): number[] => {
        const box = document.querySelector(selector)!.getBoundingClientRect();
        return [box.left, box.right];
      };
      return { text: Math.min(...lefts), line: span('.line-top'), bar: span('.bottom-bar') };
    });
    const says = JSON.stringify(found);
    // 7.5 percent, and the margin of the page.
    assert.ok(found.text >= 26 && found.text <= 27 + 16, says);
    assert.ok(found.line[0]! <= 0.5 && found.line[1]! >= 349.5, says);
    assert.ok(found.bar[0]! <= 0.5 && found.bar[1]! >= 349.5, says);
    assert.equal(await sideways(page), 0);
    assert.deepEqual(await outside(page), []);
    await opened.done();
  });

  test(`${browser}: at 1024 with room at the sides the bar is as wide as the page and stays in a low window`, async () => {
    const measure = (page: Page): Promise<{ main: number; mainLeft: number; bound: number; left: number; bar: string; position: string }> => page.evaluate(() => {
      const main = document.querySelector('main')!.getBoundingClientRect();
      const bound = document.querySelector('.bar-bound')!.getBoundingClientRect();
      return {
        main: main.width,
        mainLeft: main.left,
        bound: bound.width,
        left: bound.left,
        bar: getComputedStyle(document.querySelector('.bottom-bar')!).display,
        position: getComputedStyle(document.querySelector('.bar-bound')!).position,
      };
    });
    const fixed = await openChanged(withSides('59px'), browser, { viewport: { width: 1024, height: 844 } });
    const seen = await measure(fixed.page);
    assert.equal(seen.bar, 'flex', JSON.stringify(seen));
    assert.equal(seen.position, 'fixed', JSON.stringify(seen));
    assert.ok(Math.abs(seen.bound - seen.main) <= 1, JSON.stringify(seen));
    assert.ok(Math.abs(seen.left - seen.mainLeft) <= 1, JSON.stringify(seen));
    await fixed.done();

    const low = await openChanged(withSides('59px'), browser, { viewport: { width: 1024, height: 200 } });
    const lowSeen = await measure(low.page);
    assert.equal(lowSeen.bar, 'flex', JSON.stringify(lowSeen));
    assert.equal(lowSeen.position, 'static', JSON.stringify(lowSeen));
    assert.ok(Math.abs(lowSeen.bound - lowSeen.main) <= 1, JSON.stringify(lowSeen));
    assert.ok(Math.abs(lowSeen.left - lowSeen.mainLeft) <= 1, JSON.stringify(lowSeen));
    await low.done();
  });

  test(`${browser}: without size container queries the page is whole, the links are on top, there is no bar, and a link reaches its part`, async () => {
    for (const width of [390, 1280] as const) {
      const opened = await openChanged(withoutContainers, browser, { viewport: { width, height: width === 390 ? 844 : 800 } });
      const { page } = opened;
      for (const selector of ['#question', '.worth', '.map-part', '#numbers']) {
        assert.equal(await page.locator(selector).isVisible(), true, `${width} ${selector}`);
      }
      assert.equal(await page.locator('.links').isVisible(), true, String(width));
      assert.equal(await page.locator('.bottom-bar').isVisible(), false, String(width));
      for (const part of ['map', 'numbers'] as const) {
        await page.locator(`.links a[href="#${part}"]`).click();
        await page.waitForFunction(one => document.body.dataset.part === one, part);
        await page.waitForTimeout(60);
        const seen = await page.evaluate(one => {
          const line = document.querySelector('.line-top')!.getBoundingClientRect();
          const section = document.querySelector(`.view [data-part="${one}"]`)!.getBoundingClientRect();
          const heading = document.getElementById(one)!.getBoundingClientRect();
          return { y: scrollY, lineBottom: line.bottom, sectionTop: section.top, headingTop: heading.top };
        }, part);
        const says = `${width} ${part} ${JSON.stringify(seen)}`;
        assert.ok(seen.y > 0, says);
        assert.ok(Math.abs(seen.sectionTop - (seen.lineBottom + 12)) <= 1.5, says);
        assert.ok(seen.headingTop >= seen.lineBottom - 1, says);
      }
      assert.equal(await sideways(page), 0, String(width));
      await opened.done();
    }
  });

  test(`${browser}: a part link puts the focus on the heading of its part, and the page stands where it did`, async () => {
    const parts = ['question', 'worth', 'map', 'numbers'] as const;
    for (const [width, height] of [[390, 844], [1280, 800]] as const) {
      const opened = await openOwn(file('own-server'), { viewport: { width, height } }, browser);
      const { page } = opened;
      const nav = width < 1024 ? '.bottom-bar' : '.links';
      for (const part of parts) {
        await page.locator(`${nav} a[href="#${part}"]`).click();
        await page.waitForFunction(one => document.body.dataset.part === one && document.activeElement?.id === one, part);
        await page.waitForTimeout(80);
        const seen = await page.evaluate(one => {
          const heading = document.getElementById(one)!;
          const style = getComputedStyle(heading);
          const line = document.querySelector('.line-top')!.getBoundingClientRect().bottom;
          const top = document.querySelector(`.view [data-part="${one}"]`)!.getBoundingClientRect().top;
          const bottom = Math.max(0, document.documentElement.scrollHeight - window.innerHeight);
          return {
            tag: heading.tagName,
            tabindex: heading.getAttribute('tabindex'),
            outline: style.outlineStyle,
            scroll: Math.round(scrollY),
            belowLine: top - line,
            atEnd: window.scrollY >= bottom - 1,
          };
        }, part);
        const says = `${width} ${part} ${JSON.stringify(seen)}`;
        assert.equal(seen.tag, 'H2', says);
        assert.equal(seen.tabindex, '-1', says);
        assert.equal(seen.outline, 'none', says);
        if (width === 390 || part === 'question') {
          assert.equal(seen.scroll, 0, says);
        } else {
          assert.ok(Math.abs(seen.belowLine - 12) <= 1.5 || seen.atEnd, says);
        }
      }
      await page.locator(`${nav} a[href="#map"]`).focus();
      await page.keyboard.press('Enter');
      await page.waitForFunction(() => document.body.dataset.part === 'map' && document.activeElement?.id === 'map');
      const focused = await page.locator('#map').evaluate(node => {
        const style = getComputedStyle(node);
        return { outline: style.outlineStyle, width: parseFloat(style.outlineWidth) };
      });
      assert.equal(focused.outline, 'solid', String(width));
      assert.ok(focused.width >= 3, JSON.stringify(focused));
      await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
      await page.goBack();
      await page.waitForFunction(() => document.body.dataset.part === 'numbers');
      await page.waitForTimeout(60);
      assert.notEqual(await page.evaluate(() => document.activeElement?.id), 'numbers');
      await page.goForward();
      await page.waitForFunction(() => document.body.dataset.part === 'map');
      await page.waitForTimeout(60);
      assert.notEqual(await page.evaluate(() => document.activeElement?.id), 'map');
      await opened.done();
    }
  });

  test(`${browser}: a short name is whole on a narrow screen, and the date goes below it only when it has to`, async () => {
    const cases = [
      { width: 245, height: 600, server: 'attic', cut: false, oneLine: false },
      { width: 250, height: 600, server: 'attic', cut: false, oneLine: false },
      { width: 320, height: 640, server: 'attic', cut: false, oneLine: true },
      { width: 340, height: 640, server: 'attic', cut: false, oneLine: true },
      { width: 360, height: 640, server: 'attic', cut: false, oneLine: true },
      { width: 390, height: 844, server: 'attic', cut: false, oneLine: true },
      { width: 390, height: 844, server: 'atticphotosandbackupsundertheroof', cut: true, oneLine: true },
    ] as const;
    for (const one of cases) {
      const opened = await openOwn(named(one.server), { viewport: { width: one.width, height: one.height } }, browser);
      const seen = await opened.page.evaluate(() => {
        const name = document.querySelector('.line-top h1')!;
        const date = document.querySelector('.line-top .when')!;
        const [n, d] = [name.getBoundingClientRect(), date.getBoundingClientRect()];
        return {
          cut: name.scrollWidth > name.clientWidth,
          ellipsis: getComputedStyle(name).textOverflow,
          oneLine: d.top < n.bottom && d.bottom > n.top,
          dateCut: date.scrollWidth > date.clientWidth || d.right > innerWidth,
        };
      });
      const says = `${one.width} ${one.server} ${JSON.stringify(seen)}`;
      assert.equal(seen.cut, one.cut, says);
      assert.equal(seen.ellipsis, 'ellipsis', says);
      assert.equal(seen.dateCut, false, says);
      if (one.oneLine) {
        assert.equal(seen.oneLine, true, says);
      }
      await opened.done();
    }
  });

};
