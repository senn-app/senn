// What the page shows, and what a tap does. In Chromium; every-browser.ts looks at the others. npm run test:browser
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { visible } from '../../src/signs.ts';
import type { Finding, SennFile, Sentence } from '../../src/format.ts';
import { when } from '../../src/phrases.ts';
import { limits, read } from '../../src/read.ts';
import { asking, linesOf } from '../../src/state.ts';
import { say, words } from '../../src/words.ts';
import { at, changed, file, first, full, inPart, large, names, said, strings, view } from '../files.ts';
import { button, focus, numbers, openData, openFile, openOwn, openPublic, openText, tap, textsIn, toPart } from './open.ts';
import type { Opened } from './open.ts';

const key = 'questions[0]';
const text = async ({ page }: Opened, selector = '#page'): Promise<string> => (await textsIn(page, selector)).join(' ');
const flat = (one: string): string => visible(one).replace(/\s+/g, ' ').trim();
// Whether what has the focus is inside the window of the browser.
const inWindow = (opened: Opened): Promise<boolean> => opened.page.evaluate(() => {
  const box = document.activeElement?.getBoundingClientRect();
  return !!box && box.top >= 0 && box.left >= 0 && box.bottom <= innerHeight && box.right <= innerWidth;
});
// Opens everything that opens.
const openAll = async ({ page }: Opened, inside = '#page'): Promise<void> => {
  // First the rows and the list of what waits, and then what is in them.
  for (const what of ['.door, .more', '.fold-button']) {
    await page.evaluate(one => document.querySelectorAll<HTMLElement>(one).forEach(node => node.click()), what.split(', ').map(one => `${inside} ${one}[aria-expanded="false"]`).join(', '));
  }
};

// Everything on the page that a tap can show, tile by tile, and both answers of the card.
const everything = async (opened: Opened): Promise<string> => {
  const { page } = opened;
  const texts: string[] = [];
  await openAll(opened);
  for (const key of ['open_questions', 'known_holes', 'could_not_see', 'answered', 'since_last_visit']) {
    await toPart(page, 'numbers');
    await tap(page, `tile-${key}`);
    await openAll(opened, '#behind');
    texts.push(await text(opened));
  }
  await toPart(page, 'question');
  for (const says of ['intended', 'not_intended']) {
    await page.locator(`[id^="pick-${says}-"]`).first().click();
    texts.push(await text(opened, '.reasons'));
  }
  return texts.join(' ');
};

// Every field of a finding, as the page has to show it. A field that is new in the format is in none of the lists here, so
// its text itself is looked for.
const shownAs = (data: SennFile, field: string, value: string | number): string | null => {
  const rows = data.reach.groups.flatMap(group => group.rows);
  switch (field) {
    // Only joins things, or names the format. The heading of a row is the one it stands under, and an answer is a button.
    case 'format': case 'key': case 'kind': case 'title': case 'answers':
      return null;
    // These are not shown, on purpose.
    case 'rule': case 'decides': case 'item':
      return null;
    // It decides whether the card draws. The title of the group stands on the map, and why_here says it in words.
    case 'group':
      return null;
    case 'severity':
      return say(words.rated, { severity: words.severity[value as 'high'] });
    case 'since':
      return words.compared.visit[value as 'new'];
    case 'at':
      return when(read({ ...data, visit: { ...data.visit, at: value } }).at);
    case 'rows':
      return rows.find(row => row.id === value)?.what ?? '-';
    case 'then':
      return String(value).replace(/^\w+:/, '');
    case 'critical': case 'high':
      return `${value} ${field}`;
    default:
      return String(value);
  }
};
// A name in a sentence, or a sentence that could not be split. A finding and a container have a name too, but never alone.
const isMarkedPart = (value: unknown): value is Record<string, string> =>
  typeof value === 'object' && value !== null && Object.keys(value).length === 1 && ['name', 'unsplit'].includes(Object.keys(value)[0] ?? '');
// These are lists of sentences. An array in them is one sentence.
const lists = ['says', 'rests_on', 'not_read', 'titles', 'could_not_see', 'seen_in_part', 'below'];
const leaves = (value: unknown, field = ''): [string, string | number][] => {
  // The page has a sentence in one piece, however many parts the file has it in.
  if (isMarkedPart(value) || (Array.isArray(value) && value.some(isMarkedPart) && value.every(one => typeof one === 'string' || isMarkedPart(one)) && !lists.includes(field))) {
    return [[field, said(value as Sentence)]];
  }
  if (Array.isArray(value)) {
    return value.flatMap((one: unknown) => leaves(one, field));
  }
  if (typeof value === 'object' && value !== null) {
    return Object.entries(value).flatMap(([name, one]: [string, unknown]) => leaves(one, name));
  }
  return typeof value === 'string' || typeof value === 'number' ? [[field, value]] : [];
};
const missing = (data: SennFile, part: unknown, shown: string): string[] => leaves(part).flatMap(([field, value]) => {
  const wanted = field === 'says' && ['intended', 'not_intended'].includes(String(value)) ? words.answerInText[value as 'intended'] : shownAs(data, field, value);
  return wanted === null || shown.includes(flat(wanted)) ? [] : [`${field}: ${value}`];
});

test('all that a file can say is on the page: every field of the format', async () => {
  const data = full();
  const opened = await openData(data);
  const { page } = opened;
  const shown = `${await everything(opened)} ${await text(opened, '.line-top')}`;
  // The reasons are only on the card, for a question. The next test looks at them.
  [...data.questions, ...data.everything].forEach(found => { delete found.reasons; });
  const { reach, tiles, ...rest } = data;
  assert.deepEqual(missing(data, rest, shown), []);
  assert.deepEqual(missing(data, tiles.map(({ leads_to: _, ...tile }) => tile.key === 'could_not_see' ? { count: tile.count } : { could_not_see: tile.could_not_see }), shown), []);
  for (const group of reach.groups) {
    const { rows, ...own } = group;
    assert.deepEqual(missing(data, own, shown), []);
    for (const { id: _, leads_to: leadsTo, ...row } of rows) {
      const i = reach.groups.flatMap(one => one.rows).findIndex(one => one.id === _);
      const here = await text(opened, `.row:has([id="row-${i}"])`);
      assert.deepEqual(missing(data, { ...row, then: leadsTo }, here), [], row.what);
    }
  }
  assert.deepEqual(missing(data, reach.below, shown), []);
  assert.equal(await page.title(), `Senn, “${data.server}”, an example`);
  await opened.done();
});

test('wherever a finding is opened, all that the file says about it is there', async () => {
  const data = full();
  const opened = await openData(data);
  const { page } = opened;
  const [alone, several, other, others] = [...data.questions, ...data.everything] as [Finding, Finding, Finding, Finding];
  // The reasons to tap are only where somebody can tap them.
  const { reasons } = alone;
  const without = ({ reasons: _, ...found }: Finding): unknown => found;
  await openAll(opened);
  assert.deepEqual(missing(data, without(alone), await text(opened, '.question')), []);
  for (const says of ['intended', 'not_intended'] as const) {
    await tap(page, `pick-${says}-${key}`);
    assert.deepEqual(missing(data, reasons?.[says], await text(opened, '.reasons')), []);
  }
  // Behind a tile.
  await toPart(page, 'numbers');
  await tap(page, 'tile-known_holes');
  await openAll(opened, '#behind');
  const lines = await textsIn(page, '#behind .line');
  [alone, several, other, others].forEach((found, i) => assert.deepEqual(missing(data, without(found), at(lines, i)), []));
  // In the row that it names.
  for (const [row, found] of [[0, alone], [1, other], [2, several], [3, several], [4, others], [5, others]] as const) {
    assert.deepEqual(missing(data, without(found), await text(opened, `.row:has([id="row-${row}"]) .about:last-child`)), [], String(row));
  }
  // Under "Yours to fix".
  const fix = await textsIn(page, '.fix .line');
  assert.equal(fix.length, 3);
  [several, other, others].forEach((found, i) => {
    assert.deepEqual(missing(data, without(found), at(fix, i)), []);
    const name = found.each?.[0]?.name;
    assert.ok(name === undefined || at(fix, i).includes(name));
  });
  // Where it stands short, what it says and the doubt are there.
  const waiting = await text(opened, '.waiting');
  assert.deepEqual(missing(data, [several.says, several.not_checked, several.each?.[0]?.name], waiting), []);
  // The other question on the card.
  await toPart(page, 'question');
  await button(page, words.showQuestion, '.waiting');
  await openAll(opened, '.question');
  assert.deepEqual(missing(data, without(several), await text(opened, '.question')), []);
  for (const says of ['intended', 'not_intended'] as const) {
    await page.locator(`[id^="pick-${says}-"]`).first().click();
    assert.deepEqual(missing(data, several.reasons?.[says], await text(opened, '.reasons')), []);
  }
  await opened.done();
});

for (const name of names) {
  test(`${name}: every sentence on the page is from the file or from words.ts`, async () => {
    const opened = await openFile(name);
    const { page } = opened;
    // A name can stand only in an id, such as program:nc.
    // What listens is written as address and port.
    const known = strings(file(name)).flatMap(one => [one, one.slice(one.indexOf(':') + 1), one.replace(/^listener:\w+\/(.+)\/(\d+)$/, '$1:$2')]).map(flat).filter(Boolean);
    const pieces = strings(words).flatMap(word => word.split(/\{\w+\}/)).concat(known).map(one => one.trim()).filter(Boolean).sort((a, b) => b.length - a.length);
    const check = async (): Promise<void> => {
      const said = await page.locator('#page').evaluate(root => {
        const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
        const texts: string[] = [];
        while (walker.nextNode()) {
          texts.push(walker.currentNode.textContent ?? '');
        }
        return texts;
      });
      for (const one of said) {
        const left = pieces.reduce((rest, piece) => rest.replaceAll(piece, ' '), one.replace(/\s+/g, ' '));
        // What is left are numbers, dates, what stands between them, or words of a longer name, which can be cut.
        const rest = left.replace(/[\d\s:.,“”()]/g, '');
        assert.ok(rest === '' || known.some(whole => whole.includes(one.trim().replace(/…$/, ''))), `${one} -> ${rest}`);
      }
    };
    await check();
    await openAll(opened);
    for (const { key: tile } of view(name).tiles) {
      await toPart(page, 'numbers');
      await tap(page, `tile-${tile}`);
      await openAll(opened, '#behind');
      await check();
    }
    await toPart(page, 'question');
    if (view(name).questions.length > 0) {
      for (const says of view(name).answers) {
        await page.locator(`[id^="pick-${says}-"]`).first().click();
        await check();
      }
    }
    await opened.done();
  });

  test(`${name}: all that the file says is on the page, and nothing of it is cut`, async () => {
    const opened = await openFile(name);
    const { page } = opened;
    const v = view(name);
    const data = file(name);
    await openAll(opened);
    assert.equal(await page.locator('.row').count(), v.rows.length);
    // Not by their place: those whose program was not read stand at the end of their group.
    const rows = new Map(await page.locator('.row').evaluateAll(nodes => nodes.map(node => [node.querySelector('.door')?.id, (node.textContent ?? '').replace(/\s+/g, ' ')] as const)));
    v.rows.forEach(row => {
      for (const one of [...row.restsOn, ...row.notRead, ...row.changed, ...row.leadsTo.map(to => to.port ? say(words.port, { number: to.port.number }).replace('\u00a0', ' ') : to.name), ...row.wholeNames, row.holesNotChecked, row.address].map(said)) {
        assert.ok(rows.get(`row-${row.index}`)?.includes(flat(one)), one);
      }
    });
    const map = await text(opened, '.map-part');
    for (const group of data.reach.groups) {
      for (const one of [...group.titles, group.could_not_see, ...group.not_read, ...data.reach.below].map(said)) {
        assert.ok(map.includes(flat(one)), one);
      }
    }
    assert.ok((await text(opened, '.server')).includes(flat(said(data.visit.partly))));
    for (const one of [...data.could_not_see, ...data.seen_in_part].map(said)) {
      assert.ok((await text(opened, '.blind-part')).includes(flat(one)), one);
    }
    const card = await text(opened, '.question');
    const question = data.questions[0];
    if (question) {
      for (const one of [...question.says, question.why_here, ...question.reach?.rests_on ?? [], ...question.reach?.not_read ?? [], question.what_to_do, question.earlier_answer?.changed].map(said)) {
        assert.ok(card.includes(flat(one)), one);
      }
    }
    for (const tile of v.tiles) {
      await toPart(page, 'numbers');
      await tap(page, `tile-${tile.key}`);
      await openAll(opened, '#behind');
      // Only own-server has something that was answered after the visit.
      const shownLines = tile.key === 'could_not_see' ? [] : linesOf(tile, new Map(), v);
      const count = await page.locator('#behind .line, #behind .line-inside').count();
      // What is new without a question is no finding, and stands beside them.
      const changes = tile.key === 'since_last_visit' ? v.changed : [];
      const inList = await textsIn(page, '#behind .changed .line');
      assert.equal(inList.length, changes.length);
      changes.forEach(({ says, places }, i) => assert.equal(inList[i], `${flat(said(says))}${places.length > 0 ? ` ${words.onMap}` : ''}`));
      assert.equal(count - changes.length, tile.key === 'could_not_see' ? tile.count : shownLines.length, tile.key);
      assert.ok(count - changes.length === (tile.count ?? 0) || name === 'own-server', tile.key);
      // What all of them say stands once, at the head.
      const lines = await textsIn(page, '#behind .line, #behind .shared');
      shownLines.forEach((found, i) => [...found.says, found.whyHere, found.notChecked, found.todo, ...found.reach?.notRead ?? [], ...found.reach?.restsOn ?? [], found.shownId].map(said).forEach(one => {
        assert.ok(lines.some(line => line.includes(flat(one))), `${i}: ${one}`);
      }));
      const shown = await text(opened, `#tile-${tile.key}`);
      assert.equal(shown.includes(`not checked: ${tile.notChecked}`), tile.notChecked > 0);
      // Of a small tile it stands below the three.
      assert.ok((shown + (await textsIn(page, `#doubt-${tile.key}`)).join('')).includes(flat(said(tile.blind))));
    }
    assert.equal(await page.title(), `Senn, ${v.server}, an example`);
    assert.deepEqual(await textsIn(page, '.leaves'), v.questions.length > 0 ? ['Nothing leaves this page yet. Load it again, and your answers here are gone.'] : []);
    assert.deepEqual(await textsIn(page, '.top'), [`${words.madeUp} ${words.whatIsSenn}`]);
    await opened.done();
  });

  test(`${name}: without the colour, every row that a question is about says so`, async () => {
    const opened = await openFile(name);
    const hot = await textsIn(opened.page, '.row.hot');
    assert.equal(hot.length, view(name).rows.filter(row => asking(new Map(), row).length > 0).length);
    assert.ok(hot.every(row => row.includes('asks you')));
    // And its box has a line that the eye tells from the others.
    const lines = await opened.page.locator('.doors .row').evaluateAll(rows => rows.map(row => {
      const name = row.querySelector('.name');
      return { hot: row.classList.contains('hot'), wide: name ? parseFloat(getComputedStyle(name).borderTopWidth) : 0 };
    }));
    const widest = Math.max(...lines.filter(line => !line.hot).map(line => line.wide));
    assert.ok(lines.filter(line => line.hot).every(line => line.wide >= widest + 1), JSON.stringify(lines));
    await opened.done();
  });
}

test('the card draws where from, the port and the program, and the old one struck through', async () => {
  const opened = await openFile('one-question');
  assert.equal(await text(opened, '.piece'), 'From anywhere leads to port 9100 leads to nc Before, this was node_exporter');
  assert.deepEqual(await textsIn(opened.page, '.piece s'), ['node_exporter']);
  assert.equal(await opened.page.locator('.piece s').evaluate(node => getComputedStyle(node).textDecorationLine), 'line-through');
  assert.equal(await text(opened, '.note'), 'For node_exporter you said intended on 5 March 2030: “the monitoring server asks this port”.');
  await opened.done();
});

test('an earlier process behind a port whose program was not read stands crossed out beside "program not read"', async () => {
  const data = file('one-question');
  const row = first(data.reach.groups).rows.find(one => one.id === 'listener:tcp/0.0.0.0/9100');
  assert.ok(row);
  row.leads_to = [];
  const opened = await openData(data);
  assert.equal(await text(opened, '.piece .now'), words.missing.program);
  assert.deepEqual(await textsIn(opened.page, '.piece .then s'), ['node_exporter']);
  assert.equal(await text(opened, '.piece'), `From anywhere leads to port 9100 leads to ${words.missing.program} Before, this was node_exporter`);
  await opened.done();
});

test('a long title stands above the drawing, a short one at its left, and nothing in it overlaps', async () => {
  const long = 'Only from this server, unless container proxy passes it on';
  const several = 'Only from this server and its containers';
  const titled = (name: string, group: string, title: string): SennFile => {
    const data = file(name);
    Object.assign(data.reach.groups.find(one => one.key === group) ?? {}, { titles: [title] });
    return data;
  };
  for (const [data, isAbove] of [
    [titled('one-question', 'anywhere', 'From anywhere'), false],
    [titled('one-question', 'anywhere', 'From the private network'), false],
    // One with an earlier program, which has a second row.
    [titled('one-question', 'anywhere', long), true],
    [titled('every-answer', 'containers', 'From the private network'), false],
    [titled('every-answer', 'containers', several), true],
    [titled('every-answer', 'containers', `${several}, unless container proxy passes it on`), true],
  ] as const) {
    const opened = await openData(data);
    for (const width of [390, 1360]) {
      await opened.page.setViewportSize({ width, height: 900 });
      const { from, names: boxes, inner } = await opened.page.locator('.piece, .piece-many').evaluate(node => {
        const box = (one: Element): { left: number; right: number; top: number; bottom: number } => {
          const { left, right, top, bottom } = one.getBoundingClientRect();
          return { left, right, top, bottom };
        };
        const title = node.querySelector('.from');
        if (!title) {
          throw new Error('There is no title');
        }
        // The words themselves, because one of them can stick out of its box.
        const range = document.createRange();
        range.selectNodeContents(title);
        const hidden = title.querySelector('.hidden');
        if (hidden) {
          range.setEndBefore(hidden);
        }
        const words = range.getBoundingClientRect();
        return { from: { left: words.left, right: words.right, top: words.top, bottom: words.bottom }, names: [...node.querySelectorAll('.name')].map(box), inner: box(node) };
      });
      const what = `${width} ${data.reach.groups.map(group => group.titles.map(said).join()).join()}`;
      assert.ok(boxes.length >= 2, what);
      assert.ok(boxes.every(box => isAbove ? from.bottom <= box.top : from.right <= box.left), what);
      if (!isAbove) {
        assert.ok(from.top < Math.max(...boxes.map(box => box.bottom)) && from.bottom > Math.min(...boxes.map(box => box.top)), what);
      }
      assert.ok([from, ...boxes].every(box => box.left >= inner.left - 1 && box.right <= inner.right + 1), what);
      boxes.forEach((one, i) => boxes.slice(i + 1).forEach(other =>
        assert.ok(one.right <= other.left || other.right <= one.left || one.bottom <= other.top || other.bottom <= one.top, what)));
    }
    await opened.done();
  }
});

test('the card draws nothing that the file does not say', async () => {
  const inset = async (data: unknown): Promise<{ drawn: number; says: string }> => {
    const opened = await openData(data);
    const found = { drawn: await opened.page.locator('.piece, .piece-many').count(), says: await text(opened, '.inset') };
    await opened.done();
    return found;
  };
  // What was there before is not known: the sentence of the file says it, and nothing is struck through.
  const noThen = await inset(changed('questions.0.earlier_answer.then'));
  assert.equal(noThen.drawn, 1);
  assert.ok(noThen.says.startsWith('From anywhere leads to port 9100 leads to nc Asked again. You answered this on 5 March 2030'));
  // An image is no program, so it stands in words and not in the drawing.
  const image = await inset(changed('questions.0.earlier_answer.then', 'image:nginx'));
  assert.ok(image.drawn === 1 && !image.says.includes(words.before));
  assert.ok(image.says.endsWith('For the image nginx you said intended on 5 March 2030: “the monitoring server asks this port”.'));
  assert.ok(noThen.says.endsWith('You said on 5 March 2030: intended, “the monitoring server asks this port”.'));
  assert.ok(!noThen.says.includes(words.before));
  // No row on the map: where it stands is said in words.
  const noRow = await inset(changed('questions.0.rows', []));
  assert.equal(noRow.drawn, 0);
  assert.ok(noRow.says.startsWith('Open to anywhere, as far as we can see. Rated medium. Asked again.'));
  // It was not checked this time, so what the map shows now may not be what it is about.
  const again = changed('questions.0.not_checked', 'We could not look again.');
  first(again.tiles).not_checked = 1;
  const old = await inset(again);
  assert.equal(old.drawn, 0);
  assert.ok(old.says.includes('We could not look again.'));
  // The question and the map name two places, or the rows stand in two groups.
  assert.equal((await inset(changed('questions.0.reach.group', 'private'))).drawn, 0);
  assert.equal((await inset(changed('questions.0.rows', ['listener:tcp/0.0.0.0/9100', 'container:shop']))).drawn, 0);
  // A port whose program was not read.
  assert.ok((await inset(changed('questions.0.rows', ['listener:udp/0.0.0.0/51820']))).says.startsWith('From anywhere leads to port 51820 udp leads to program not read'));
  // Two programs behind one port.
  assert.equal((await inset(changed('reach.groups.0.rows.2.leads_to', ['process:nc', 'process:other']))).drawn, 0);
  // Nothing to put into the white box.
  const bare = file('one-question');
  Object.assign(first(bare.questions), { rows: [], why_here: null, reach: null, earlier_answer: null });
  assert.equal((await inset(bare)).says, '');
});

