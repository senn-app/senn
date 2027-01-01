// What has to be right in every browser, at every width and with every data file.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { test } from 'node:test';
import type { Page } from 'playwright';
import { words } from '../../src/words.ts';
import { file, first, longNames, names, said, senn, sennNames, view, withLongNames } from '../files.ts';
import { openChanged, openFile, openFromPowerShell, openOld, openOwn, openSlowly, textsIn } from './open.ts';
import type { BrowserName } from './open.ts';

const axe = readFileSync(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');
const sizes = [[360, 800], [390, 844], [768, 1024], [1360, 900]] as const;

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
        const fits = async (when: string): Promise<void> => {
          assert.deepEqual([await sideways(page), await outside(page), await active(page)], [0, [], allowed], when);
        };
        await fits('closed');
        assert.deepEqual(await violations(page), []);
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

  test(`${browser}: the phone has a column, the desk has the map beside the question, from the same elements`, async () => {
    const places = async (width: number): Promise<number[]> => {
      const opened = await openFile('many-ports', browser, { viewport: { width, height: 900 } });
      assert.equal(await opened.page.locator('.row').count(), 37);
      const found = await opened.page.evaluate(() => ['.question', '.tiles', '.map-part', '.blind-part'].flatMap(one => {
        const box = document.querySelector(one)?.getBoundingClientRect();
        return box ? [box.left, box.top] : [];
      }));
      await opened.done();
      return found;
    };
    const [ql = 0, qt = 0, , tt = 0, ml = 0, mt = 0, , bt = 0] = await places(390);
    assert.ok(ql === ml && qt < tt && tt < mt && mt < bt);
    const [dql = 0, dqt = 0, dtl = 0, , dml = 0, dmt = 0, dbl = 0] = await places(1360);
    assert.ok(dql === dtl && dql === dbl && dml > dql + 300 && dmt < dqt);
  });

  test(`${browser}: on the phone, the line of the wall runs through no words, and an option of a command stays whole`, async () => {
    for (const name of names) {
      const opened = await openFile(name, browser);
      const crossed = await opened.page.evaluate(() => [...document.querySelectorAll('.doors .rows')].flatMap(rows => {
        const wall = rows.getBoundingClientRect().left + parseFloat(getComputedStyle(rows, '::before').left);
        return [...rows.querySelectorAll('.holes, .status, .programs')].filter(node => node.getBoundingClientRect().left < wall + 4).map(node => node.textContent);
      }));
      assert.deepEqual(crossed, [], name);
      const options = await opened.page.locator('.whole').evaluateAll(nodes => nodes.map(node => [node.textContent, node.getClientRects().length] as const));
      assert.ok(options.every(([text, lines]) => ['--java', '--program', '--list'].includes(text ?? '') && lines === 1), name);
      assert.equal(options.length > 0, !['docker-not-read', 'strange-names', 'own-server', 'large-server', 'nearly-nothing', 'doubtful-targets'].includes(name), name);
      await opened.done();
    }
  });

  test(`${browser}: three short tiles stand in one row, and the two with more to say have the width`, async () => {
    for (const [width, height] of sizes) {
      for (const name of names) {
        const opened = await openFile(name, browser, { viewport: { width, height } });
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
        if (name !== 'strange-names') {
          assert.deepEqual(await brokenWords(opened.page), [], `${width} ${name}`);
        }
        await openAll(opened.page);
        assert.deepEqual(await outside(opened.page), [], `${width} ${name}`);
        assert.equal(await sideways(opened.page), 0, `${width} ${name}`);
        await opened.done();
      }
    }
  });

  test(`${browser}: everything works by keyboard, and what has the focus has a line around it`, async () => {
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
      assert.ok(ink.up > 0 && ink.up < ink.line + 0.3 * ink.letter && ink.down < ink.line - 0.5 * ink.letter, `${JSON.stringify(name.slice(0, 4))} ${JSON.stringify(ink)}`);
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
      for (const { index, aboutTargets } of rows) {
        const door = opened.page.locator(`[id="row-${index}"]`);
        const about = opened.page.locator(`[id="targets-${index}"]`);
        assert.equal(await door.getAttribute('aria-expanded'), 'false');
        assert.equal((await about.innerText()).replace(/\s+/g, ' ').trim(), aboutTargets.map(said).join(' '));
        // A screen reader says it with the row.
        assert.ok((await door.getAttribute('aria-describedby'))?.split(' ').includes(`targets-${index}`));
        // The mouse goes only to what is in sight.
        await about.scrollIntoViewIfNeeded();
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
    assert.deepEqual(seen.filter(text => text.includes(words.cutOff) || text.includes(words.tooOld)), []);
  });

  test(`${browser}: a browser that is too old gets one sentence, and nothing else`, async () => {
    const noSegmenter = (): void => { Reflect.deleteProperty(Intl, 'Segmenter'); };
    for (const [why, error, before] of [['a call is missing', /Segmenter|constructor/, noSegmenter], ['the script does not parse', /regular expression|regexp|group|parenthe/i, undefined]] as const) {
      for (const { page, wrong, done } of await openOld(browser, before)) {
        assert.deepEqual(await textsIn(page, 'body > :not(script)'), ['', words.tooOld, ...await textsIn(page, 'footer')], why);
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
    const lines = await page.evaluate(() => ['.question', '.inset', '.answer', '.chip', '.tile', '.hot .name', '.inside .row'].map(one => {
      const node = document.querySelector(one);
      return node ? `${one} ${parseFloat(getComputedStyle(node).borderTopWidth) > 0}` : one;
    }));
    assert.deepEqual(lines.filter(line => !line.endsWith('true')), []);
    const [plain, picked] = await page.locator('.answer').evaluateAll(nodes => nodes.map(node => getComputedStyle(node).backgroundColor));
    assert.notEqual(plain, picked);
    await opened.done();
  });
};