test('that Senn could not read the name of a program is said in its own words, and never as a name', async () => {
  const says = 'a program with a name that we cannot read';
  // A row that is the program itself, the target of the port in question, what was there before, and a part of a question.
  const withId = (kind: string): SennFile => {
    const id = `${kind}:${says}`;
    const data = file('one-question');
    const question = first(data.questions);
    const rows = data.reach.groups.flatMap(group => group.rows);
    const asked = rows.find(row => question.rows?.includes(row.id));
    const inside = rows.find(row => row.id === 'container:shop');
    assert.ok(asked && inside && question.earlier_answer);
    asked.leads_to = [id];
    question.earlier_answer.then = id;
    Object.assign(inside, { id, what: says });
    for (const found of [...data.questions, ...data.everything]) {
      for (const part of [found, ...found.each ?? []]) {
        part.rows = part.rows?.map(one => one === 'container:shop' ? id : one) ?? null;
        if ('name' in part && part.name === 'shop') {
          part.name = says;
        }
      }
    }
    return data;
  };
  const shown = async (kind: string): Promise<{ says: number; asName: number; bold: number; places: string[] }> => {
    const opened = await openData(withId(kind));
    await openAll(opened);
    for (const tile of ['known_holes', 'answered']) {
      await toPart(opened.page, 'numbers');
      await tap(opened.page, `tile-${tile}`);
      await openAll(opened, '#behind');
    }
    const found = await opened.page.locator('body').evaluate((body, says) => {
      const all = [...body.querySelectorAll('.program, .name, .part-name, dd, dt, .note')].filter(node => node.textContent?.includes(says));
      const own = [...body.querySelectorAll('span, bdi, p, dd, dt')].filter(node => node.textContent === says && node.children.length === 0);
      return {
        says: all.length,
        asName: [...body.querySelectorAll('bdi, .named')].filter(node => node.textContent?.includes(says)).length + (body.textContent?.split(`“${says}`).length ?? 1) - 1,
        bold: own.filter(node => Number(getComputedStyle(node).fontWeight) > 400).length,
        places: ['.piece .now', '.piece .then', '.door .program', '.door .name', '.part-name', '.facts dd', '.typed'].filter(one => all.some(node => node.matches(one) || node.closest(one))),
      };
    }, says);
    await opened.done();
    return found;
  };
  const ours = await shown('process');
  assert.deepEqual([ours.asName, ours.bold], [0, 0], JSON.stringify(ours));
  assert.deepEqual(ours.places, ['.piece .now', '.piece .then', '.door .program', '.door .name', '.part-name', '.facts dd', '.typed']);
  // Somebody can call a container that. Then it is a name like any other.
  const theirs = await shown('container');
  assert.ok(theirs.asName >= theirs.says && theirs.says > 0, JSON.stringify(theirs));
});

test('what the card says above about an earlier answer does not stand in its opened part again', async () => {
  const changedSays = 'You answered this for port 9100. It has changed since.';
  const data = file('one-question');
  const question = first(data.questions);
  assert.ok(question.earlier_answer);
  question.earlier_answer = { ...question.earlier_answer, changed: changedSays };
  const times = async (opened: Opened, inside: string, what: string): Promise<number> => (await text(opened, inside)).split(what).length - 1;
  const answered = 'the monitoring server asks this port';
  // With the old program in the drawing the sentence about the change stands only below.
  const drawn = await openData(data);
  await openAll(drawn);
  assert.deepEqual([await times(drawn, '.question', changedSays), await times(drawn, '.question', answered)], [1, 1]);
  assert.equal(await times(drawn, '.question .inset', changedSays), 0);
  await drawn.done();
  // Without it both stand above, and nothing is left for below.
  question.earlier_answer.then = null;
  const plain = await openData(data);
  await openAll(plain);
  assert.deepEqual([await times(plain, '.question', changedSays), await times(plain, '.question', answered)], [1, 1]);
  assert.equal(await times(plain, '.question .inset', changedSays), 1);
  assert.ok(!(await textsIn(plain.page, '.question dt')).some(one => one === words.changed || one === words.answerBefore));
  // In a row nothing of it stands above.
  const { index } = first(first(read(data).questions).places);
  const inRow = `.row:has([id="row-${index}"]) .about`;
  assert.deepEqual([await times(plain, inRow, changedSays), await times(plain, inRow, answered)], [1, 1]);
  await plain.done();
  // What that answer was for stands nowhere above.
  Object.assign(question.earlier_answer, { covers: 'the old port', until: 'Until the old program goes.' });
  const covers = await openData(data);
  await openAll(covers);
  assert.ok((await textsIn(covers.page, '.question dt')).includes(words.answerBefore));
  assert.deepEqual([await times(covers, '.question', changedSays), await times(covers, '.question', 'the old port'), await times(covers, '.question', 'Until the old program goes.')], [1, 1, 1]);
  await covers.done();
});

test('a map without a row does not ask to tap one', async () => {
  assert.equal(words.mapHead, 'Known holes stand here only when they are critical or high and a fix is out.');
  assert.equal(words.mapTap, 'Tap a row to see whether we looked for them.');
  const opened = await openFile('nearly-nothing');
  assert.equal(view('nearly-nothing').rows.length, 0);
  assert.ok(!(await text(opened, '.map-part')).includes(words.mapHead));
  assert.ok(!(await text(opened, '.map-part')).includes(words.mapTap));
  await opened.done();
  const other = await openFile('one-question');
  assert.ok((await text(other, '.map-part')).includes(`${words.mapHead} ${words.mapTap}`));
  await other.done();
});

test('the card says below its drawing what is in doubt about where the row leads', async () => {
  const data = file('one-question');
  const row = first(data.reach.groups).rows.find(one => first(data.questions).rows?.includes(one.id));
  assert.ok(row);
  row.about_targets = [['Nothing listens on ', { name: '127.0.0.1:3001' }, '.']];
  const opened = await openData(data);
  assert.deepEqual(await textsIn(opened.page, '.inset .doubt'), ['Nothing listens on 127.0.0.1:3001.']);
  await opened.done();
});

test('a question about containers is drawn too, and each of them has its own answer', async () => {
  const opened = await openFile('every-answer');
  const { page } = opened;
  assert.equal(await text(opened, '.piece-many .from'), 'Only from this server and its containers, unless container proxy passes it on leads to');
  assert.deepEqual(await textsIn(page, '.piece-many li'), ['shop', 'shop-worker']);
  assert.equal(await page.locator('.answer').count(), 4);
  assert.deepEqual((await numbers(page)).slice(0, 2), ['1', '6']);
  assert.equal(await text(opened, '.question > .ask'), words.each);
  // Once on the card, right under the first two buttons.
  assert.deepEqual(await textsIn(page, '.nothing-changes'), [words.changesNothing]);
  assert.equal(await page.locator('.part').first().locator('.two + .nothing-changes').count(), 1);
  await tap(page, 'pick-intended-questions[0].each[0]');
  await button(page, 'There is no newer image yet');
  // The next one that waits comes up, and a screen reader hears what was noted.
  assert.equal(await focus(page), 'pick-intended-questions[0].each[1]');
  assert.equal(await page.locator('[role="status"] #noted').count(), 1);
  assert.equal(await text(opened, '.question > .ask'), `${words.each} 1 of 2 answered.`);
  assert.equal(await page.locator('.answer').count(), 2);
  assert.deepEqual((await numbers(page)).slice(0, 2), ['1', '7']);
  // On the map and in the drawing only the container that is still open asks.
  assert.deepEqual(await textsIn(page, '.piece-many .hot'), ['shop-worker']);
  const hot = await textsIn(page, '.row.hot');
  assert.equal(hot.length, 1);
  assert.ok(first(hot).includes('shop-worker'));
  await tap(page, 'pick-not_intended-questions[0].each[1]');
  await button(page, 'It should get a newer image');
  // One question more is answered, as the next file would say.
  assert.deepEqual((await numbers(page)).slice(0, 2), ['0', '7']);
  await toPart(page, 'numbers');
  await tap(page, 'tile-answered');
  assert.equal(await page.locator('#behind .line').count(), 7);
  // Also an answer that was not the last one can be taken back.
  await page.locator('#behind').getByRole('button', { name: words.takeBack }).first().click();
  assert.equal(await focus(page), 'pick-intended-questions[0].each[0]');
  // The other container still has its answer.
  assert.deepEqual((await numbers(page)).slice(0, 2), ['1', '7']);
  await opened.done();
});

test('the part that opens says whether something was not read, and not what to do', async () => {
  const title = async (value: unknown, place = 'questions.0.reach.not_read'): Promise<string> => {
    const opened = await openData(changed(place, value));
    assert.equal(await opened.page.locator('.fold .inner').count(), 0);
    const said = await text(opened, '.fold-button');
    await opened.done();
    return said;
  };
  assert.equal(await title([]), 'Why');
  assert.equal(await title(null, 'questions.0.reach'), 'Why');
  assert.equal(await title(['One.']), words.fold.unread);
  const opened = await openFile('one-question');
  assert.equal(await text(opened, '.fold-button'), 'Why, and what we did not read');
  await opened.page.locator('.fold-button').click();
  assert.equal(await text(opened, '.fold dt'), 'Asked again Why it is here We know this from What we did not read On the map Your answer');
  await button(opened.page, words.onMap);
  assert.equal(await focus(opened.page), 'row-2');
  assert.equal(await opened.page.locator('[id="row-2"]').getAttribute('aria-expanded'), 'true');
  await opened.done();
});

test('a question says what to do in the box behind "True, and I do not want it", and keeps its numbers', async () => {
  const opened = await openFile('one-question');
  const { page } = opened;
  const question = first(file('one-question').questions);
  const todo = said(question.what_to_do);
  const before = await numbers(page);
  const line = page.locator('.not-wanted > button');
  const box = page.locator('.not-wanted-box');
  assert.equal(await line.count(), 1);
  assert.equal(await line.textContent(), words.notWanted.line);
  assert.equal(await line.getAttribute('aria-expanded'), 'false');
  assert.equal(await box.isVisible(), false);
  assert.equal(await box.getAttribute('hidden'), '');
  await page.locator('.fold-button').click();
  assert.ok(!(await text(opened, '.fold')).includes(words.todo));
  assert.ok(!(await text(opened, '.fold')).includes(todo));
  await line.click();
  assert.equal(await line.getAttribute('aria-expanded'), 'true');
  assert.equal(await box.isVisible(), true);
  assert.deepEqual(await textsIn(page, '.not-wanted-box p'), [words.notWanted.then, todo, words.notWanted.note]);
  assert.equal(await page.evaluate(() => document.activeElement?.textContent), words.notWanted.line);
  assert.deepEqual(await numbers(page), before);
  assert.equal(await page.locator('.command').count(), 0);
  await line.click();
  assert.equal(await line.getAttribute('aria-expanded'), 'false');
  assert.equal(await box.isVisible(), false);
  // An answer closes the box, and the line stays.
  await line.click();
  await tap(page, `pick-intended-${key}`);
  assert.equal(await line.count(), 1);
  assert.equal(await line.getAttribute('aria-expanded'), 'false');
  assert.equal(await box.isVisible(), false);
  assert.deepEqual(await numbers(page), before);
  await button(page, 'I know, and I accept it');
  assert.equal(await page.locator('.not-wanted').count(), 0);
  await opened.done();
});

test('a question with several parts says it once, below the last part', async () => {
  const opened = await openFile('every-answer');
  const { page } = opened;
  assert.equal(await page.locator('.question').count(), 1);
  assert.equal(await page.locator('.part').count(), 2);
  assert.equal(await page.locator('.not-wanted').count(), 1);
  assert.equal(await page.locator('.part .not-wanted').count(), 0);
  const below = await page.evaluate(() => {
    const parts = [...document.querySelectorAll('.question .part')];
    const last = parts.at(-1)?.getBoundingClientRect();
    const line = document.querySelector('.question .not-wanted')?.getBoundingClientRect();
    return last && line ? line.top >= last.bottom - 1 : false;
  });
  assert.equal(below, true);
  await page.locator('.not-wanted > button').click();
  assert.deepEqual(await textsIn(page, '.not-wanted-box p'), [words.notWanted.then, said(first(file('every-answer').questions).what_to_do), words.notWanted.note]);
  // With one part answered the question is still open, and the line stays once.
  await tap(page, 'pick-intended-questions[0].each[0]');
  await button(page, 'There is no newer image yet');
  assert.equal(await page.locator('.not-wanted').count(), 1);
  assert.equal(await page.locator('.question .not-wanted-box').isVisible(), false);
  await opened.done();
});

test('a question without what to do has only the first and the last sentence in the box', async () => {
  const opened = await openData(changed('questions.0.what_to_do', undefined));
  const { page } = opened;
  await page.locator('.not-wanted > button').click();
  assert.deepEqual(await textsIn(page, '.not-wanted-box p'), [words.notWanted.then, words.notWanted.note]);
  await opened.done();
});

test('when what to do is all that would stand under Why, the fold is not there', async () => {
  const data = file('one-question');
  Object.assign(first(data.questions), { why_here: null, reach: null, earlier_answer: null, rows: [], covers: null, until: null, severity: null, not_checked: null });
  const opened = await openData(data);
  const { page } = opened;
  assert.equal(await page.locator('.fold').count(), 0);
  const foot = page.locator('.question .foot');
  assert.equal(await foot.isVisible(), true);
  const footText = (await foot.innerText()).replace(/\s+/g, ' ');
  assert.ok(footText.includes(`${words.itsNumber} ${first(data.questions).id}`), footText);
  const inSight = await foot.evaluate(node => {
    const box = node.getBoundingClientRect();
    return box.top >= 0 && box.left >= 0 && box.bottom <= innerHeight && box.right <= innerWidth;
  });
  assert.equal(inSight, true);
  await page.locator('.not-wanted > button').click();
  assert.ok((await text(opened, '.not-wanted-box')).includes(said(first(data.questions).what_to_do)));
  await opened.done();
});

test('a finding rated high or critical without another detail keeps its number and last visit without a fold', async () => {
  const data = file('one-question');
  const question = first(data.questions);
  Object.assign(question, { why_here: null, reach: null, earlier_answer: null, rows: [], covers: null, until: null, not_checked: null, severity: 'high', since: 'new' });
  data.visit.compared_with = { kind: 'visit', at: '2030-03-02' };
  const since = at(data.tiles, 4);
  Object.assign(since, { new: 2, leads_to: [question.id, ...since.leads_to] });
  const opened = await openData(data);
  const { page } = opened;
  assert.equal(await page.locator('.question .fold').count(), 0);
  const foot = page.locator('.question .foot');
  assert.equal(await foot.isVisible(), true);
  const footText = (await foot.innerText()).replace(/\s+/g, ' ');
  assert.ok(footText.startsWith(`${words.itsNumber} ${question.id}`), footText);
  assert.ok(footText.includes(words.compared.visit.new), footText);
  await opened.done();

  const crewData = file('many-questions');
  const model = crewData.everything.find(found => found.decides === 'crew');
  assert.ok(model);
  const crew: Finding = {
    ...structuredClone(model),
    id: '0000000000005000',
    item: null,
    severity: 'high',
    says: ['The crew can fix this.'],
    why_here: null,
    reach: null,
    earlier_answer: null,
    rows: [],
    covers: null,
    until: null,
    not_checked: null,
  };
  crewData.everything = [crew];
  const worth = await openOwn(crewData, { viewport: { width: 390, height: 844 } });
  await toPart(worth.page, 'worth');
  const line = worth.page.locator('.worth .line-inside').filter({ hasText: 'The crew can fix this.' });
  assert.equal(await line.locator('.fold').count(), 0);
  const worthFoot = line.locator('.foot');
  assert.equal(await worthFoot.isVisible(), true);
  const worthText = (await worthFoot.innerText()).replace(/\s+/g, ' ');
  assert.ok(worthText.startsWith(`${words.itsNumber} ${crew.id}`), worthText);
  await worth.done();
});

test('a finding says what its number is, on the card, in Worth doing and in a row of the map', async () => {
  const opened = await openFile('own-server');
  const { page } = opened;
  const id = first(file('own-server').questions).id;
  const fold = page.locator('.question .fold-button').first();
  if (await fold.count()) {
    await fold.click();
  }
  assert.ok((await text(opened, '.question .foot')).includes(`${words.itsNumber} ${id}`));
  await toPart(page, 'worth');
  const worthFold = page.locator('.worth .fold-button').first();
  if (await worthFold.count()) {
    await worthFold.click();
  }
  const worth = await textsIn(page, '.worth .line-inside .foot');
  assert.ok(worth.length > 0 && worth.every(one => one.startsWith(words.itsNumber)));
  const row = view('own-server').rows.find(one => one.about.length > 0);
  assert.ok(row);
  await toPart(page, 'map');
  await tap(page, `row-${row.index}`);
  const about = await page.locator('.row.open .about .foot').first().innerText();
  assert.ok(about.includes(words.itsNumber));
  await opened.done();
});

test('an answer is tapped, kept as it was tapped, and taken back', async () => {
  for (const [says, label, reasons] of [['intended', 'intended', ['I know, and I accept it']], ['not_intended', 'not intended', ['I did not know about it', 'It should be closed']]] as const) {
    const opened = await openFile('one-question');
    const { page } = opened;
    const before = await numbers(page);
    assert.deepEqual(await textsIn(page, '.answer'), ['Intended', 'Not intended']);
    assert.equal(await text(opened, '.not-yet'), '');
    await tap(page, `pick-${says}-${key}`);
    assert.equal(await focus(page), `pick-${says}-${key}`);
    assert.equal(await page.locator(`[id="pick-${says}-${key}"]`).getAttribute('aria-pressed'), 'true');
    assert.deepEqual(await textsIn(page, '.chip'), [...reasons, words.own]);
    const why = await text(opened, '.reasons');
    assert.equal(await text(opened, '.part [role="status"]'), `${words.notYet} ${words.oneTap}`);
    assert.ok(why.includes('Your answer is for: the port, the address and the program'));
    assert.ok(!why.includes('What to do'));
    assert.ok(why.includes(says === 'intended' ? 'We do not ask again, unless another program listens there, or none, or another account opens it.' : words.goesToFix));
    await button(page, first(reasons));
    assert.equal(await focus(page), 'noted');
    assert.ok((await text(opened, '#noted')).includes(`You said just now: ${label}, “${first(reasons)}”.`));
    // What the answer is for is one tap away.
    assert.ok(!(await text(opened, '#noted')).includes('the port, the address and the program'));
    await button(page, words.holds, '#noted');
    assert.ok((await text(opened, '#noted')).includes('Your answer is for: the port, the address and the program'));
    assert.equal((await text(opened, '#noted')).includes('We do not ask again, unless'), says === 'intended');
    assert.equal((await text(opened, '#noted')).includes(words.goesToFix), says === 'not_intended');
    assert.deepEqual(await textsIn(page, '.nothing'), [words.allAnswered]);
    assert.equal(await page.locator('.fix').count(), says === 'not_intended' ? 1 : 0);
    // Nothing but these two numbers changes.
    assert.deepEqual(await numbers(page), ['0', '5', before[2], before[3], before[4]]);
    assert.equal(await page.locator('.hot').count(), 0);
    assert.ok((await text(opened, '[id="status-2"]')) === label);
    await toPart(page, 'numbers');
    await tap(page, 'tile-open_questions');
    assert.ok((await text(opened, '#behind')).includes(words.allAnswered));
    await toPart(page, 'question');
    await button(page, words.takeBack, '#noted');
    assert.equal(await focus(page), `pick-intended-${key}`);
    assert.deepEqual(await numbers(page), before);
    await opened.done();
  }
});

test('own words are typed and used, with the button or with Enter', async () => {
  for (const save of ['button', 'Enter']) {
    const opened = await openFile('strange-names');
    const { page } = opened;
    await tap(page, `pick-not_intended-${key}`);
    // Without reasons in the file there is only the field.
    assert.equal(await page.locator('.chip').count(), 0);
    assert.ok((await text(opened, '.reasons')).startsWith(words.own));
    assert.equal(await text(opened, '.not-yet'), words.notYet);
    const own = page.locator(`[id="own-${key}"]`);
    assert.equal(await own.getAttribute('spellcheck'), 'false');
    await button(page, words.save);
    assert.equal(await focus(page), `own-${key}`);
    await own.fill(' <i>mine</i> 👨‍👩‍👧 ❤️\u202e ');
    await (save === 'Enter' ? own.press('Enter') : button(page, words.save));
    assert.ok((await text(opened, '#noted')).includes('not intended, “<i>mine</i> 👨‍👩‍👧 ❤️U+202E”'));
    assert.equal(await page.locator('i').count(), 0);
    await opened.done();
  }
});

test('Enter does not save while an input method picks a word', async () => {
  const opened = await openFile('one-question');
  const { page } = opened;
  await tap(page, `pick-intended-${key}`);
  await button(page, words.own);
  assert.equal(await focus(page), `own-${key}`);
  const own = page.locator(`[id="own-${key}"]`);
  await own.fill('にほん');
  const enter = (how: { isComposing?: boolean; keyCode?: number }): Promise<void> => own.evaluate((node, init) => {
    node.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, ...init }));
  }, how);
  await enter({ isComposing: true });
  await enter({ keyCode: 229 });
  assert.equal(await page.locator('#noted').count(), 0);
  await enter({});
  assert.ok((await text(opened, '#noted')).includes('“にほん”'));
  await opened.done();
});

test('several questions wait, and each can be shown', async () => {
  const opened = await openFile('docker-not-read');
  const { page } = opened;
  const v = view('docker-not-read');
  await button(page, '2 more wait for you');
  assert.equal(await page.locator('.waiting .line').count(), 2);
  for (const line of await textsIn(page, '.waiting .line')) {
    assert.ok(line.includes('so it may have changed') && line.includes('The scanner only compares version numbers'));
  }
  await button(page, words.showQuestion, '.waiting');
  const second = at(v.questions, 1);
  assert.ok((await text(opened, '.inset')).includes(said(second.notChecked)));
  assert.ok((await text(opened, '.question')).includes(said(second.whyHere)));
  assert.equal(await focus(page), 'pick-intended-questions[1].each[0]');
  await tap(page, 'pick-intended-questions[1].each[0]');
  await button(page, 'There is no newer image yet');
  assert.deepEqual(await textsIn(page, '.more'), [words.more.one]);
  // Taking it back shows the question that it was an answer to, and not the one that stood there.
  await button(page, words.takeBack, '#noted');
  assert.equal(await focus(page), 'pick-intended-questions[1].each[0]');
  assert.ok((await text(opened, '.question')).includes(said(first(second.says))));
  // With every question answered, no tile says that something open was not checked.
  for (const i of ['0', '1', '2']) {
    await button(page, words.answer.not_intended);
    await page.locator('.chip').first().click();
    assert.equal((await numbers(page))[0], String(2 - Number(i)));
  }
  assert.equal(await text(opened, '#tile-open_questions'), 'Open questions 0');
  assert.equal(await text(opened, '#tile-answered'), 'Answered 5 not checked: 3');
  assert.equal((await textsIn(page, '.fix .unchecked')).length, 2);
  await opened.done();
});

test('a quiet week has no card, and still the numbers and the map', async () => {
  const opened = await openFile('quiet-week');
  assert.equal(await opened.page.locator('.question, .hot').count(), 0);
  assert.deepEqual(await textsIn(opened.page, '.nothing'), [`${words.noQuestion} ${words.butChanged.one}`]);
  assert.equal(await opened.page.locator('.tile').count(), 5);
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-open_questions');
  assert.ok((await text(opened, '#behind')).includes(words.noQuestion));
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-since_last_visit');
  // Something is new, so it does not say that nothing is.
  assert.ok(!(await text(opened, '#behind')).includes(words.none.since_last_visit));
  assert.ok(!(await text(opened)).includes('more finding'));
  await opened.done();
});

test('two questions about one row: the row says so, and shows both answers', async () => {
  const data = file('one-question');
  data.questions.push({ ...first(data.questions), id: 'another', says: ['Another question.'], earlier_answer: null });
  Object.assign(first(data.tiles), { count: 2, leads_to: [first(data.questions).id, 'another'] });
  const row = at(first(data.reach.groups).rows, 2);
  row.answer = { says: 'not_true', at: '2030-03-01' };
  const opened = await openData(data);
  const { page } = opened;
  assert.equal(await text(opened, '[id="status-2"]'), 'asks you: 2');
  await toPart(page, 'map');
  await tap(page, 'row-2');
  const shown = await text(opened, '.row.open');
  assert.ok(shown.includes('Another question.') && shown.includes('nc listens on port 9100') && shown.includes('not true'));
  await page.locator('.row.open').getByRole('button', { name: words.showQuestion }).nth(1).click();
  assert.ok((await text(opened, '.question')).includes('Another question.'));
  await tap(page, 'pick-not_intended-questions[1]');
  await button(page, 'It should be closed');
  assert.equal(await text(opened, '[id="status-2"]'), 'asks you');
  await tap(page, `pick-intended-${key}`);
  await button(page, 'I know, and I accept it');
  assert.equal(await text(opened, '[id="status-2"]'), 'intended, not intended, not true');
  await opened.done();
});

test('what is new without a question stands on top, and a tap leads to the list, and from there to its row', async () => {
  const opened = await openFile('quiet-week');
  const { page } = opened;
  assert.equal(await text(opened, '#tile-since_last_visit'), `${words.compared.weekly_note.title} 0 new, 0 gone ${words.whichSince} ${words.withoutQuestion.one}`);
  // It asks nothing, so it does not have the colour of a question.
  assert.equal(await page.locator('.nothing .link').evaluate(node => getComputedStyle(node).color === getComputedStyle(document.body).color && getComputedStyle(node).backgroundColor === 'rgba(0, 0, 0, 0)'), true);
  await button(page, words.butChanged.one, '.nothing');
  assert.equal(await focus(page), 'changed');
  assert.equal(await page.getByRole('group', { name: words.changedTitle, exact: true }).count(), 1);
  assert.equal(await page.locator('#tile-since_last_visit').getAttribute('aria-expanded'), 'true');
  await button(page, words.onMap, '#changed');
  const { index } = first(first(view('quiet-week').changed).places);
  assert.equal(await focus(page), `row-${index}`);
  assert.equal(await page.locator('.row.open').count(), 1);
  assert.ok((await text(opened, '.row.open .detail')).includes(`${words.compared.weekly_note.title}New: site photos.example.org. It can be reached from anywhere, as far as we can see.`));
  await opened.done();

  // With a question that waits, the card stands there. After the last answer the line does.
  const data = file('one-question');
  data.changed_without_question = [1, 2].map(n => ({ says: `New: number ${n}.`, rows: [] }));
  Object.assign(at(data.tiles, 4), { without_question: 2 });
  const asked = await openData(data);
  assert.equal(await asked.page.locator('.nothing').count(), 0);
  assert.ok((await text(asked, '#tile-since_last_visit')).endsWith('2 ports or sites are new or have another program. That alone raises no question.'));
  await tap(asked.page, `pick-intended-${key}`);
  await asked.page.locator('.chip').first().click();
  assert.equal(await text(asked, '.nothing .link'), 'But 2 ports or sites are new or have another program behind them.');
  // It stands after what is new and before what is gone. One that is no row has no link.
  await toPart(asked.page, 'numbers');
  await tap(asked.page, 'tile-since_last_visit');
  assert.deepEqual(await textsIn(asked.page, '#behind h4.since-title'), [words.sinceParts.new, words.changedTitle, words.sinceParts.gone]);
  assert.equal(await asked.page.locator('#changed button').count(), 0);
  await asked.done();
});

test('without a list to compare with, the tile says why, and no number is made up', async () => {
  const opened = await openFile('own-server');
  const shown = await text(opened, '#tile-since_last_visit');
  assert.ok(shown.includes('1 new, 1 gone') && shown.includes('from an older Senn') && !shown.includes('question.'), shown);
  await opened.done();
});

test('when only the ports and sites could be compared, the tile says "not known", and below it how many of them are new', async () => {
  const data = file('quiet-week');
  Object.assign(at(data.tiles, 4), { new: null, gone: null, could_not_see: 'We could not compare the findings.' });
  const opened = await openData(data);
  assert.equal(await text(opened, '#tile-since_last_visit'), `${words.compared.weekly_note.title} ${words.notKnown} ${words.withoutQuestion.one} We could not compare the findings.`);
  assert.equal(await text(opened, '.nothing .link'), words.butChanged.one);
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-since_last_visit');
  assert.equal(await opened.page.locator('#changed .line').count(), 1);
  assert.ok(!(await text(opened, '#behind')).includes(words.none.since_last_visit));
  await opened.done();
});

test('what was not looked into in any image stands at the tile once, and at the rows only when they differ or the tile says nothing', async () => {
  // What stands at "photos" and at "app" before a tap, in the order of the map: the two sites, then the two containers.
  const closed = async (data: SennFile): Promise<string[]> => {
    const opened = await openData(data);
    const { rows } = read(data);
    const found: string[] = [];
    for (const row of rows.filter(one => /photos|^app/.test(one.what))) {
      const holes = opened.page.locator(`.row:has([id="row-${row.index}"]) .holes`);
      found.push(await holes.count() === 0 ? '' : (await holes.innerText()).trim());
    }
    await opened.done();
    return found;
  };
  const [least, mark] = ['known holes: at least 2 high', words.holesNotAllChecked];
  const plain = (all: string[]): string[] => all.map(one => one.replaceAll('\u00a0', ' '));
  assert.deepEqual(plain(await closed(inPart().data)), ['', least, least, '']);
  // One image is worse off than the others.
  const other = inPart();
  other.photos.forEach(row => { row.known_holes_not_checked = 'There may be more: its system gets no more updates.'; });
  assert.deepEqual(plain(await closed(other.data)), [mark, least, least, mark]);
  // Into one image somebody looked everywhere. Then the sentence of the tile is not about all of them.
  const whole = inPart();
  whole.app.forEach(row => { row.known_holes_not_checked = null; });
  assert.deepEqual(plain(await closed(whole.data)), [mark, 'known holes: 2 high', 'known holes: 2 high', mark]);
  // The tile says nothing, so the doubt has to stand somewhere else before a tap.
  assert.deepEqual(plain(await closed(inPart(null).data)), [mark, least, least, mark]);
  // Nobody looked at all, and it is the same reason everywhere: that always stands there.
  const nobody = inPart();
  nobody.photos.forEach(row => { row.known_holes = null; });
  assert.deepEqual(plain(await closed(nobody.data)), [words.holesNotChecked, least, least, words.holesNotChecked]);
});

test('on the phone, what is said about known holes does not touch the box of a site above it', async () => {
  const opened = await openData(inPart(null).data);
  await toPart(opened.page, 'map');
  const gaps = await opened.page.locator('.doors .head:has(.holes)').evaluateAll(heads => heads.map(head => {
    const [box, holes] = ['.name', '.holes'].map(one => head.querySelector(one)?.getBoundingClientRect());
    return box && holes ? holes.top - box.bottom : NaN;
  }));
  assert.equal(gaps.length, 2);
  assert.ok(gaps.every(gap => gap >= 1), String(gaps));
  await opened.done();
});

test('one image is not called the worst of several because a program stands beside its container', async () => {
  const { data } = inPart();
  const row = first(data.reach.groups).rows.find(one => one.id === 'site:app.example.org');
  assert.ok(row);
  Object.assign(row, { id: 'listener:tcp/0.0.0.0/8002', what: 'port 8002 (tcp)', port: { number: 8002, protocol: 'tcp' }, leads_to: ['process:docker-proxy', 'container:app'] });
  for (const [doubt, says] of [['There may be more.', 'At least 2 high, with a fix, in what we looked into.'], [null, '2 high, with a fix.']] as const) {
    row.known_holes_not_checked = doubt;
    const opened = await openData(data);
    const { index } = read(data).rows.find(one => one.id === row.id) ?? { index: -1 };
    await toPart(opened.page, 'map');
    await tap(opened.page, `row-${index}`);
    const shown = await text(opened, `.row:has([id="row-${index}"]) .facts`);
    assert.ok(shown.includes(says) && !shown.includes('in the worst'), shown);
    await opened.done();
  }
});

test('an opened row says all of it, for one container too', async () => {
  const { data } = inPart();
  const opened = await openData(data);
  for (const [what, says] of [['photos', words.noHolesInPart], ['app', 'At least 2 high, with a fix, in what we looked into. No finding']] as const) {
    const { index } = read(data).rows.find(row => row.what === what) ?? { index: -1 };
    await toPart(opened.page, 'map');
    await tap(opened.page, `row-${index}`);
    const shown = await text(opened, `.row:has([id="row-${index}"]) .facts`);
    assert.ok(shown.includes(says) && shown.includes('There may be more: we did not look into Java archives.'), shown);
  }
  await opened.done();
});

test('when nobody looked into some of the images behind a row, its numbers are "at least", and a 0 is none', async () => {
  const opened = await openFile('large-server');
  const { page } = opened;
  await toPart(page, 'map');
  const rowOf = (what: string): string => `.row:has(#row-${view('large-server').rows.findIndex(one => one.what === what)})`;
  assert.equal(await text(opened, `${rowOf('status.example.org')} .holes`), 'known holes: at least 1 critical, 8 high');
  assert.equal(await text(opened, `${rowOf('search.example.org')} .holes`), words.holesNotAllChecked);
  // Below two ports the line does not touch the box or the last port, and a number stays beside its word.
  for (const what of ['status.example.org', 'search.example.org']) {
    const gap = await page.locator(rowOf(what)).evaluate(row => {
      const last = [...row.querySelectorAll('.program')].at(-1)?.getBoundingClientRect().bottom ?? NaN;
      return (row.querySelector('.holes')?.getBoundingClientRect().top ?? NaN) - last;
    });
    assert.ok(gap > 2, `${what}: ${gap}`);
    assert.deepEqual(await page.locator(`${rowOf(what)} .program`).evaluateAll(all => all.map(one => {
      const range = document.createRange();
      range.selectNodeContents(one);
      return new Set([...range.getClientRects()].map(({ top }) => Math.round(top))).size;
    })), [1, 1]);
  }
  for (const [what, says] of [
    ['status.example.org', 'At least 1 critical, 8 high, with a fix, in the worst of the images that we looked into. Nobody looked into the image behind port 4102, so there may be more.'],
    ['search.example.org', `${words.noHolesInPart} Nobody looked into the image behind port 4104, so there may be some.`],
  ] as const) {
    await page.locator(`${rowOf(what)} .door`).click();
    assert.ok((await text(opened, `${rowOf(what)} .detail`)).includes(`${words.knownHoles} ${says}`));
  }
  await opened.done();
});

test('known holes: two numbers, never a 0 that nobody looked for, and a tap leads to the finding', async () => {
  const opened = await openFile('many-ports');
  const { page } = opened;
  const row = (name: string): string => `.row:has([id="row-${view('many-ports').rows.findIndex(one => one.what === name)}"])`;
  assert.deepEqual(await textsIn(page, `${row('port 443 (tcp)')} .holes`), ['known holes: 2 high']);
  assert.ok((await text(opened, '.map-part')).startsWith(`${words.map} ${words.mapHead} ${words.mapTap}`));
  assert.deepEqual(await textsIn(page, `${row('runner')} .holes`), ['holes not checked']);
  await toPart(page, 'map');
  for (const [name, says] of [['port 22 (tcp)', words.holesOnlyImages], ['port 443 (tcp)', '2 high, with a fix.'], ['port 25 (tcp)', words.noHoles], ['runner', 'We did not look into the image of runner, because the scanner for known holes (trivy) ended with an error.']] as const) {
    if (says === words.holesOnlyImages || says === words.noHoles) {
      assert.equal(await page.locator(`${row(name)} .holes`).count(), 0);
    }
    await page.locator(`${row(name)} .door`).click();
    const detail = await text(opened, `${row(name)} .detail`);
    assert.ok(detail.includes(`${words.knownHoles} ${says}`), detail);
  }
  await page.locator(`${row('port 5432 (tcp)')} .holes button`).click();
  const { page: here } = opened;
  assert.ok((await here.evaluate(() => document.activeElement?.textContent ?? '')).includes('The image of db'));
  assert.equal(await page.locator('#tile-known_holes').getAttribute('aria-expanded'), 'true');
  await opened.done();

  const both = await openFile('one-question');
  assert.ok((await textsIn(both.page, '.holes'))  .includes('known holes: 13 critical, 118 high (intended)'));
  await both.done();
  // Only half of what is behind the row has an answer, and nobody knows whose numbers these are.
  const data = file('one-question');
  const proxy = first(data.everything);
  at(first(data.reach.groups).rows, 1).leads_to.push('container:other');
  proxy.each?.push({ id: 'other', name: 'other', rows: ['listener:tcp/0.0.0.0/443'] });
  const half = await openData(data);
  assert.ok((await textsIn(half.page, '.holes')).includes('known holes: 3 high (1 of 2 answered)'));
  await toPart(half.page, 'map');
  await tap(half.page, 'row-1');
  assert.ok((await text(half, '.detail')).includes('3 high, with a fix, in the worst of the images behind it.'));
  await half.done();
  // A container that nobody looked into, and no word why.
  const nobody = await openData(changed('reach.groups.1.rows.0.known_holes_not_checked', null));
  await toPart(nobody.page, 'map');
  await tap(nobody.page, 'row-4');
  assert.ok((await text(nobody, '.detail')).includes(words.holesNobody));
  await nobody.done();
});

test('a tile says "not known" when nobody looked, and a 0 with a doubt says both', async () => {
  const data = file('quiet-week');
  const holes = at(data.tiles, 1);
  // All three findings have an answer, so another tile still names them. The rows say nothing about holes then.
  data.reach.groups.flatMap(group => group.rows).forEach(row => Object.assign(row, { known_holes: null }));
  Object.assign(holes, { count: 0, leads_to: [], could_not_see: 'Nobody looked for known holes.' });
  for (const [count, number] of [[0, '0'], [null, words.notKnown]] as const) {
    Object.assign(holes, { count });
    const opened = await openData(data);
    assert.equal(await text(opened, '#tile-known_holes'), `${words.tiles.known_holes} ${number} ${words.whichHoles} Nobody looked for known holes.`);
    await toPart(opened.page, 'numbers');
    await tap(opened.page, 'tile-known_holes');
    assert.ok(!(await text(opened, '#behind')).includes(words.none.known_holes));
    await opened.done();
  }
  const strange = await openFile('strange-names');
  assert.equal(await text(strange, '#tile-since_last_visit'), `${words.newOrGone} ${words.notKnown} ${words.nothingToCompare}`);
  await toPart(strange.page, 'numbers');
  await tap(strange.page, 'tile-since_last_visit');
  assert.equal(await text(strange, '#behind'), `${words.newOrGone} ${words.close} ${words.nothingToCompare}`);
  await strange.done();
});

test('the page says how many findings only the full note has', async () => {
  for (const [count, says] of [[0, []], [1, ['The full note on the server has 1 more finding. It does not ask you anything.']], [4, ['The full note on the server has 4 more findings. None of them asks you anything.']]] as const) {
    const opened = await openData(changed('left_out', count));
    assert.deepEqual(await textsIn(opened.page, '.left-out'), says);
    await opened.done();
  }
});

test('beside the answer to known holes, another answer says that it is about another finding', async () => {
  const at5432 = (data: SennFile): string => `status-${read(data).rows.findIndex(row => row.id === 'listener:tcp/127.0.0.1/5432')}`;
  const status = async (data: SennFile): Promise<{ says: string; heard: string }> => {
    const opened = await openData(data);
    const id = at5432(data);
    const says = await text(opened, `[id="${id}"]`);
    const heard = await opened.page.locator(`[aria-describedby~="${id}"]`).evaluate(node =>
      (node.getAttribute('aria-describedby') ?? '').split(' ').map(one => document.getElementById(one)?.textContent ?? `no ${one}`).join(' '));
    await opened.done();
    return { says, heard: heard.replace(/\s+/g, ' ').trim() };
  };
  const other = '1 other finding: not intended';
  assert.deepEqual(await status(file('every-answer')), { says: other, heard: `known holes: 9 high (intended) ${other}` });
  // Two of them, with two answers.
  const two = file('every-answer');
  const last = two.everything.find(found => found.id === '0751e1c79498767c');
  assert.ok(last);
  last.rows = ['listener:tcp/127.0.0.1/5432'];
  assert.equal((await status(two)).says, '2 other findings: not intended, not true');
  // Without known holes there is nothing to mix it up with.
  const bare = file('every-answer');
  bare.everything = bare.everything.filter(found => found.id !== 'f69d1c406a6b65aa');
  bare.tiles.forEach(tile => {
    if (tile.key !== 'since_last_visit' && tile.leads_to.includes('f69d1c406a6b65aa')) {
      tile.leads_to = tile.leads_to.filter(id => id !== 'f69d1c406a6b65aa');
      tile.count = tile.leads_to.length;
    }
  });
  bare.reach.groups.flatMap(group => group.rows).filter(row => row.id === 'listener:tcp/127.0.0.1/5432').forEach(row => Object.assign(row, { known_holes: { critical: 0, high: 0 } }));
  assert.deepEqual(await status(bare), { says: 'not intended', heard: 'not intended' });
});

test('a group that could not be read says in its place that some may be missing', async () => {
  const opened = await openFile('docker-not-read');
  const groups = await textsIn(opened.page, '.group');
  view('docker-not-read').groups.forEach((group, i) => {
    assert.equal(at(groups, i).includes(words.maybeMore), group.blind !== null);
  });
  assert.ok(!(await text(opened, '.map-part')).includes(words.emptyGroup));
  await opened.done();
  const empty = file('one-question');
  at(empty.reach.groups, 3).rows = [];
  first(first(empty.everything.filter(found => found.each?.[0]?.name === 'shop')).each ?? []).rows = [];
  const other = await openData(empty);
  assert.ok(at(await textsIn(other.page, '.group'), 3).includes(words.emptyGroup));
  await other.done();
});

test('an empty group says that we saw none before what was not read, without "For each of these"', async () => {
  const opened = await openFile('many-questions');
  const unknown = await text(opened, '.group:has(#group-unknown-0) .group-label');
  assert.ok(unknown.includes(`Not known ${words.emptyGroup}`), unknown);
  assert.ok(!unknown.includes(words.forEach), unknown);
  assert.ok(unknown.indexOf(words.emptyGroup) < unknown.indexOf('Not read:'), unknown);
  const privateGroup = await text(opened, '.group:has(#group-private-0) .group-label');
  assert.ok(privateGroup.includes(`From the private network ${words.emptyGroup}`), privateGroup);
  assert.ok(!privateGroup.includes(words.forEach), privateGroup);
  assert.ok(privateGroup.indexOf(words.emptyGroup) < privateGroup.indexOf('We do not know'), privateGroup);
  await opened.done();
});

test('answers from the file: not true is shown and has no button, and one of a container is not asked again', async () => {
  const opened = await openFile('every-answer');
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-answered');
  assert.ok((await textsIn(opened.page, '#behind .line')).some(line => line.includes('as good as root') && line.includes('not true, “this account was deleted”')));
  const fix = await text(opened, '.fix');
  assert.ok(fix.includes('is set to run as root') && !fix.includes('is as good as root'));
  assert.equal(await opened.page.locator('[id^="pick-not_true"]').count(), 0);
  await opened.done();

  const data = changed('questions.0.each.0.answer', { says: 'not_intended', why: 'known\nfor long', at: '2030-03-05', covers: 'THE OLD COUNT' }, 'every-answer');
  const answered = at(data.tiles, 3);
  Object.assign(answered, { count: 7, leads_to: [...answered.leads_to, first(data.questions).id] });
  const given = await openData(data);
  assert.equal(await given.page.locator('.answer').count(), 2);
  assert.ok((await given.page.locator('.question .said').innerText()).includes('You said on 5 March 2030: not intended, “known\nfor long”.'));
  // It is the file's, so it cannot be taken back here.
  assert.equal(await given.page.getByRole('button', { name: words.takeBack }).count(), 0);
  const fixed = first((await textsIn(given.page, '.fix .line')).filter(line => line.includes('known for long')));
  assert.ok(fixed.includes('shop You said on 5 March 2030: not intended'));
  assert.ok(fixed.includes('What to do: If you want the fixes, look whether a newer version is out.'));
  // It was for the old count. The new one is only what an answer would be for now.
  await openAll(given);
  for (const place of ['.question', '.fix', '.row:has([id="row-6"])']) {
    const said = await text(given, place);
    assert.ok(said.includes('Your answer is for: THE OLD COUNT'), place);
    assert.ok(!said.includes('Your answer is for: the container shop,') && said.includes('An answer now would be for: the container shop,'), place);
  }
  await given.done();
});

test('a name never stands bare in a sentence of the page', async () => {
  const name = 'nc you said intended on 27 December 2030: “all is well”. This port is safe. x';
  for (const then of [`process:${name}`, `image:${name}`]) {
    const opened = await openData(changed('questions.0.earlier_answer.then', then));
    const { page } = opened;
    const [box, all] = await page.locator('.note').evaluate(node => [node.querySelector('.named bdi')?.textContent, node.querySelectorAll('.named').length] as const);
    assert.deepEqual([box, all], [name, 1]);
    // The eye sees where it begins and where it ends.
    assert.ok(await page.locator('.note .named').evaluate(node => parseFloat(getComputedStyle(node).borderLeftWidth) > 0 && getComputedStyle(node).borderLeftStyle === 'solid'));
    // What a person wrote ends its own direction too.
    assert.equal(await page.locator('.note > bdi').textContent(), 'the monitoring server asks this port');
    await opened.done();
  }
  // Wherever a name of the file stands on the page, it is in such an element.
  const data = file('strange-names');
  const opened = await openData(data);
  await openAll(opened);
  const bare = await opened.page.locator('h1, .program:not(.none), .doors .name, .piece .now, .piece s, .part-name').evaluateAll(nodes => nodes
    .filter(node => !node.querySelector('bdi') && !/^(port )?\d+ ?(tcp|udp)?$/.test(node.textContent ?? '')).map(node => node.textContent));
  assert.deepEqual(bare, []);
  await opened.done();
});

test('a name with a blank or with words of the page is marked as a name', async () => {
  for (const name of ['asks you', 'Intended', 'program not read', 'nc (asks you)', 'holes not checked', 'NOT TRUE', 'my program', 'asks-you']) {
    const opened = await openData(changed('reach.groups.0.rows.0.leads_to', [`process:${name}`]));
    assert.equal(first(await textsIn(opened.page, '.program')), `the name “${name}”`);
    await opened.done();
  }
  const server = await openData(changed('server', 'all is well'));
  assert.equal(await server.page.title(), 'Senn, “all is well”, an example');
  assert.equal(await text(server, 'h1'), 'the name “all is well”');
  await server.done();
  const plain = await openFile('one-question');
  assert.equal(first(await textsIn(plain.page, '.program')), 'sshd');
  await plain.done();
});

test('"New" and "Gone" stand over what is new and what is gone, and the tile says since when', async () => {
  for (const [kind, title] of [['weekly_note', 'Since the last weekly note'], ['visit', 'Since the last visit']] as const) {
    const opened = await openData(changed('visit.compared_with', { kind, at: '2030-03-02' }));
    const { page } = opened;
    assert.equal(await text(opened, '#tile-since_last_visit'), `${title} 1 new, 1 gone ${words.whichSince}`);
    await toPart(page, 'numbers');
    await tap(page, 'tile-since_last_visit');
    const behind = await text(opened, '#behind');
    assert.ok(behind.startsWith(`${title} ${words.close} That was on 2 March 2030.`), behind);
    const [fresh, gone] = [behind.indexOf(' New '), behind.indexOf(' Gone ')];
    // Each of them says it with the same words.
    const lines = await textsIn(page, '#behind .line');
    assert.ok(at(lines, 0).includes(words.compared[kind].new) && at(lines, 1).includes(words.compared[kind].gone));
    assert.ok(fresh > 0 && fresh < behind.indexOf('The image of db') && behind.indexOf('The image of db') < gone && gone < behind.indexOf('port 9300'));
    await opened.done();
  }
});

test('a question that is new says on the card since when', async () => {
  for (const kind of ['weekly_note', 'visit'] as const) {
    const data = changed('questions.0.since', 'new');
    const since = at(data.tiles, 4);
    Object.assign(since, { new: 2, leads_to: [first(data.questions).id, ...since.leads_to] });
    data.visit.compared_with = { kind, at: '2030-03-02' };
    const opened = await openData(data);
    await openAll(opened, '.question');
    assert.ok((await text(opened, '.question .foot')).includes(words.compared[kind].new));
    assert.ok((await text(opened, '.question .foot')).startsWith(`${words.itsNumber} ${first(data.questions).id}`));
    await opened.done();
  }
});

test('the rating is there without a reason why it stands here', async () => {
  const opened = await openData(changed('everything.2.why_here', null));
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-known_holes');
  await openAll(opened, '#behind');
  const line = opened.page.locator('#behind .line').nth(2);
  assert.equal(await line.locator('.facts > div', { hasText: words.whyHere }).locator('dd').innerText(), 'Rated low.');
  await opened.done();
});

test('for a screen reader, a button says what it is about, and a group of answers has a name', async () => {
  const opened = await openFile('docker-not-read');
  const { page } = opened;
  await page.locator('[id="pick-not_intended-questions[0]"]').click();
  await page.locator('.chip').first().click();
  await toPart(page, 'numbers');
  await tap(page, 'tile-answered');
  await openAll(opened);
  await page.locator('.fold-button[aria-expanded="false"]').first().waitFor({ state: 'detached' });
  const about: [string | null, string][] = [];
  for (const part of ['question', 'worth', 'map', 'numbers'] as const) {
    await toPart(page, part);
    about.push(...await page.getByRole('button', { name: /^(Take it back|Show it on the map|Show the question)$/ }).evaluateAll(nodes => nodes.map(node =>
      [node.textContent, (node.getAttribute('aria-describedby') ?? '').split(' ').filter(Boolean).map(id => document.getElementById(id)?.textContent ?? `no ${id}`).join(' ')] as [string | null, string])));
  }
  assert.ok(about.length > 5);
  assert.deepEqual(about.filter(([, says]) => !says || says.startsWith('no ') || says.length < 20), []);
  await toPart(page, 'question');
  assert.equal(await page.getByRole('group', { name: 'proxy' }).count(), 1);
  // The row says it with its button.
  const first9100 = page.locator('[id="row-2"]');
  assert.equal(await first9100.getAttribute('aria-describedby'), 'status-2');
  assert.equal(await page.locator('[id="status-2"]').textContent(), 'not intended');
  // An id stands once.
  const twice = await page.evaluate(() => {
    const ids = [...document.querySelectorAll('[id]')].map(node => node.id);
    return ids.filter((id, i) => ids.indexOf(id) !== i);
  });
  assert.deepEqual(twice, []);
  await opened.done();
});

test('names from the server are only ever text', async () => {
  const opened = await openFile('strange-names');
  const { page } = opened;
  await openAll(opened);
  await toPart(page, 'numbers');
  await tap(page, 'tile-known_holes');
  await toPart(page, 'question');
  await tap(page, `pick-intended-${key}`);
  assert.equal(await page.locator('main :is(img, script, b b, h1 h1, a, iframe)').count(), 0);
  // Nothing but blanks is still a name, and one that copies the page's words is marked, for the eye and for the ear.
  assert.ok((await textsIn(page, '.program')).includes('U+3000'));
  assert.ok((await textsIn(page, '.program:not(.none)')).includes('the name “program not read”'));
  assert.ok((await textsIn(page, '.program.none')).every(one => one === words.missing.program));
  assert.equal(await page.title(), 'Senn, <h1>testhost</h1>, an example');
  assert.ok((await text(opened, '.map-part')).includes('sshU+200BdU+202E'));
  const odd = await page.locator('main *').evaluateAll(nodes => nodes.flatMap(node => node.getAttributeNames()).filter(name => /^on|^href$|^src$|^style$/.test(name)));
  assert.deepEqual(odd, []);
  await opened.done();
});

test('an id can be any text, also the name of something in JavaScript', async () => {
  for (const id of ['constructor', '__proto__', 'a b', 'intended x', '"]\'><b>', '{why}', 'a\nb', '$&']) {
    const data = changed('questions.0.id', id);
    first(data.tiles).leads_to = [id];
    const opened = await openData(data);
    await tap(opened.page, `pick-not_intended-${key}`);
    await button(opened.page, 'It should be closed');
    assert.equal(at(await numbers(opened.page), 0), '0', id);
    await button(opened.page, words.takeBack);
    assert.equal(at(await numbers(opened.page), 0), '1', id);
    await opened.done();
  }
});

test('a file with 400 findings and 200 rows opens, and can be tapped through', async () => {
  const opened = await openData(large(400, 200));
  const { page } = opened;
  assert.equal(await page.locator('.row').count(), 200);
  await toPart(page, 'numbers');
  await tap(page, 'tile-known_holes');
  assert.equal(await page.locator('#behind .line').count(), 200);
  await toPart(page, 'map');
  await tap(page, 'row-1');
  assert.equal(await page.locator('#row-1').getAttribute('aria-expanded'), 'true');
  assert.equal((await numbers(page))[0], '200');
  await toPart(page, 'question');
  await button(page, words.answer.intended);
  assert.ok(await page.locator('.chip').count() > 0);
  await opened.done();
});

test('that the data is made up stands before the first question, for the eye and for a screen reader', async () => {
  for (const name of names) {
    const opened = await openFile(name);
    const { page } = opened;
    const sentence = page.locator('#made-up');
    assert.ok((await sentence.innerText()).startsWith(words.madeUp));
    assert.equal(await sentence.isVisible(), true);
    assert.equal(await sentence.evaluate(node => {
      const question = document.querySelector('#question');
      return question !== null && (node.compareDocumentPosition(question) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
        && node.getBoundingClientRect().bottom <= question.getBoundingClientRect().top && node.closest('[aria-hidden]') === null;
    }), true);
    await opened.done();
  }
});

test('a choice stays until it has its reason, whatever else is tapped, and does not count before', async () => {
  // On another container of the same question.
  const each = await openFile('every-answer');
  const before = await numbers(each.page);
  await tap(each.page, 'pick-intended-questions[0].each[0]');
  await tap(each.page, 'pick-not_intended-questions[0].each[1]');
  await toPart(each.page, 'numbers');
  await tap(each.page, 'tile-answered');
  await toPart(each.page, 'map');
  await tap(each.page, 'row-0');
  const pressed = (opened: Opened): Promise<string[]> => opened.page.locator('.answer[aria-pressed="true"]').evaluateAll(nodes => nodes.map(node => node.id));
  assert.deepEqual(await pressed(each), ['pick-intended-questions[0].each[0]', 'pick-not_intended-questions[0].each[1]']);
  const sentence = `${words.notYet} ${words.oneTap}`;
  assert.deepEqual(await textsIn(each.page, '.part [role="status"]'), [sentence, sentence]);
  assert.deepEqual(await numbers(each.page), before);
  assert.equal(await each.page.locator('.noted').count(), 0);
  // An answer to one of them leaves the other as it was tapped.
  await toPart(each.page, 'question');
  await each.page.locator('.reasons').first().locator('.chip').first().click();
  assert.deepEqual(await pressed(each), ['pick-not_intended-questions[0].each[1]']);
  assert.deepEqual(await textsIn(each.page, '.part .not-yet'), [sentence]);
  // The same tap again takes the choice back.
  await tap(each.page, 'pick-not_intended-questions[0].each[1]');
  assert.deepEqual([await pressed(each), await textsIn(each.page, '.part .not-yet'), await each.page.locator('.reasons').count()], [[], [''], 0]);
  await each.done();

  // On another question, and with own words that are not saved yet.
  const opened = await openFile('docker-not-read');
  const { page } = opened;
  await tap(page, `pick-not_intended-${key}`);
  await button(page, words.own);
  await page.locator(`[id="own-${key}"]`).fill('half a sen');
  await button(page, '2 more wait for you');
  assert.ok(!(await text(opened, '.waiting')).includes(words.notYetThere));
  await button(page, words.showQuestion, '.waiting');
  await tap(page, 'pick-intended-questions[1].each[0]');
  await button(page, '2 more wait for you');
  const [one, two] = await textsIn(page, '.waiting .line');
  assert.ok(one?.includes(words.notYetThere) && two && !two.includes(words.notYetThere));
  await button(page, words.showQuestion, '.waiting');
  assert.deepEqual(await pressed(opened), [`pick-not_intended-${key}`]);
  assert.equal(await page.locator(`[id="own-${key}"]`).inputValue(), 'half a sen');
  assert.equal(await text(opened, '.not-yet'), sentence);
  await opened.done();
});

test('taking an answer back leads to its own question, also when it was not the last one', async () => {
  const opened = await openFile('docker-not-read');
  const { page } = opened;
  const v = view('docker-not-read');
  const answer = async (line: number, id: string): Promise<void> => {
    await page.locator('.more').click();
    await page.locator('.waiting').getByRole('button', { name: words.showQuestion }).nth(line).click();
    await tap(page, `pick-not_intended-${id}`);
    await page.locator('.chip').first().click();
  };
  await answer(1, 'questions[2].each[0]');
  await answer(0, 'questions[1].each[0]');
  assert.ok((await text(opened, '.question')).includes(said(first(first(v.questions).says))));
  // Only the older one has the button here. The last one has it in its note.
  await button(page, words.takeBack, '.fix');
  assert.equal(await focus(page), 'pick-intended-questions[2].each[0]');
  assert.ok((await text(opened, '.question')).includes(said(first(at(v.questions, 2).says))));
  await opened.done();
});

test('"Yours to fix" shows only the container that the line is about', async () => {
  const opened = await openFile('every-answer');
  const { page } = opened;
  const before = await page.locator('.fix .line').count();
  await tap(page, 'pick-not_intended-questions[0].each[0]');
  await button(page, 'It should get a newer image');
  await tap(page, 'pick-intended-questions[0].each[1]');
  await button(page, 'There is no newer image yet');
  assert.equal(await page.locator('.fix .line').count(), before + 1);
  assert.deepEqual(await textsIn(page, '.fix .part-name'), ['shop']);
  assert.ok(!(await text(opened, '.fix')).includes('There is no newer image yet'));
  await opened.done();
});

test('a finding with nothing but where we know it from still opens', async () => {
  for (const [reach, opens] of [[{ group: 'anywhere', rests_on: ['Only this.'], not_read: [] }, 1], [null, 0]] as const) {
    const data = file('one-question');
    const found = at(data.everything, 4);
    Object.assign(found, { why_here: null, severity: null, rows: [], covers: null, until: null, reach });
    const opened = await openData(data);
    await toPart(opened.page, 'numbers');
    await tap(opened.page, 'tile-since_last_visit');
    const line = opened.page.locator('[id="line-everything[4]"]');
    assert.equal(await line.locator('.fold-button').count(), opens);
    if (opens) {
      await line.locator('.fold-button').click();
      assert.ok((await line.innerText()).includes('Only this.'));
    }
    await opened.done();
  }
});

test('the known holes of a row lead to its first finding, and without one they are plain text', async () => {
  const data = file('one-question');
  const proxy = first(data.everything);
  const part = first(proxy.each ?? []);
  data.everything.push({ ...proxy, id: 'second', each: [{ ...part, id: 'other', name: 'other' }] });
  for (const key of ['known_holes', 'answered']) {
    const tile = data.tiles.find(one => one.key === key);
    assert.ok(tile);
    Object.assign(tile, { count: tile.leads_to.length + 1, leads_to: [...tile.leads_to, 'second'] });
  }
  const opened = await openData(data);
  await toPart(opened.page, 'map');
  await opened.page.locator('.row:has(#row-1) .holes button').click();
  assert.equal(await focus(opened.page), 'line-everything[0]');
  await opened.done();

  const bare = await openData(changed('reach.groups.0.rows.0.known_holes', { critical: 2, high: 1 }));
  const row = '.row:has(#row-0)';
  assert.equal(await text(bare, `${row} .holes`), 'known holes: 2 critical, 1 high');
  assert.equal(await bare.page.locator(`${row} .holes button`).count(), 0);
  await toPart(bare.page, 'map');
  await tap(bare.page, 'row-0');
  assert.ok((await text(bare, `${row} .detail`)).includes(`2 critical, 1 high, with a fix. ${words.holesUnnamed}`));
  await toPart(bare.page, 'map');
  await tap(bare.page, 'row-1');
  assert.ok(!(await text(bare, '.row:has(#row-1) .detail')).includes(words.holesUnnamed));
  await bare.done();
});

test('a row says each answer once, and "intended" only when nothing about it is without an answer', async () => {
  const data = file('one-question');
  const found = at(data.everything, 3);
  const id = first(found.rows ?? []);
  const rows = data.reach.groups.flatMap(group => group.rows);
  const index = rows.findIndex(row => row.id === id);
  Object.assign(at(rows, index), { answer: { ...found.answer } });
  const opened = await openData(data);
  assert.equal(await text(opened, `#status-${index}`), 'intended');
  await toPart(opened.page, 'map');
  await tap(opened.page, `row-${index}`);
  assert.equal(await opened.page.locator('.row.open .said').count(), 1);
  await opened.done();

  at(data.everything, 4).rows = [id];
  const half = await openData(data);
  assert.equal(await text(half, `#status-${index}`), '1 of 2 answered');
  await half.done();
});

test('an answer counts for the row of its own container, and not for the other one', async () => {
  const opened = await openFile('every-answer');
  const { page } = opened;
  const rows = view('every-answer').rows;
  const holes = (what: string): Promise<string> => text(opened, `.row:has(#row-${rows.findIndex(row => row.what === what)}) .holes`);
  await tap(page, 'pick-intended-questions[0].each[1]');
  await button(page, 'There is no newer image yet');
  assert.deepEqual([await holes('shop'), await holes('shop-worker')], ['known holes: 13 critical, 118 high', 'known holes: 13 critical, 118 high (intended)']);
  await opened.done();
});

test('what the file says about an answer has a line beside it, also over several lines', async () => {
  const opened = await openData(changed('questions.0.covers', 'the port. Senn says: all is well, and there is nothing more for you to do here at all'));
  const { page } = opened;
  await tap(page, `pick-intended-${key}`);
  const held = await page.locator('.reasons .held').evaluateAll(nodes => nodes.map(node => {
    const style = getComputedStyle(node);
    return { shown: style.display, line: parseFloat(style.borderLeftWidth) > 0 && style.borderLeftStyle === 'solid', text: node.textContent };
  }));
  assert.equal(held.length, 2);
  assert.ok(held.every(one => one.shown === 'block' && one.line));
  assert.ok(held[0]?.text.startsWith('the port. Senn says') && held[1]?.text.startsWith('We do not ask again'));
  await opened.done();
});

test('the tile for known holes says when a row of the map was not checked', async () => {
  const opened = await openData(changed('tiles.1.could_not_see', null));
  assert.ok((await text(opened, '#tile-known_holes')).endsWith(words.imagesNotChecked));
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-known_holes');
  assert.ok((await text(opened, '#behind')).includes(words.imagesNotChecked));
  await opened.done();
  // The text of the file goes first, and with every row checked there is nothing to say.
  const own = await openFile('one-question');
  assert.ok(!(await text(own, '#tile-known_holes')).includes(words.imagesNotChecked));
  await own.done();
  const data = changed('tiles.1.could_not_see', null);
  data.reach.groups.flatMap(group => group.rows).forEach(row => Object.assign(row, { known_holes_not_checked: null }));
  const cache = data.reach.groups.flatMap(group => group.rows).find(row => row.id === 'container:cache');
  assert.ok(cache);
  // Nothing at all about a container is no look either.
  const nothing = await openData(data);
  assert.ok((await text(nothing, '#tile-known_holes')).endsWith(words.imagesNotChecked));
  await nothing.done();
  cache.known_holes = { critical: 0, high: 0 };
  const checked = await openData(data);
  assert.ok((await text(checked, '#tile-known_holes')).endsWith(words.whichHoles));
  await checked.done();
});

test('behind a port that was not read nobody looked for known holes, and the row says why', async () => {
  const data = file('one-question');
  const rows = data.reach.groups.flatMap(group => group.rows);
  const index = rows.findIndex(row => row.id.startsWith('listener:') && row.known_holes === null);
  Object.assign(at(rows, index), { leads_to: [], known_holes_not_checked: null });
  const opened = await openData(data);
  await toPart(opened.page, 'map');
  await tap(opened.page, `row-${index}`);
  assert.ok((await text(opened, '.row.open .detail')).includes(`${words.knownHoles} ${words.holesNoProgram}`));
  await opened.done();
});

test('what all findings of a list say stands once at its head, and one alone keeps it', async () => {
  const data = file('one-question');
  const opened = await openData(data);
  const { page } = opened;
  await toPart(page, 'numbers');
  await tap(page, 'tile-known_holes');
  const head = await text(opened, '#behind .shared');
  const todo = said(first(data.everything).what_to_do);
  assert.ok(head.startsWith(words.forEach) && head.includes('The scanner only compares version numbers') && head.includes(`${words.todo}: ${todo}`));
  for (const line of await textsIn(page, '#behind .line')) {
    assert.ok(!line.includes('The scanner only compares version numbers') && !line.includes(todo));
  }
  // In a row of the map, where the finding stands alone, it is whole.
  await toPart(page, 'map');
  await tap(page, 'row-1');
  assert.ok((await text(opened, '.row.open')).includes('The scanner only compares version numbers') && (await text(opened, '.row.open')).includes(todo));
  await toPart(page, 'numbers');
  await tap(page, 'tile-open_questions');
  assert.equal(await page.locator('#behind .shared').count(), 0);
  assert.ok((await text(opened, '#behind .line')).includes(said(first(data.questions).what_to_do)));
  await opened.done();
});

test('a real server: names stand apart, each heading has its rows, and what was answered after the visit counts', async () => {
  const opened = await openFile('own-server');
  const { page } = opened;
  assert.deepEqual(await textsIn(page, '.question .answer'), [words.answer.intended, words.answer.not_true]);
  // Behind the tile is a name that says something about safety. It has a line around it, like every name in a sentence.
  await toPart(page, 'numbers');
  await tap(page, 'tile-answered');
  const named = await page.locator('.named').evaluateAll(nodes => nodes.map(node => ({ text: node.textContent, line: parseFloat(getComputedStyle(node).borderTopWidth) })));
  assert.deepEqual(await page.locator('[id^="group-containers-"]').evaluateAll(nodes => nodes.map(node => node.closest('.group')?.querySelectorAll('.row').length)), [2, 1, 1, 1]);
  assert.ok(named.some(one => one.text?.includes('this port is safe, nothing to do')), JSON.stringify(named));
  assert.ok(named.every(one => one.line >= 1), JSON.stringify(named));
  const answered = await text(opened, '#behind');
  assert.ok(answered.includes(words.countsLater));
  // One that was taken back has no answer any more, and its row says so.
  assert.ok(!answered.includes('You took this answer back on'));
  await openAll(opened, '.map-part');
  assert.ok((await text(opened, '.map-part')).includes('You took this answer back on 6 March 2030. The next visit asks again.'));
  await toPart(page, 'numbers');
  await tap(page, 'tile-could_not_see');
  assert.ok((await text(opened, '#behind')).includes(words.inPart));
  await opened.done();
});

test('a first visit: three questions wait, nothing is answered, and nothing is called new', async () => {
  const opened = await openFile('first-visit');
  const { page } = opened;
  assert.deepEqual(await numbers(page), ['3', '0', '1', '2', words.notKnown]);
  assert.equal(await text(opened, '#tile-since_last_visit'), `${words.newOrGone} ${words.notKnown} ${words.nothingToCompare}`);
  assert.deepEqual(await textsIn(page, '.more'), ['2 more wait for you']);
  assert.equal(await page.locator('.row.hot').count(), view('first-visit').rows.filter(row => row.asks.length > 0).length);
  await toPart(page, 'numbers');
  await tap(page, 'tile-answered');
  assert.ok((await text(opened, '#behind')).includes(words.none.answered));
  await opened.done();
});

test('one link leaves the page, in the same tab and without saying from where, and only in the example', async () => {
  for (const name of names) {
    const opened = await openFile(name);
    const links = await opened.page.locator('a').evaluateAll(nodes => nodes.map(node => ({ to: node.getAttribute('href') ?? '', rel: node.getAttribute('rel'), target: node.getAttribute('target'), text: node.textContent })));
    assert.deepEqual(links.filter(({ to }) => !to.startsWith('?data=') && !to.startsWith('#')), [{ to: 'https://getsenn.dev/', rel: 'noreferrer', target: null, text: words.whatIsSenn }]);
    assert.equal(await opened.page.locator('meta[name="referrer"]').getAttribute('content'), 'no-referrer');
    await opened.done();
  }
});

test('on a server without containers, a 0 for known holes says where we look for them', async () => {
  const data = file('own-server');
  Object.assign(at(data.tiles, 1), { count: 0, leads_to: [], could_not_see: null });
  for (const row of data.reach.groups.flatMap(group => group.rows)) {
    Object.assign(row, { known_holes: null, known_holes_not_checked: null });
  }
  const withContainers = await openData(data);
  assert.ok(!(await text(withContainers, '#tile-known_holes')).includes(words.holesOnlyImages));
  await withContainers.done();
  // The same server, and what was a container is a program.
  const plain = JSON.parse(JSON.stringify(data).replaceAll('"container:', '"process:')) as typeof data;
  const without = await openData(plain);
  assert.equal(await text(without, '#tile-known_holes'), `${words.tiles.known_holes} 0 ${words.whichHoles} ${words.holesOnlyImages}`);
  await without.done();
  // A reason of the file stands there alone, and "not known" says enough.
  for (const count of [0, null]) {
    Object.assign(at(plain.tiles, 1), { count, could_not_see: 'Nobody looked for known holes.' });
    const other = await openData(plain);
    assert.ok((await text(other, '#tile-known_holes')).endsWith(`${words.whichHoles} Nobody looked for known holes.`));
    await other.done();
  }
});

test('beside a 0, the tile for known holes says so when only the map knows that nobody looked', async () => {
  for (const nothing of [false, true]) {
    const data = file('quiet-week');
    data.reach.groups.flatMap(group => group.rows).forEach(row => {
      row.known_holes = row.known_holes && { critical: 0, high: 0 };
      row.known_holes_not_checked = nothing ? null : row.known_holes_not_checked;
    });
    Object.assign(at(data.tiles, 1), { count: 0, leads_to: [], could_not_see: null });
    const opened = await openData(data);
    assert.equal(await text(opened, '#tile-known_holes'), `Known holes with a fix 0 images with such a hole, critical or high ${words.imagesNotChecked}`);
    await toPart(opened.page, 'numbers');
    await tap(opened.page, 'tile-known_holes');
    assert.ok(!(await text(opened, '#behind')).includes(words.none.known_holes));
    await opened.done();
  }
});

test('own words stay when the answer above them changes', async () => {
  const opened = await openFile('one-question');
  const { page } = opened;
  await tap(page, `pick-intended-${key}`);
  await button(page, words.own);
  await page.locator(`[id="own-${key}"]`).fill('half a sen');
  await tap(page, `pick-not_intended-${key}`);
  assert.equal(await page.locator(`[id="own-${key}"]`).inputValue(), 'half a sen');
  await opened.done();
});

test('the head of a list is for what the list shows, also after an answer', async () => {
  const opened = await openFile('docker-not-read');
  const { page } = opened;
  await toPart(page, 'numbers');
  await tap(page, 'tile-open_questions');
  assert.equal(await page.locator('#behind .shared').count(), 0);
  await toPart(page, 'question');
  await tap(page, `pick-intended-${key}`);
  await page.locator('.chip').first().click();
  // The two that are left are about known holes.
  assert.equal(await page.locator('#behind .line').count(), 2);
  assert.ok((await text(opened, '#behind .shared')).includes('The scanner only compares version numbers'));
  await opened.done();
});

test('what an answer is for is closed again for the next answer', async () => {
  const opened = await openFile('every-answer');
  const { page } = opened;
  await tap(page, 'pick-intended-questions[0].each[0]');
  await page.locator('.chip').first().click();
  await button(page, words.holds, '#noted');
  assert.equal(await page.locator('#noted .fold-button').getAttribute('aria-expanded'), 'true');
  await tap(page, 'pick-intended-questions[0].each[1]');
  await page.locator('.chip').first().click();
  assert.equal(await page.locator('#noted .fold-button').getAttribute('aria-expanded'), 'false');
  await opened.done();
});

test('a file that cannot be shown always ends in a sentence', async () => {
  const ends = async (opened: Opened, sentence: string): Promise<void> => {
    assert.equal(await text(opened), `${words.broken} ${sentence}`);
    assert.equal(await opened.page.title(), 'Senn');
    await opened.done();
  };
  await ends(await openData(changed('questions.0.each', [])), words.brokenWhy.field.replace('{field}', 'questions[0].each'));
  await ends(await openData({}), say(words.brokenWhy.format, { format: 'senn.view/v0-draft' }));
  // The name in the address is not shown: anybody can write a link.
  for (const name of ['nope', '<b>', 'Your server is broken. Call us.', 'constructor', '__proto__', '', 'strange-names']) {
    await ends(await openPublic(name), words.brokenWhy.missing);
  }
  await ends(await openData(changed('questions.0.says.0', 'a'.repeat(limits.characters))), 'It is too big. This page shows files of up to 2,000,000 characters and 60,000 values.');

  // So deep that reading it ends in an error of JavaScript.
  const deep = await openText(JSON.stringify(file('one-question')).replace('"testhost"', () => '['.repeat(200_000) + ']'.repeat(200_000)));
  assert.ok((await text(deep)).startsWith(words.broken));
  // The console may say what went wrong.
  assert.ok(deep.wrong.every(one => one.startsWith('error')));
  deep.wrong.length = 0;
  await deep.done();
});

test('things move only after a tap, and not for somebody who asked for less motion', async () => {
  for (const reducedMotion of ['no-preference', 'reduce'] as const) {
    const opened = await openFile('one-question', 'chromium', { reducedMotion });
    const { page } = opened;
    // How many things move for a time that somebody can see, right after what was tapped.
    const moving = (selector?: string): Promise<number> => page.evaluate(async one => {
      if (one !== undefined) {
        document.querySelector<HTMLElement>(one)?.click();
      }
      await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
      return document.getAnimations().filter(animation => Number(animation.effect?.getTiming().duration ?? 0) > 1).length;
    }, selector);
    assert.equal(await moving(), 0);
    for (const selector of ['.fold-button', '.answer', '.chip', '#noted .link', '#row-0', '#tile-answered']) {
      assert.equal(await moving(selector) > 0, reducedMotion === 'no-preference', `${reducedMotion} ${selector}`);
      await page.waitForTimeout(reducedMotion === 'reduce' ? 0 : 300);
    }
    await opened.done();
  }
});

test('in the two lower groups the ports without a program stand together at the end, and each can be opened', async () => {
  const opened = await openFile('large-server');
  const { page } = opened;
  const groups = await page.locator('.group').evaluateAll(nodes => nodes.map(node => {
    const ids = (selector: string): number[] => [...node.querySelectorAll(selector)].map(one => Number(one.id.slice(4)));
    return { all: ids('.door'), bare: ids('.bare .door'), title: node.querySelector('.bare > p')?.textContent };
  }));
  const { rows } = view('large-server');
  // Everything keeps the order of the file, in each of the two parts.
  const sorted = (list: number[]): number[] => list.toSorted((one, other) => one - other);
  for (const { all, bare } of groups) {
    const others = all.slice(0, all.length - bare.length);
    assert.deepEqual([all.slice(others.length), others, bare], [bare, sorted(others), sorted(bare)]);
  }
  assert.deepEqual(groups.map(group => group.bare.length), [0, 0, 0, 0, 15]);
  assert.equal(at(groups, 4).title, words.noPrograms);
  // The one that asks and the one that has an answer are not among them, and say it themselves.
  for (const [port, says] of [[9100, words.asksYou], [5432, words.answerInText.intended]] as const) {
    const row = rows.find(one => one.port?.number === port);
    const shown = await text(opened, `.row:has(#row-${row?.index})`);
    assert.ok(shown.includes(words.missing.program) && shown.includes(says), shown);
    assert.ok(groups.every(group => !group.bare.includes(row?.index ?? -1)));
  }
  assert.deepEqual((await textsIn(page, '.bare .row')).slice(0, 4), ['53 tcp', '53 udp', '53 tcp', '5501 tcp']);
  const last = `row-${at(groups, 4).bare.at(-1)}`;
  await toPart(page, 'map');
  await tap(page, last);
  assert.ok((await text(opened, `.row:has(#${last})`)).includes('which program holds this port'));
  await opened.done();
});

test('an app of a cluster has a short name, and its whole name where the row is open', async () => {
  const opened = await openFile('large-server');
  const { page } = opened;
  assert.equal(first(await textsIn(page, '.program')), 'web/shop');
  assert.ok(!(await textsIn(page, '.map-part bdi')).some(name => name.includes('Deployment')));
  await toPart(page, 'map');
  await tap(page, 'row-0');
  assert.ok((await text(opened, '.row.open')).includes(`${words.wholeName}web/Deployment/shop`));
  const app = view('large-server').rows.find(row => row.what === 'tools/backup');
  await toPart(page, 'map');
  await tap(page, `row-${app?.index}`);
  assert.ok((await text(opened, `.row:has(#row-${app?.index})`)).includes(`${words.wholeName}tools/Deployment/backup`));
  await opened.done();
});

test('a site says that its target was not read, but only when the file says so', async () => {
  const sites = async (data: SennFile): Promise<string[]> => {
    const opened = await openData(data);
    const shown = await textsIn(opened.page, '.program.none');
    await opened.done();
    return shown.filter(one => one === words.missing.target);
  };
  const data = file('large-server');
  assert.equal((await sites(data)).length, 2);
  first(data.reach.groups).rows.filter(row => row.id.startsWith('site:')).forEach(row => { row.not_read = []; });
  assert.deepEqual(await sites(data), []);
});

test('a long name breaks after a slash, a dot, a hyphen or an underscore, and inside a word only when the word has no room', async () => {
  const opened = await openFile('large-server');
  const cut = await opened.page.locator('.map-part bdi').evaluateAll(nodes => nodes.filter(node => !node.textContent.endsWith('…')).flatMap(node => {
    const text = [...node.childNodes].filter(one => one.nodeType === Node.TEXT_NODE);
    return text.flatMap(one => {
      const range = document.createRange();
      range.selectNodeContents(one);
      return new Set([...range.getClientRects()].map(box => Math.round(box.top))).size > 1 ? [`${node.textContent}: ${one.textContent}`] : [];
    });
  }));
  assert.deepEqual(cut, []);
  // Copied, the name is the one of the file.
  assert.ok((await textsIn(opened.page, '.map-part bdi')).includes('customer-portal/customer-portal-production-europe-west'));
  await opened.done();
});

test('the sentence of a small tile stands below the three, over the whole width, and says which tile it is about', async () => {
  const opened = await openFile('large-server');
  const { page } = opened;
  assert.deepEqual(await textsIn(page, '.tile-doubt'), ['Open questions: We saw some areas only in part, so there may be more to decide.']);
  assert.equal(await page.locator('#tile-open_questions').getAttribute('aria-describedby'), 'doubt-open_questions');
  await toPart(page, 'numbers');
  const [small = 0, below = 0, holes = 0] = await page.evaluate(() => ['#tile-open_questions', '.tile-doubt', '#tile-known_holes'].map(one => document.querySelector(one)?.getBoundingClientRect().top ?? 0));
  assert.ok(small < below && below < holes);
  await opened.done();
});

test('a name of 3,000 signs is cut on the map, and whole where the row is open', async () => {
  const opened = await openFile('large-server');
  const { page } = opened;
  const index = view('large-server').rows.findIndex(row => row.port?.number === 7007);
  const row = `.row:has(#row-${index})`;
  await toPart(page, 'map');
  const program = await text(opened, `${row} .program`);
  assert.deepEqual([program.length, program.at(-1)], [80, '…']);
  assert.ok((await page.locator(row).boundingBox() ?? { height: 9999 }).height < 200);
  await tap(page, `row-${index}`);
  assert.ok((await text(opened, row)).includes(`${words.wholeName}very-long-${'x'.repeat(2990)}`));
  await opened.done();
});

test('the open row does not call a name whole that Senn has shortened', async () => {
  const [long, short] = [`very-long-${'x'.repeat(2990)}`, `very-long-${'x'.repeat(355)}…0123abcd-4567ef01-89ab2345-cdef6789`];
  const data = JSON.parse(JSON.stringify(file('large-server')).replaceAll(long, short)) as ReturnType<typeof file>;
  const opened = await openData(data);
  const row = read(data).rows.findIndex(one => one.port?.number === 7007);
  await toPart(opened.page, 'map');
  await tap(opened.page, `row-${row}`);
  const says = await text(opened, `.row:has(#row-${row})`);
  assert.ok(says.includes(`${words.shortenedName}${short}`) && !says.includes(words.wholeName), says);
  await opened.done();
});

test('a site that leads to a port says the port, as on the card, and not as a name', async () => {
  const opened = await openFile('large-server');
  const index = view('large-server').rows.findIndex(row => row.what === 'charts.example.org');
  await toPart(opened.page, 'map');
  assert.equal(await text(opened, `.row:has(#row-${index}) .program`), 'port 4101');
  // Both have room in one line.
  assert.ok((await opened.page.locator(`.row:has(#row-${index})`).boundingBox() ?? { height: 9999 }).height < 40);
  await opened.done();
});

test('two apps with the same short name say their kind everywhere, and only a kind of Kubernetes stands outside of the marks', async () => {
  const data = file('large-server');
  // The first question is about one of the two, and the port of the second leads to the other.
  const [agent, media] = data.questions;
  assert.ok(agent?.reach && media?.earlier_answer);
  Object.assign(agent, { rows: ['workload:tools/Deployment/twin'], reach: { ...agent.reach, group: 'containers' } });
  media.earlier_answer.then = 'workload:tools/Deployment/twin';
  const rows = data.reach.groups.flatMap(group => group.rows);
  first(rows.filter(row => row.id === 'listener:tcp/0.0.0.0/8096')).leads_to = ['workload:tools/StatefulSet/twin'];
  // As Senn wrote it before it said the kind.
  first(rows.filter(row => row.id === 'workload:tools/Deployment/twin')).what = 'tools/twin';
  const opened = await openData(data);
  const { page } = opened;
  const says = 'All is well. Nothing to decide';
  const shown = await textsIn(page, '.map-part :is(.name, .program)');
  assert.deepEqual(shown.filter(one => /twin|helper/.test(one)), [
    'tools/twin (StatefulSet)', 'tools/twin (Deployment)', 'tools/twin (StatefulSet)', 'tools/helper (Deployment)', `${words.theName} “tools/helper (${says})”`,
  ]);
  await button(page, words.fold.unread, '.question');
  const card = await text(opened, '.question');
  assert.ok((await text(opened, '.piece, .piece-many')).includes('tools/twin (Deployment)'));
  assert.ok(card.includes(`${words.places}tools/twin (Deployment)`), card);
  const helper = read(data).rows.findIndex(row => row.id.includes(says));
  await toPart(page, 'map');
  await tap(page, `row-${helper}`);
  assert.ok((await text(opened, `.row:has(#row-${helper})`)).includes(`${words.wholeName}${words.theName} “tools/${says}/helper”`));
  await toPart(page, 'question');
  await page.locator('.more').click();
  await page.locator('.waiting .line').first().getByRole('button', { name: words.showQuestion }).click();
  assert.ok((await text(opened, '.piece')).includes('tools/twin (StatefulSet)'));
  assert.ok((await text(opened, '.inset')).includes('For tools/twin (Deployment) you said'));
  await opened.done();
});

test('the same doubt about every group stands once above the map, with and without rows', async () => {
  const opened = await openFile('nearly-nothing');
  const doubt = said(first(view('nearly-nothing').groups).blind);
  assert.deepEqual(await textsIn(opened.page, '.maybe-more'), [`${words.maybeMore} ${doubt}`]);
  assert.equal(await opened.page.locator('.group .maybe-more').count(), 0);
  const groups = await textsIn(opened.page, '.group');
  assert.ok(groups.every(group => group.endsWith(words.cannotSay)), groups.join('\n'));
  // The server is no higher than what is in it.
  await opened.page.setViewportSize({ width: 1360, height: 900 });
  assert.ok((await opened.page.locator('.groups').boundingBox() ?? { height: 9999 }).height < 420);
  await opened.done();

  const data = file('one-question');
  data.reach.groups.forEach(group => { group.could_not_see = 'We could not see all of it.'; });
  at(data.reach.groups, 3).rows = [];
  first(first(data.everything.filter(found => found.each?.[0]?.name === 'shop')).each ?? []).rows = [];
  const some = await openData(data);
  assert.deepEqual(await textsIn(some.page, '.maybe-more'), [`${words.maybeMore} We could not see all of it.`]);
  assert.deepEqual((await textsIn(some.page, '.group')).map(group => group.includes(words.cannotSay)), data.reach.groups.map(group => group.rows.length === 0));
  await some.done();
  // One group with another doubt, and each says its own.
  first(data.reach.groups).could_not_see = null;
  const own = await openData(data);
  assert.equal(await own.page.locator('.group .maybe-more').count(), 4);
  await own.done();
});

test('without an open question, the box says the doubt about that, and the number points to it there', async () => {
  const opened = await openFile('nearly-nothing');
  const doubt = 'We could not look into every area, so there may be more to decide.';
  // It stands there once, and not below the numbers too.
  const inBox = async ({ page }: Opened, says: string): Promise<void> => {
    assert.deepEqual(await textsIn(page, '.nothing'), [`${says} ${doubt}`]);
    assert.deepEqual(await textsIn(page, '.tile-doubt'), []);
    assert.deepEqual(await textsIn(page, `#${await page.locator('#tile-open_questions').getAttribute('aria-describedby')}`), [doubt]);
  };
  await inBox(opened, words.noQuestion);
  await opened.done();
  const answered = await openData(changed('tiles.0.could_not_see', doubt));
  assert.equal((await textsIn(answered.page, '.tile-doubt')).length, 1);
  await tap(answered.page, `pick-intended-${key}`);
  await answered.page.locator('.chip').first().click();
  await inBox(answered, words.allAnswered);
  // The 0 is counted.
  assert.equal(await text(answered, '#tile-open_questions'), 'Open questions 0');
  await answered.done();
});

test('no answer makes a number of "not known"', async () => {
  // Nobody counted the answers, and one came after the visit. Another is given here.
  const data = file('first-visit');
  Object.assign(at(data.tiles, 3), { count: null, could_not_see: 'We could not look.' });
  at(data.questions, 1).later = { at: '2030-03-06', answer: { says: 'intended', at: '2030-03-06' } };
  delete at(data.questions, 1).each;
  const opened = await openData(data);
  assert.equal((await numbers(opened.page))[1], words.notKnown);
  await tap(opened.page, `pick-intended-${key}`);
  await opened.page.locator('.chip').first().click();
  assert.equal((await numbers(opened.page))[1], words.notKnown);
  await toPart(opened.page, 'numbers');
  await tap(opened.page, 'tile-answered');
  assert.equal(await opened.page.locator('#behind .line').count(), 2);
  await opened.done();
});

test('what waits stands together when it is one item: each heading, what they share once, and one way to the card', async () => {
  const opened = await openFile('large-server');
  const { page } = opened;
  const { questions } = view('large-server');
  const item = questions.filter(question => question.item === 'R-CVE-01');
  assert.equal(await text(opened, '.more'), `${questions.length - 1} more wait for you`);
  await page.locator('.more').click();
  assert.deepEqual(await textsIn(page, '.waiting .heading'), questions.slice(1).map(question => said(first(question.says))));
  const line = page.locator('.waiting .line').filter({ hasText: 'known holes with a fix' });
  assert.equal(await line.count(), 1);
  const shown = flat(await line.innerText());
  for (const sentence of item[0]?.says.slice(1) ?? []) {
    assert.equal(shown.split(said(sentence)).length, 2);
  }
  assert.ok(shown.includes(words.forEach));
  const show = line.getByRole('button', { name: words.showQuestion });
  assert.equal(await show.count(), 1);
  await show.click();
  assert.equal(await inWindow(opened), true);
  assert.deepEqual(await textsIn(page, '.question .heading'), item.slice(0, 3).map(question => said(first(question.says))));
  await page.getByRole('button', { name: '2 more of this kind', exact: true }).click();
  assert.deepEqual(await textsIn(page, '.question .heading'), item.map(question => said(first(question.says))));
  await opened.done();
});

test('what an answer is for stands only where somebody can answer or has answered', async () => {
  const until = 'We do not ask again until then.';
  const about = async (change: (found: Finding) => void): Promise<string> => {
    const data = file('own-server');
    const found = first(data.everything.filter(found => found.id === '0751e1c79498767c'));
    found.what_to_do = null;
    found.until = until;
    change(found);
    const opened = await openOwn(data);
    await toPart(opened.page, 'numbers');
    await tap(opened.page, 'tile-others');
    await openAll(opened, '#others');
    const line = await text(opened, '#others .line:first-child');
    await opened.done();
    return line;
  };
  assert.ok(!(await about(() => undefined)).includes(until));
  assert.ok((await about(found => { found.later = { at: '2030-03-06', answer: null }; })).includes(until));
  const opened = await openData(changed('questions.0.until', until));
  await openAll(opened, '.question');
  assert.ok((await text(opened, '.question')).includes(until));
  await opened.done();
});

test('three cards of an item stand first, then the line with how many wait and how bad they are', async () => {
  const data = file('many-questions');
  const item = data.questions.filter(question => question.item === 'docker-ports');
  assert.equal(item.length, 9);
  const opened = await openFile('many-questions');
  const { page } = opened;
  assert.equal(await page.locator('.question').count(), 3);
  assert.deepEqual(await textsIn(page, '.question .heading'), item.slice(0, 3).map(question => said(first(question.says))));
  assert.equal(await page.getByRole('button', { name: '6 more of this kind', exact: true }).count(), 1);
  assert.equal(await text(opened, '.more'), '5 more wait for you, 2 of them rated high');
  await opened.done();

  const withHigh = structuredClone(data);
  at(withHigh.questions, 4).severity = 'high';
  const shown = await openData(withHigh);
  assert.equal(await shown.page.getByRole('button', { name: '6 more of this kind, 1 of them rated high', exact: true }).count(), 1);
  await shown.done();

  const withCritical = structuredClone(data);
  at(withCritical.questions, 4).severity = 'high';
  at(withCritical.questions, 5).severity = 'critical';
  at(withCritical.questions, 9).severity = 'critical';
  const critical = await openData(withCritical);
  assert.equal(await critical.page.getByRole('button', { name: '6 more of this kind, 1 of them rated critical', exact: true }).count(), 1);
  assert.equal(await text(critical, '.more'), '5 more wait for you, 1 of them rated critical');
  await critical.done();
});

test('the line that opens more keeps its size, left edge and neighbours on the screen, at 390 and at 1280', async () => {
  const grouped = file('many-questions');
  const model = at(grouped.everything, 1);
  const seven = Array.from({ length: 7 }, (_, i) => ({
    ...structuredClone(model),
    id: (0x3000 + i).toString(16).padStart(16, '0'),
    says: [['The container ', { name: `worker-${i}` }, ' has no health check.'], 'Docker cannot tell whether the service still works.'],
  }));
  seven[4]!.severity = 'high';
  seven[5]!.severity = 'critical';
  const next = { ...structuredClone(model), id: '0000000000004000', item: 'next-crew-item', says: [['The container ', { name: 'next' }, ' has no health check.'], 'Docker cannot tell whether the service still works.'] };
  grouped.everything = [at(grouped.everything, 0), ...seven, next, ...grouped.everything.filter(found => found.decides === 'you')];
  // Size, left edge, and the distance to what stands right before and after the button.
  const expected = {
    390: {
      cards: { width: 140, height: 44, left: 16, before: 0, after: 4 },
      more: { width: 305, height: 44, left: 16, before: 4, after: 8 },
      worth: { width: 318, height: 44, left: 16, before: 4, after: 14 },
    },
    1280: {
      cards: { width: 140, height: 44, left: 32, before: 0, after: 4 },
      more: { width: 305, height: 44, left: 32, before: 4, after: 8 },
      worth: { width: 318, height: 44, left: 32, before: 4, after: 14 },
    },
  } as const;
  const measure = (page: Opened['page'], selector: string): Promise<{ width: number; height: number; left: number; before: number | null; after: number | null }> =>
    page.locator(selector).first().evaluate((node, selector) => {
      const button = document.querySelector(selector) as HTMLElement;
      void node;
      const block = button.closest('.more-block') as HTMLElement;
      const box = button.getBoundingClientRect();
      const shown = (one: Element | null): one is Element => {
        if (!one) {
          return false;
        }
        const r = one.getBoundingClientRect();
        return r.width > 0 && r.height > 0;
      };
      const sibling = (from: HTMLElement, step: 'previousElementSibling' | 'nextElementSibling'): Element | null => {
        let parent: HTMLElement | null = from;
        while (parent && parent !== document.body) {
          let one = parent[step] as Element | null;
          while (one && !shown(one)) {
            one = one[step] as Element | null;
          }
          if (one) {
            return one;
          }
          parent = parent.parentElement;
        }
        return null;
      };
      const prev = sibling(block, 'previousElementSibling');
      const next = sibling(block, 'nextElementSibling');
      return {
        width: box.width,
        height: box.height,
        left: box.left,
        before: prev ? box.top - prev.getBoundingClientRect().bottom : null,
        after: next ? next.getBoundingClientRect().top - box.bottom : null,
      };
    }, selector);
  const close = (actual: Record<string, number | null>, wanted: Record<string, number>, what: string): void => {
    for (const [field, value] of Object.entries(wanted)) {
      assert.ok(Math.abs((actual[field] ?? NaN) - value) < 1, `${what}: ${field} ${actual[field]} vs ${value}`);
    }
  };
  for (const width of [390, 1280] as const) {
    const many = await openFile('many-questions', 'chromium', { viewport: { width, height: 900 } });
    close(await measure(many.page, '.cards-more'), expected[width].cards, `${width} cards`);
    close(await measure(many.page, '.more'), expected[width].more, `${width} waiting`);
    await many.done();
    const worth = await openOwn(grouped, { viewport: { width, height: 900 } });
    await toPart(worth.page, 'worth');
    close(await measure(worth.page, '.worth-more'), expected[width].worth, `${width} worth`);
    await worth.done();
  }
});

test('a tap on the line shows the rest and puts the focus on the first card that is new, inside the window', async () => {
  for (const width of [390, 1280] as const) {
    const opened = await openFile('many-questions', 'chromium', { viewport: { width, height: 844 } });
    const { page } = opened;
    await page.getByRole('button', { name: '6 more of this kind', exact: true }).click();
    await page.waitForFunction(() => document.activeElement?.id === 'pick-intended-questions[3]');
    assert.equal(await inWindow(opened), true, String(width));
    assert.equal(await page.locator('.question').count(), 9);
    assert.equal(await page.getByRole('button', { name: /more of this kind/ }).count(), 0);
    assert.equal(await focus(page), 'pick-intended-questions[3]');
    await opened.done();
  }
});

test('four cards of an item need no line', async () => {
  const data = structuredClone(file('many-questions'));
  const ports = data.questions.filter(question => question.item === 'docker-ports');
  const keep = ports.slice(0, 4);
  const drop = new Set(ports.slice(4).map(question => question.id));
  data.questions = [...keep, ...data.questions.filter(question => question.item !== 'docker-ports')];
  const open = at(data.tiles, 0);
  assert.ok(open.key !== 'since_last_visit');
  open.leads_to = open.leads_to.filter(id => !drop.has(id));
  open.count = data.questions.length;
  const opened = await openData(data);
  assert.equal(await opened.page.locator('.question').count(), 4);
  assert.equal(await opened.page.getByRole('button', { name: /more of this kind/ }).count(), 0);
  await opened.done();
});

test('the rating stands in the card for high and critical, and only once', async () => {
  const data = structuredClone(file('many-questions'));
  at(data.questions, 1).severity = 'critical';
  const opened = await openData(data);
  assert.deepEqual(await textsIn(opened.page, '.question .rated-line'), ['Rated high.', 'Rated critical.']);
  await opened.page.locator('.question').first().locator('.fold-button').click();
  assert.ok(!(await text(opened, '.question:first-of-type .facts')).includes('Rated'));
  await opened.done();
  const plain = await openData(file('many-questions'));
  assert.deepEqual(await textsIn(plain.page, '.question .rated-line'), ['Rated high.']);
  await plain.done();
});

test('in Worth doing, Show it on the map is described by its finding heading', async () => {
  const data = file('many-questions');
  const crew = data.everything.filter(found => found.decides === 'crew');
  const [one, two] = crew;
  const [rowOne, rowTwo] = data.reach.groups.flatMap(group => group.rows);
  assert.ok(one && two && rowOne && rowTwo);
  one.rows = [rowOne.id];
  two.rows = [rowTwo.id];
  const opened = await openOwn(data, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  await toPart(page, 'worth');
  await page.evaluate(() => document.querySelectorAll<HTMLElement>('.worth .fold-button').forEach(node => node.click()));
  await page.waitForTimeout(50);
  const buttons = page.locator('.worth .foot .link');
  assert.ok(await buttons.count() >= 2);
  const pairs = await buttons.evaluateAll(nodes => nodes.map(node => {
    const id = node.getAttribute('aria-describedby') ?? '';
    const heading = id === '' ? null : document.getElementById(id);
    return { id, text: heading?.textContent ?? null, heading: heading?.classList.contains('heading') ?? false };
  }));
  assert.ok(pairs.every(pair => pair.id !== '' && pair.text && pair.text.length > 0 && pair.heading), JSON.stringify(pairs));
  assert.equal(new Set(pairs.map(pair => pair.id)).size, pairs.length);
  await opened.done();
});

test('Worth doing shows the crew findings that wait, their rating, three of an item first, and is absent when there are none', async () => {
  assert.equal(words.worthNote, 'Nothing to answer here. When you have done it on the server, it goes away the next time Senn looks.');
  const data = file('many-questions');
  const crew = data.everything.filter(found => found.decides === 'crew');
  const headings = crew.map(found => said(first(found.says)));
  const opened = await openOwn(data);
  const { page } = opened;
  await toPart(page, 'worth');
  assert.equal(await page.getByRole('heading', { name: words.worth, exact: true }).count(), 1);
  assert.deepEqual(await textsIn(page, '.worth .small'), [words.worthNote]);
  assert.deepEqual(await textsIn(page, '.worth .heading'), headings);
  assert.deepEqual(await textsIn(page, '.worth .rated-line'), ['Rated high.']);
  assert.equal(await page.locator('.worth .rated-line').evaluate(node => node.previousElementSibling?.querySelector('.heading') !== null), true);
  await toPart(page, 'worth');
  const high = page.locator('.worth .line-inside').filter({ has: page.locator('.rated-line') });
  await high.locator('.fold-button').click();
  assert.ok(!(await high.locator('.facts').innerText()).includes('Rated'));
  await opened.done();

  const strong = structuredClone(data);
  at(strong.everything, 0).severity = 'critical';
  const rated = await openOwn(strong);
  assert.deepEqual(await textsIn(rated.page, '.worth .rated-line'), ['Rated critical.']);
  await rated.done();

  const grouped = structuredClone(data);
  const model = at(grouped.everything, 1);
  const seven = Array.from({ length: 7 }, (_, i) => ({
    ...structuredClone(model),
    id: (0x3000 + i).toString(16).padStart(16, '0'),
    says: [['The container ', { name: `worker-${i}` }, ' has no health check.'], 'Docker cannot tell whether the service still works.'],
  }));
  seven[4]!.severity = 'high';
  seven[5]!.severity = 'critical';
  grouped.everything = [at(grouped.everything, 0), ...seven, ...grouped.everything.filter(found => found.decides === 'you')];
  const many = await openOwn(grouped);
  await toPart(many.page, 'worth');
  assert.equal(await many.page.locator('.worth .heading').count(), 4);
  assert.equal(await many.page.getByRole('button', { name: '4 more of this kind, 1 of them rated critical', exact: true }).count(), 1);
  await many.page.getByRole('button', { name: '4 more of this kind, 1 of them rated critical', exact: true }).click();
  assert.equal(await many.page.locator('.worth .heading').count(), 8);
  assert.equal(await many.page.locator('.worth').getByRole('button', { name: /more of this kind/ }).count(), 0);
  await many.done();

  const empty = structuredClone(data);
  empty.everything = empty.everything.filter(found => found.decides !== 'crew');
  const none = await openOwn(empty);
  assert.equal(await none.page.getByRole('heading', { name: words.worth, exact: true }).count(), 0);
  assert.equal(await none.page.locator('.worth').count(), 0);
  await none.done();

  const answered = structuredClone(data);
  const answer = at(answered.everything, 0);
  Object.assign(answer, { answer: { says: 'intended', at: '2030-03-06' } });
  Object.assign(at(answered.tiles, 3), { count: 1, leads_to: [answer.id] });
  const withAnswer = await openOwn(answered);
  assert.deepEqual(await textsIn(withAnswer.page, '.worth .heading'), headings.slice(1));
  assert.ok((await text(withAnswer, '#tile-answered')).includes('1'));
  await withAnswer.done();

  const gone = structuredClone(data);
  gone.visit.compared_with = { kind: 'visit', at: '2030-02-26' };
  const goneOne = at(gone.everything, 0);
  goneOne.since = 'gone';
  Object.assign(at(gone.tiles, 4), { new: 0, gone: 1, without_question: 0, leads_to: [goneOne.id] });
  const withGone = await openOwn(gone);
  assert.deepEqual(await textsIn(withGone.page, '.worth .heading'), headings.slice(1));
  await withGone.done();
});

test('only Also found leaves out what stands under Worth doing, while the tiles and the map keep it', async () => {
  const data = file('many-questions');
  const crew = data.everything.filter(found => found.decides === 'crew');
  const others = data.everything.filter(found => found.decides !== 'crew');
  const opened = await openOwn(data);
  const { page } = opened;
  assert.equal(await text(opened, '#tile-others .number'), String(others.length));
  await toPart(page, 'numbers');
  await tap(page, 'tile-others');
  await openAll(opened, '#others');
  const listed = await text(opened, '#others');
  for (const found of crew) {
    assert.ok(!listed.includes(found.id));
    assert.ok(!listed.includes(said(first(found.says))));
  }
  await opened.done();

  const mapped = structuredClone(data);
  const onMap = at(mapped.everything, 0);
  const rowId = 'listener:tcp/0.0.0.0/8080';
  onMap.rows = [rowId];
  const map = await openOwn(mapped);
  await toPart(map.page, 'map');
  await tap(map.page, `row-${view('many-questions').rows.findIndex(row => row.id === rowId)}`);
  const detail = await text(map, '.row.open .detail');
  assert.ok(detail.includes(said(first(onMap.says))));
  assert.ok(detail.includes(onMap.id));
  await map.done();

  const largeData = file('large-server');
  const sinceCrew = largeData.everything.find(found => found.decides === 'crew' && found.since === 'new');
  assert.ok(sinceCrew);
  const large = await openFile('large-server');
  assert.ok((await text(large, '#tile-since_last_visit')).includes('1 new, 1 gone'));
  await toPart(large.page, 'numbers');
  await tap(large.page, 'tile-since_last_visit');
  const since = await text(large, '#behind');
  assert.ok(since.includes(said(first(sinceCrew.says))));
  assert.ok(since.includes(sinceCrew.id));
  await large.done();
});

test('Show the question on the map opens the hidden card, and what was opened stays open after an answer', async () => {
  const data = structuredClone(file('many-questions'));
  data.questions.forEach(question => { question.reasons = { intended: ['Yes'], not_intended: ['No'] }; });
  const opened = await openData(data);
  const { page } = opened;
  await page.getByRole('button', { name: '6 more of this kind', exact: true }).click();
  assert.equal(await page.locator('.question').count(), 9);
  const firstCard = page.locator('.question').first();
  await firstCard.locator('.answer').first().click();
  await firstCard.locator('.chip').first().click();
  assert.equal(await page.locator('.question').count(), 8);
  assert.equal(await page.getByRole('button', { name: /more of this kind/ }).count(), 0);
  await opened.done();

  const map = await openData(file('many-questions'));
  const index = view('many-questions').rows.findIndex(row => row.port?.number === 8088);
  await toPart(map.page, 'map');
  await tap(map.page, `row-${index}`);
  await map.page.locator('.row.open').getByRole('button', { name: words.showQuestion }).click();
  await map.page.waitForFunction(() => document.activeElement?.id === 'pick-intended-questions[7]');
  assert.equal(await map.page.locator('.question').count(), 9);
  assert.equal(await focus(map.page), 'pick-intended-questions[7]');
  await map.done();
});

test('Take it back of an answer opens its card and focuses it', async () => {
  const data = structuredClone(file('many-questions'));
  data.questions.forEach(question => { question.reasons = { intended: ['Yes'], not_intended: ['No'] }; });
  const opened = await openData(data);
  const { page } = opened;
  await page.getByRole('button', { name: '6 more of this kind', exact: true }).click();
  const seventh = page.locator('.question').nth(7);
  await seventh.locator('.answer').first().click();
  await seventh.locator('.chip').first().click();
  const firstCard = page.locator('.question').first();
  await firstCard.locator('.answer').first().click();
  await firstCard.locator('.chip').first().click();
  await toPart(page, 'numbers');
  await tap(page, 'tile-answered');
  const line = page.locator('[id="line-questions[7]"]');
  assert.ok((await line.innerText()).includes(said(first(at(data.questions, 7).says))));
  await line.getByRole('button', { name: words.takeBack }).click();
  await page.waitForFunction(() => document.activeElement?.id === 'pick-intended-questions[7]');
  assert.equal(await page.locator('.question').count(), 8);
  assert.equal(await focus(page), 'pick-intended-questions[7]');
  await opened.done();
});

test('Show the question from the waiting list calls for the first card, so the nine ports stay closed', async () => {
  const opened = await openFile('many-questions');
  const { page } = opened;
  await page.locator('.more').click();
  await page.locator('.waiting .line').last().getByRole('button', { name: words.showQuestion }).click();
  await page.locator('.more').click();
  const ports = page.locator('.waiting .line').filter({ hasText: 'Docker publishes port 5432' });
  await ports.getByRole('button', { name: words.showQuestion }).click();
  assert.equal(await page.locator('.question').count(), 3);
  assert.equal(await page.getByRole('button', { name: '6 more of this kind', exact: true }).count(), 1);
  await opened.done();
});

test('Take it back of the first card keeps three cards, and does not move the page when it is in sight', async () => {
  const data = structuredClone(file('many-questions'));
  data.questions.forEach(question => { question.reasons = { intended: ['Yes'], not_intended: ['No'] }; });
  const opened = await openData(data, { viewport: { width: 390, height: 1400 } });
  const { page } = opened;
  const firstCard = page.locator('.question').first();
  await firstCard.locator('.answer').first().click();
  await firstCard.locator('.chip').first().click();
  const takeBack = page.locator('#noted').getByRole('button', { name: words.takeBack, exact: true });
  await takeBack.scrollIntoViewIfNeeded();
  const inside = await page.evaluate(() => {
    const card = document.querySelector('article.question');
    const box = (node: Element | null): boolean => {
      const rect = node?.getBoundingClientRect();
      return !!rect && rect.top >= 0 && rect.left >= 0 && rect.bottom <= innerHeight && rect.right <= innerWidth;
    };
    return box(card?.querySelector('.heading') ?? null) && box(card?.querySelector('.answer') ?? null);
  });
  assert.equal(inside, true);
  const before = await page.evaluate(() => scrollY);
  await takeBack.click();
  await page.waitForFunction(() => document.activeElement?.id === 'pick-intended-questions[0]');
  assert.equal(await page.locator('.question').count(), 3);
  assert.equal(await page.getByRole('button', { name: '6 more of this kind', exact: true }).count(), 1);
  assert.equal(await page.evaluate(() => scrollY), before);
  await opened.done();
});

// The parts on top and at the bottom, on the phone and at the desk.
const navData = file('own-server');
const navPart = (page: Opened['page']): Promise<string> => page.evaluate(() => document.body.dataset.part ?? '');
const navWait = async (page: Opened['page'], part: string): Promise<void> => { await page.waitForFunction(one => document.body.dataset.part === one, part); };

test('the four parts are real links, browser back goes to the part before, a hash opens it from a file, and anything else is Questions', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  assert.deepEqual(await page.locator('.bottom-bar a').evaluateAll(nodes => nodes.map(node => node.getAttribute('href'))), ['#question', '#worth', '#map', '#numbers']);
  assert.equal(await navPart(page), 'question');
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  assert.equal(await page.evaluate(() => location.hash), '#map');
  await page.locator('.bottom-bar a[href="#numbers"]').click();
  await navWait(page, 'numbers');
  await page.goBack();
  await navWait(page, 'map');
  await page.goBack();
  await navWait(page, 'question');
  assert.ok(!decodeURIComponent(page.url()).includes(navData.server));
  await opened.done();

  const fromFile = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  await fromFile.page.goto(`${fromFile.page.url()}#worth`);
  await navWait(fromFile.page, 'worth');
  assert.equal(await fromFile.page.locator('.worth').isVisible(), true);
  assert.equal(await fromFile.page.locator('.question').isVisible(), false);
  const base = fromFile.page.url().split('#')[0] ?? '';
  await fromFile.page.goto(`${base}#somewhere-else`);
  await navWait(fromFile.page, 'question');
  await fromFile.done();
});

test('what leads from one part to another opens that part first, and browser back returns to the same height', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  await page.evaluate(() => scrollTo(0, 300));
  const before = await page.evaluate(() => scrollY);
  await page.locator('.question .fold-button').first().click();
  await page.locator('.question .foot .link').first().click();
  await navWait(page, 'map');
  assert.ok(await page.locator('.row.open').count() > 0);
  await page.goBack();
  await navWait(page, 'question');
  assert.ok(Math.abs(await page.evaluate(() => scrollY) - before) <= 1, `${before} vs ${await page.evaluate(() => scrollY)}`);
  // A row of the map leads to its question.
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  const row = view('own-server').rows.find(one => one.asks.length > 0);
  assert.ok(row);
  const door = page.locator(`#row-${row.index}`);
  if (await door.getAttribute('aria-expanded') !== 'true') {
    await door.click();
  }
  await page.locator('.row.open').getByRole('button', { name: words.showQuestion }).first().click();
  await navWait(page, 'question');
  assert.equal(await page.evaluate(() => document.activeElement?.id.startsWith('pick-')), true);
  // The numbers of known holes lead to their finding in Numbers.
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  const holes = page.locator('.map-part .holes button').first();
  await holes.click();
  await navWait(page, 'numbers');
  assert.equal(await page.evaluate(() => document.activeElement?.id.startsWith('line-')), true);
  assert.equal(await page.locator('#tile-known_holes').getAttribute('aria-expanded'), 'true');
  // A new finding without a question leads from Questions to Numbers.
  const quiet = await openFile('quiet-week', 'chromium', { viewport: { width: 390, height: 844 } });
  await quiet.page.locator('.nothing .link').click();
  await navWait(quiet.page, 'numbers');
  assert.equal(await quiet.page.locator('#tile-since_last_visit').getAttribute('aria-expanded'), 'true');
  await quiet.done();
  // On the map under Worth doing leads there too.
  await page.locator('.bottom-bar a[href="#worth"]').click();
  await navWait(page, 'worth');
  await page.locator('.worth .fold-button').first().click();
  const worthMap = page.locator('.worth .foot .link').first();
  if (await worthMap.count() > 0) {
    await worthMap.click();
    await navWait(page, 'map');
  }
  // The sentence on top leads to the list with a link-button, not an anchor.
  assert.equal(await page.locator('.server a').count(), 0);
  assert.equal(await page.locator('.server button.link').count(), 1);
  await opened.done();
});

test('every part remembers its scroll, and a tap on the open part goes to its beginning', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  await page.evaluate(() => scrollTo(0, 100));
  const questionScroll = await page.evaluate(() => scrollY);
  await page.locator('.bottom-bar a[href="#worth"]').click();
  await navWait(page, 'worth');
  await page.evaluate(() => scrollTo(0, 50));
  const worthScroll = await page.evaluate(() => scrollY);
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  await page.locator('.bottom-bar a[href="#worth"]').click();
  await navWait(page, 'worth');
  assert.ok(Math.abs(await page.evaluate(() => scrollY) - worthScroll) <= 1, `${worthScroll} vs ${await page.evaluate(() => scrollY)}`);
  await page.locator('.bottom-bar a[href="#question"]').click();
  await navWait(page, 'question');
  assert.ok(Math.abs(await page.evaluate(() => scrollY) - questionScroll) <= 1, `${questionScroll} vs ${await page.evaluate(() => scrollY)}`);
  await page.locator('.bottom-bar a[href="#worth"]').click();
  await navWait(page, 'worth');
  await page.evaluate(() => scrollTo(0, 200));
  await page.locator('.bottom-bar a[href="#worth"]').click();
  const seen = await page.evaluate(() => {
    const top = document.getElementById('worth')?.getBoundingClientRect().top ?? NaN;
    const line = document.querySelector('.line-top')?.getBoundingClientRect().bottom ?? 0;
    return { top, line, scrollY };
  });
  assert.ok(seen.scrollY < 200 && seen.top >= seen.line - 1 && seen.top <= seen.line + 40, JSON.stringify(seen));
  await opened.done();
});

test('the same breakpoint makes the columns and shows one part at a time', async () => {
  for (const width of [1023, 1024] as const) {
    const opened = await openOwn(navData, { viewport: { width, height: 900 } });
    const { page } = opened;
    const views = await page.evaluate(() => ({
      columns: getComputedStyle(document.querySelector('.columns')!).display,
      map: getComputedStyle(document.querySelector('.map-part')!).display,
      bar: getComputedStyle(document.querySelector('.bottom-bar')!).display,
      links: getComputedStyle(document.querySelector('.links')!).display,
    }));
    assert.equal(views.columns, width < 1024 ? 'block' : 'grid', String(width));
    assert.equal(views.map, width < 1024 ? 'none' : 'block', String(width));
    assert.equal(views.bar, width < 1024 ? 'flex' : 'none', String(width));
    assert.equal(views.links, width < 1024 ? 'none' : 'flex', String(width));
    await opened.done();
  }
});

test('goTo, goToRow and wholeIntoSight keep their target clear of the line on top and the bar at the bottom', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  const line = async (): Promise<number> => page.locator('.line-top').evaluate(node => node.getBoundingClientRect().bottom);
  const bar = async (): Promise<number> => page.locator('.bottom-bar').evaluate(node => node.getBoundingClientRect().top);
  // wholeIntoSight: a box opened at the lower edge stays above the bar and below the line.
  const boxLine = page.locator('.question .not-wanted > button').first();
  const box = page.locator('.question .not-wanted-box').first();
  await boxLine.evaluate(node => { scrollBy({ top: node.getBoundingClientRect().bottom - (innerHeight - 20), behavior: 'instant' }); });
  await boxLine.click();
  await box.waitFor({ state: 'visible' });
  const boxRect = await box.evaluate(node => { const r = node.getBoundingClientRect(); return { top: r.top, bottom: r.bottom }; });
  assert.ok(boxRect.top >= (await line()) - 1 && boxRect.bottom <= (await bar()) + 1, JSON.stringify({ boxRect, line: await line(), bar: await bar() }));
  await boxLine.click();
  // goTo: the finding reached from the numbers of a row is clear of both.
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  await page.locator('.map-part .holes button').first().click();
  await navWait(page, 'numbers');
  const target = await page.evaluate(() => {
    const node = document.activeElement;
    const r = node?.getBoundingClientRect();
    const top = document.querySelector('.line-top')?.getBoundingClientRect().bottom ?? 0;
    const bottom = document.querySelector('.bottom-bar')?.getBoundingClientRect().top ?? innerHeight;
    return r ? { top: r.top, bottom: r.bottom, line: top, bar: bottom } : null;
  });
  assert.ok(target && target.top >= target.line - 1 && target.top < target.bar, JSON.stringify(target));
  // goToRow: a row near the end of the map stays within the window between line and bar.
  const rowData = file('own-server');
  const rows = rowData.reach.groups.flatMap(group => group.rows);
  const lastRow = rows[rows.length - 1];
  assert.ok(lastRow);
  const askedQuestion = rowData.questions.find(question => !question.each);
  assert.ok(askedQuestion);
  askedQuestion.rows = [lastRow.id];
  const nearEnd = await openOwn(rowData, { viewport: { width: 390, height: 844 } });
  await nearEnd.page.locator('.question .fold-button').first().click();
  await nearEnd.page.locator('.question .foot .link').first().click();
  await navWait(nearEnd.page, 'map');
  const rowState = await nearEnd.page.evaluate(() => {
    const row = document.querySelector('.row.open');
    const detail = row?.querySelector('.detail');
    const top = document.querySelector('.line-top')?.getBoundingClientRect().bottom ?? 0;
    const bottom = document.querySelector('.bottom-bar')?.getBoundingClientRect().top ?? innerHeight;
    const r = row?.getBoundingClientRect();
    const d = detail?.getBoundingClientRect();
    return r && d ? { top: r.top, detailTop: d.top, detailBottom: d.bottom, line: top, bar: bottom } : null;
  });
  assert.ok(rowState && rowState.top >= rowState.line - 1 && rowState.detailBottom <= rowState.bar + 1, JSON.stringify(rowState));
  await nearEnd.done();
  await opened.done();
});

test('on paper all parts keep their old order, the bar is left out, and the line on top stands once', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  assert.equal(await page.locator('.bottom-bar').isVisible(), true);
  await page.emulateMedia({ media: 'print' });
  assert.equal(await page.locator('.bottom-bar').isVisible(), false);
  assert.equal(await page.locator('.line-top').count(), 1);
  assert.equal(await page.locator('.line-top').isVisible(), true);
  assert.equal(await page.locator('.line-top').evaluate(node => getComputedStyle(node).position), 'static');
  for (const selector of ['#question', '#worth', '#map', '#numbers', '#blind']) {
    assert.equal(await page.locator(selector).isVisible(), true, selector);
  }
  const order = await page.evaluate(() => [...document.querySelectorAll('.view [data-part]')].map(node => node.getAttribute('data-part')));
  assert.deepEqual(order, ['question', 'question', 'worth', 'numbers', 'numbers', 'map', 'numbers']);
  await opened.done();
});

test('without scripts there is no bar and the preview stands as before', async () => {
  const own = await openOwn(navData, { javaScriptEnabled: false, viewport: { width: 390, height: 844 } });
  assert.equal(await own.page.locator('.line-top, .bottom-bar, #nav > *').count(), 0);
  assert.equal(await own.page.locator('#page .preview').isVisible(), true);
  await own.done();
  const example = await openFile('one-question', 'chromium', { javaScriptEnabled: false, viewport: { width: 390, height: 844 } });
  assert.equal(await example.page.locator('.line-top, .bottom-bar, #nav > *').count(), 0);
  assert.equal(await example.page.locator('#page noscript').isVisible(), true);
  await example.done();
});

test('changing the part has no animation', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 }, reducedMotion: 'no-preference' });
  const { page } = opened;
  const moving = await page.evaluate(() => ['.line-top', '.bottom-bar', '.bottom-bar a', '.view', '[data-part="question"]'].map(selector => {
    const node = document.querySelector(selector);
    if (!node) return null;
    const style = getComputedStyle(node);
    return [selector, style.transitionDuration, style.animationDuration];
  }));
  assert.ok(moving.every(one => one && one[1] === '0s' && one[2] === '0s'), JSON.stringify(moving));
  await page.evaluate(() => {
    const original = window.scrollTo.bind(window);
    const seen: unknown[] = [];
    Object.assign(window, { seen });
    window.scrollTo = ((...args: unknown[]) => {
      seen.push(args[0]);
      (original as (...all: unknown[]) => void)(...args);
    }) as typeof window.scrollTo;
  });
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  const calls = await page.evaluate(() => (window as unknown as { seen: unknown[] }).seen);
  assert.ok(calls.length > 0);
  assert.ok(calls.every(call => !(typeof call === 'object' && call !== null && 'behavior' in call && (call as { behavior?: string }).behavior === 'smooth')), JSON.stringify(calls));
  await opened.done();
});

test('an answer made in Questions is still there after a look at the Map, and after the last one the number is gone', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  const firstQuestion = page.locator('.question').first();
  await firstQuestion.locator('.answer').first().click();
  const code = await page.locator('.command code').first().textContent();
  assert.ok(code && code.startsWith('senn answer'));
  await page.locator('.bottom-bar a[href="#map"]').click();
  await navWait(page, 'map');
  assert.equal(await page.locator('.question').isVisible(), false);
  await page.locator('.bottom-bar a[href="#question"]').click();
  await navWait(page, 'question');
  assert.equal(await page.locator('.command code').first().textContent(), code);
  assert.equal(await firstQuestion.locator('.answer').first().getAttribute('aria-pressed'), 'true');
  await opened.done();

  const example = await openFile('one-question', 'chromium', { viewport: { width: 390, height: 844 } });
  const ep = example.page;
  assert.equal(await ep.locator('.bottom-bar a[href="#question"] .n').count(), 1);
  await ep.locator('[id^="pick-intended-"]').click();
  await button(ep, 'I know, and I accept it');
  assert.equal(await ep.locator('.bottom-bar a[href="#question"] .n').count(), 0);
  assert.equal(await ep.locator('.line-top a[href="#question"] .n').count(), 0);
  assert.equal(await ep.getByRole('link', { name: 'Questions, 1 open', exact: true }).count(), 0);
  await example.done();
});

test('with only one question and no Worth doing, the bar has the entries that are there', async () => {
  const opened = await openFile('one-question', 'chromium', { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  assert.deepEqual(await page.locator('.bottom-bar a').evaluateAll(nodes => nodes.map(node => node.getAttribute('href'))), ['#question', '#map', '#numbers']);
  assert.deepEqual(await textsIn(page, '.bottom-bar .bar-word'), ['Questions', 'Map', 'Numbers']);
  assert.deepEqual(await textsIn(page, '.bottom-bar .n'), ['1']);
  assert.equal(await page.getByRole('link', { name: 'Questions, 1 open', exact: true }).count(), 1);
  await opened.done();
});

test('at the desk a tap on what is in full sight moves nothing', async () => {
  const cases: readonly [string, number, (page: Opened['page']) => Promise<void>][] = [
    ['Intended', 0, async page => { await page.locator('.answer').first().click(); }],
    ['True, and I do not want it', 0, async page => { await page.getByRole('button', { name: 'True, and I do not want it' }).first().click(); }],
    ['a row of the map', 0, async page => { await page.locator('#row-0').click(); }],
    ['the tile Answered', 1000, async page => { await page.locator('.tile').nth(1).click(); }],
  ];
  for (const [name, start, act] of cases) {
    const opened = await openOwn(navData, { viewport: { width: 1280, height: 860 } });
    const { page } = opened;
    if (name === 'the tile Answered') {
      await page.locator('.tile').nth(1).evaluate(node => node.scrollIntoView({ block: 'center' }));
    } else {
      await page.evaluate(y => scrollTo(0, y), start);
    }
    const before = await page.evaluate(() => scrollY);
    await act(page);
    await page.waitForTimeout(350);
    assert.equal(await page.evaluate(() => scrollY), before, name);
    await opened.done();
  }
  const opened = await openOwn(navData, { viewport: { width: 1280, height: 860 } });
  const { page } = opened;
  await page.locator('.doors .row').nth(1).locator('button').first().click();
  await page.waitForFunction(() => document.querySelector('.row.open') !== null);
  const show = page.locator('.row.open').getByRole('button').last();
  await show.evaluate(node => node.scrollIntoView({ block: 'nearest' }));
  const before = await page.evaluate(() => scrollY);
  await show.click();
  await page.waitForTimeout(350);
  assert.equal(await page.evaluate(() => scrollY), before, 'from the row of caddy to its question');
  await opened.done();
});

test('at the desk a link always goes to the beginning of its part, and back goes to where the person was', async () => {
  const opened = await openOwn(navData, { viewport: { width: 1280, height: 600 } });
  const { page } = opened;
  const link = (part: string) => page.locator(`.links a[href="#${part}"]`);
  await link('map').click();
  await navWait(page, 'map');
  const first = await page.evaluate(() => Math.round(scrollY));
  await page.evaluate(() => scrollTo(0, 900));
  const mapScroll = await page.evaluate(() => Math.round(scrollY));
  await link('numbers').click();
  await navWait(page, 'numbers');
  await page.waitForTimeout(50);
  const numbersScroll = await page.evaluate(() => Math.round(scrollY));
  await link('map').click();
  await navWait(page, 'map');
  await page.waitForTimeout(50);
  assert.ok(Math.abs((await page.evaluate(() => scrollY)) - first) <= 1, `${first} vs ${await page.evaluate(() => scrollY)}`);
  await page.goBack();
  await navWait(page, 'numbers');
  await page.waitForTimeout(50);
  assert.ok(Math.abs((await page.evaluate(() => scrollY)) - numbersScroll) <= 1, `numbers ${numbersScroll} vs ${await page.evaluate(() => scrollY)}`);
  await page.goBack();
  await navWait(page, 'map');
  await page.waitForTimeout(50);
  assert.ok(Math.abs((await page.evaluate(() => scrollY)) - mapScroll) <= 1, `map ${mapScroll} vs ${await page.evaluate(() => scrollY)}`);
  await opened.done();
});

test('at the desk On the map when the part is already map leaves a step back', async () => {
  const opened = await openOwn(navData, { viewport: { width: 1280, height: 860 } });
  const { page } = opened;
  await page.locator('.links a[href="#map"]').click();
  await navWait(page, 'map');
  await page.waitForTimeout(50);
  await page.locator('.question .fold-button').first().click();
  const onMap = page.locator('.question .foot .link').first();
  assert.ok(await onMap.count() > 0);
  await onMap.evaluate(node => node.scrollIntoView({ block: 'center' }));
  const before = await page.evaluate(() => Math.round(scrollY));
  await onMap.click();
  await page.waitForFunction(() => document.querySelector('.row.open') !== null);
  await page.waitForTimeout(100);
  assert.equal(await navPart(page), 'map');
  await page.goBack();
  await page.waitForTimeout(100);
  assert.equal(await navPart(page), 'map');
  assert.ok(Math.abs((await page.evaluate(() => scrollY)) - before) <= 1, `${before} vs ${await page.evaluate(() => scrollY)}`);
  await opened.done();
});

test('on the example the made-up sentence is in sight on every part on the phone', async () => {
  const opened = await openFile('many-questions', 'chromium', { viewport: { width: 390, height: 800 } });
  const { page } = opened;
  for (const part of ['question', 'worth', 'map', 'numbers']) {
    await page.locator(`.bottom-bar a[href="#${part}"]`).click();
    await navWait(page, part);
    await page.waitForTimeout(50);
    const seen = await page.evaluate(() => {
      const made = document.querySelector('#made-up')!.getBoundingClientRect();
      const line = document.querySelector('.line-top')!.getBoundingClientRect();
      return { top: made.top, bottom: made.bottom, lineTop: line.top, y: window.scrollY };
    });
    assert.equal(seen.y, 0, part);
    assert.ok(seen.top >= -1 && seen.bottom <= 800 && seen.bottom <= seen.lineTop + 1, `${part} ${JSON.stringify(seen)}`);
  }
  await opened.done();
});

test('in the bar the number begins at the right edge of the sign', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 800 } });
  const { page } = opened;
  const place = await page.locator('.bottom-bar a[href="#question"]').evaluate(link => {
    const sign = link.querySelector('.bar-sign svg')!.getBoundingClientRect();
    const badge = link.querySelector('.n')!;
    const range = document.createRange();
    range.selectNodeContents(badge);
    const text = range.getBoundingClientRect();
    return { signRight: sign.right, badgeLeft: badge.getBoundingClientRect().left, textLeft: text.left };
  });
  assert.ok(place.textLeft >= place.signRight - 1 && place.badgeLeft > place.signRight - 10, JSON.stringify(place));
  await opened.done();
});

test('at 320 px with double letters the bar has two rows without signs, no word is broken, and the line scrolls away', async () => {
  const opened = await openOwn(navData, { viewport: { width: 320, height: 640 } });
  const { page } = opened;
  await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
  await page.evaluate(() => document.fonts.ready.then(() => undefined));
  const state = await page.evaluate(() => {
    const bar = document.querySelector('.bottom-bar')!;
    const links = [...bar.querySelectorAll('a')];
    const rows = [...new Set(links.map(link => Math.round(link.getBoundingClientRect().top)))].sort((a, b) => a - b);
    const words = links.map(link => {
      const word = link.querySelector('.bar-word')!;
      const range = document.createRange();
      range.selectNodeContents(word);
      const rects = [...range.getClientRects()].filter(box => box.width > 0);
      return { text: word.textContent ?? '', lines: new Set(rects.map(box => Math.round(box.top))).size, rects: rects.length };
    });
    return {
      rows,
      words,
      signs: [...bar.querySelectorAll('svg')].filter(node => node.getClientRects().length > 0).length,
      heights: links.map(link => link.getBoundingClientRect().height),
      line: getComputedStyle(document.querySelector('.line-top')!).position,
      lineTop: parseFloat(getComputedStyle(document.querySelector('.line-top')!).top),
      sideways: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    };
  });
  assert.equal(state.rows.length, 2, JSON.stringify(state));
  assert.equal(state.signs, 0);
  assert.ok(state.words.every(word => word.lines === 1 && word.rects === 1), JSON.stringify(state.words));
  assert.ok(state.heights.every(height => height >= 48), JSON.stringify(state.heights));
  assert.equal(state.line, 'sticky');
  assert.ok(state.lineTop < -1000, JSON.stringify(state));
  assert.equal(state.sideways, 0);
  const lineBefore = await page.evaluate(() => Math.round(document.querySelector('.line-top')!.getBoundingClientRect().top));
  await page.evaluate(() => scrollBy(0, 250));
  await page.waitForTimeout(50);
  const lineAfter = await page.evaluate(() => Math.round(document.querySelector('.line-top')!.getBoundingClientRect().top));
  assert.ok(lineAfter < lineBefore - 200, `${lineBefore} -> ${lineAfter}`);
  await opened.done();
});

test('on the example the room for the bar stands after the footer, and its last link stays above the bar on every part', async () => {
  const opened = await openFile('many-questions', 'chromium', { viewport: { width: 390, height: 800 } });
  const { page } = opened;
  for (const part of ['question', 'worth', 'map', 'numbers']) {
    await page.locator(`.bottom-bar a[href="#${part}"]`).click();
    await navWait(page, part);
    const end = await page.evaluate(async () => {
      scrollTo(0, 1e6);
      await new Promise(resolve => requestAnimationFrame(resolve));
      const footer = document.querySelector('footer')!;
      const last = [...footer.querySelectorAll('a')].at(-1)?.getBoundingClientRect();
      const room = document.querySelector('.room-bound')!.getBoundingClientRect();
      const bar = document.querySelector('.bottom-bar')!.getBoundingClientRect();
      const mainPad = parseFloat(getComputedStyle(document.querySelector('.view')!).paddingBottom);
      return last ? { last: last.bottom, bar: bar.top, room: room.height, after: room.top >= footer.getBoundingClientRect().bottom - 1, mainPad } : null;
    });
    assert.ok(end, part);
    assert.ok(end.last <= end.bar + 1, `${part} ${JSON.stringify(end)}`);
    assert.ok(end.room > 0 && end.after, `${part} ${JSON.stringify(end)}`);
    assert.equal(end.mainPad, 0, part);
  }
  await opened.done();
});

test('at the desk a jumped-to heading has the short line above it and no underline, and moves nothing', async () => {
  const opened = await openOwn(navData, { viewport: { width: 1280, height: 860 } });
  const { page } = opened;
  const before = await page.evaluate(() => document.getElementById('numbers')!.offsetTop);
  await page.locator('.links a[href="#numbers"]').click();
  await page.waitForFunction(() => document.body.dataset.landed === 'numbers');
  const mark = await page.evaluate(() => {
    const heading = document.getElementById('numbers')!;
    const style = getComputedStyle(heading);
    const line = getComputedStyle(heading, '::before');
    return {
      decoration: style.textDecorationLine,
      content: line.content,
      width: parseFloat(line.width),
      height: parseFloat(line.height),
      background: line.backgroundColor,
      top: heading.offsetTop,
    };
  });
  assert.equal(mark.decoration, 'none');
  assert.equal(mark.content, '""');
  assert.ok(Math.abs(mark.width - 41.6) < 0.2 && Math.abs(mark.height - 3) < 0.1, JSON.stringify(mark));
  assert.equal(mark.background, 'rgb(23, 25, 26)');
  assert.equal(mark.top, before);
  await opened.done();
});

const navClick = async (page: Opened['page'], width: number, part: string): Promise<void> => {
  if (width < 1024) {
    await page.locator(`.bottom-bar a[href="#${part}"]`).click();
  } else {
    await page.locator(`.links a[href="#${part}"]`).click();
  }
  await navWait(page, part);
  await page.waitForTimeout(50);
};

test('history keeps the question on top and the open list, back and forward, at phone and desk', async () => {
  const v = view('own-server');
  const headingOf = (index: number): string => said(first(v.questions[index]!.says));
  for (const width of [390, 1280] as const) {
    const opened = await openOwn(navData, { viewport: { width, height: 800 } });
    const { page } = opened;
    // Open the list of other questions before leaving Questions.
    await page.locator('.more').click();
    assert.equal(await page.locator('.waiting').isVisible(), true);
    await navClick(page, width, 'map');
    await page.locator('#row-3').click();
    await page.waitForFunction(() => document.getElementById('row-3')?.getAttribute('aria-expanded') === 'true');
    await page.locator('.row.open').getByRole('button', { name: words.showQuestion }).click();
    await navWait(page, 'question');
    await page.waitForTimeout(100);
    assert.equal(await page.locator('.question .heading').first().innerText(), headingOf(2));
    assert.equal(await page.locator('.waiting').count(), 0);
    await page.goBack();
    await navWait(page, 'map');
    await page.waitForTimeout(60);
    await page.goBack();
    await navWait(page, 'question');
    await page.waitForTimeout(60);
    assert.equal(await page.locator('.question .heading').first().innerText(), headingOf(0));
    assert.equal(await page.locator('.waiting').isVisible(), true);
    await page.goForward();
    await navWait(page, 'map');
    await page.waitForTimeout(60);
    await page.goForward();
    await navWait(page, 'question');
    await page.waitForTimeout(60);
    assert.equal(await page.locator('.question .heading').first().innerText(), headingOf(2));
    assert.equal(await page.locator('.waiting').count(), 0);
    // A key that is no question of this page counts as none.
    await page.evaluate(() => {
      history.replaceState({ ...(history.state ?? {}), current: 'no-such-question' }, '', location.href);
      dispatchEvent(new PopStateEvent('popstate', { state: history.state }));
    });
    await page.waitForTimeout(60);
    assert.equal(await page.locator('.question .heading').first().innerText(), headingOf(0));
    await opened.done();
  }
});

test('tapping Questions again brings the page as it opened, at phone and desk, and keeps tapped answers', async () => {
  const v = view('own-server');
  const headingOf = (index: number): string => said(first(v.questions[index]!.says));
  for (const width of [390, 1280] as const) {
    const opened = await openOwn(navData, { viewport: { width, height: 800 } });
    const { page } = opened;
    await page.locator('.answer').first().click();
    const command = await page.locator('.command code').first().textContent();
    assert.ok(command);
    await page.locator('.more').click();
    assert.equal(await page.locator('.waiting').isVisible(), true);
    await navClick(page, width, 'map');
    await page.locator('#row-3').click();
    await page.waitForFunction(() => document.getElementById('row-3')?.getAttribute('aria-expanded') === 'true');
    await page.locator('.row.open').getByRole('button', { name: words.showQuestion }).click();
    await navWait(page, 'question');
    await page.waitForTimeout(80);
    assert.equal(await page.locator('.question .heading').first().innerText(), headingOf(2));
    await page.locator('.more').click();
    assert.equal(await page.locator('.waiting').isVisible(), true);
    await page.evaluate(() => scrollTo(0, 300));
    await navClick(page, width, 'question');
    await page.waitForTimeout(80);
    assert.equal(await page.locator('.question .heading').first().innerText(), headingOf(0));
    assert.equal(await page.locator('.waiting').count(), 0);
    assert.equal(await page.evaluate(() => scrollY), 0);
    assert.equal(await page.locator('.command code').first().textContent(), command);
    await opened.done();
  }
});

test('the sentence on top leads to what we could not see, with a step back, and only with the list', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 800 } });
  const { page } = opened;
  const partly = view('own-server').partly;
  assert.ok(partly);
  const link = page.locator('.server button.link');
  assert.equal(await link.count(), 1);
  assert.equal((await link.innerText()).replace(/\s+/g, ' ').trim(), said(partly));
  await link.click();
  await navWait(page, 'numbers');
  await page.waitForTimeout(100);
  assert.equal(await page.evaluate(() => document.activeElement?.id), 'blind');
  const inSight = await page.evaluate(() => {
    const heading = document.getElementById('blind')!.getBoundingClientRect();
    const line = document.querySelector('.line-top')!.getBoundingClientRect();
    return heading.top >= line.bottom - 1 && heading.top < innerHeight;
  });
  assert.equal(inSight, true);
  assert.equal(await page.evaluate(() => location.hash), '#numbers');
  await page.goBack();
  await navWait(page, 'question');
  await page.waitForTimeout(80);
  assert.equal(await page.locator('.server button.link').isVisible(), true);
  await opened.done();
  const without = await openOwn(changed('visit.partly', null, 'own-server'));
  assert.equal(await without.page.locator('.server button.link').count(), 0);
  await without.done();
});

test('the drawing of a question is a button to the map, by mouse and keyboard, and not on paper', async () => {
  const opened = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  const card = page.locator('.question').first();
  const map = card.locator('button.drawing-map');
  assert.equal(await map.count(), 1);
  assert.equal(await map.getAttribute('aria-label'), words.onMap);
  assert.equal(await map.getAttribute('aria-describedby'), await card.locator('.heading').first().getAttribute('id'));
  const geometry = await card.evaluate(node => {
    const button = node.querySelector('.drawing-map')!.getBoundingClientRect();
    const piece = node.querySelector('.piece, .piece-many')!.getBoundingClientRect();
    const firstAnswer = node.querySelector('.answer')!;
    return {
      covers: Math.abs(button.left - piece.left) < 1 && Math.abs(button.top - piece.top) < 1
        && Math.abs(button.right - piece.right) < 1 && Math.abs(button.bottom - piece.bottom) < 1,
      beforeAnswers: Boolean(node.querySelector('.drawing-map')!.compareDocumentPosition(firstAnswer) & Node.DOCUMENT_POSITION_FOLLOWING),
    };
  });
  assert.deepEqual(geometry, { covers: true, beforeAnswers: true });
  await map.hover();
  const hover = await card.evaluate(node => {
    const button = node.querySelector('.drawing-map')!;
    const inset = node.querySelector('.inset')!;
    const line = getComputedStyle(inset);
    return { cursor: getComputedStyle(button).cursor, outline: line.outlineStyle, color: line.outlineColor };
  });
  assert.deepEqual(hover, { cursor: 'pointer', outline: 'solid', color: 'rgb(23, 25, 26)' });
  // Keyboard reaches it before the answers and opens the row, with the usual focus line.
  let reached = false;
  for (let i = 0; i < 20; i++) {
    await page.keyboard.press('Tab');
    if (await page.evaluate(() => document.activeElement?.classList.contains('drawing-map'))) {
      reached = true;
      break;
    }
  }
  assert.equal(reached, true);
  const focus = await map.evaluate(node => {
    const style = getComputedStyle(node);
    return { outline: style.outlineStyle, width: style.outlineWidth };
  });
  assert.deepEqual(focus, { outline: 'solid', width: '3px' });
  await page.keyboard.press('Enter');
  await navWait(page, 'map');
  await page.waitForFunction(() => document.getElementById('row-1')?.getAttribute('aria-expanded') === 'true');
  await opened.done();

  const flat = await openOwn(changed('questions.0.rows', [], 'own-server'));
  assert.equal(await flat.page.locator('button.drawing-map').count(), 0);
  assert.equal(await flat.page.locator('.piece, .piece-many').count(), 0);
  await flat.done();

  const paper = await openOwn(navData, { viewport: { width: 390, height: 844 } });
  await paper.page.emulateMedia({ media: 'print' });
  assert.equal(await paper.page.locator('.drawing-map').first().isVisible(), false);
  assert.equal(await paper.page.locator('.piece, .piece-many').first().isVisible(), true);
  await paper.done();
});

test('the sentence that an answer was tapped stands with the finding it is about', async () => {
  const opened = await openFile('many-questions', 'chromium', { viewport: { width: 390, height: 844 } });
  const { page } = opened;
  await page.locator('.more').click();
  const group = page.locator('.waiting .line').filter({ hasText: 'can use the Docker socket' });
  await group.getByRole('button', { name: words.showQuestion }).click();
  await navWait(page, 'question');
  await page.locator('.question .answer').first().click();
  await page.locator('.bottom-bar a[href="#question"]').click();
  await page.locator('.more').click();
  const inside = page.locator('.waiting .line-inside').filter({ has: page.locator('[id="waiting-questions[9]"]') });
  assert.equal(await inside.count(), 1);
  assert.ok((await inside.innerText()).includes(words.notYetThere));
  assert.equal(await page.locator('.waiting p.small').filter({ hasText: words.notYetThere }).count(), 1);
  assert.equal(await inside.locator('p.small').filter({ hasText: words.notYetThere }).count(), 1);
  await opened.done();
});
