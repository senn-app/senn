// The page for somebody's own server, in Chromium: what a tap on an answer does there. npm run test:browser
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { ownWords } from '../../src/own-words.ts';
import { words } from '../../src/words.ts';
import { changed, file, first, said, view } from '../files.ts';
import { button, numbers, openOwn, tap, textsIn, toPart } from './open.ts';

const data = file('own-server');
const id = first(data.questions).id;
const key = 'questions[0]';
const marked = (): string => getSelection()?.toString() ?? '';

test('it says that it is private and how old it is, and nothing that the example says', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  assert.deepEqual(await textsIn(page, '.top'), [ownWords.about]);
  assert.equal(await page.title(), `Senn, ${data.server}`);
  const navLinks = ['#question', '#worth', '#map', '#numbers'];
  assert.deepEqual(await page.locator('.links a').evaluateAll(nodes => nodes.map(node => node.getAttribute('href'))), navLinks);
  assert.deepEqual(await page.locator('.bottom-bar a').evaluateAll(nodes => nodes.map(node => node.getAttribute('href'))), navLinks);
  assert.deepEqual(await page.locator('a').evaluateAll(nodes => nodes.map(node => node.getAttribute('href'))), [...navLinks, ...navLinks]);
  assert.ok(!(await page.locator('body').innerText()).includes('made-up'));
  assert.deepEqual(await textsIn(page, '.leaves'), [ownWords.leaves]);
  await opened.done();
});

test('the preview sentence sends a phone to a computer, and Chrome on Android still opens the file', () => {
  assert.equal(ownWords.preview, 'This page does not work here. Open the file in a browser such as Chrome, with JavaScript turned on. On an iPhone or iPad, open it on a computer instead.');
});

test('the line under the answers says what to do, sends nothing and closes on an answer', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  const question = first(data.questions);
  const todo = said(question.what_to_do);
  const before = await numbers(page);
  const line = page.locator('.question .not-wanted > button').first();
  const box = page.locator('.question .not-wanted-box').first();
  assert.equal(await line.textContent(), words.notWanted.line);
  assert.equal(await line.getAttribute('aria-expanded'), 'false');
  assert.equal(await box.isVisible(), false);
  const fold = page.locator('.question .fold-button').first();
  if (await fold.count()) {
    await fold.click();
    assert.ok(!(await textsIn(page, '.question .fold')).join(' ').includes(words.todo));
  }
  await line.click();
  assert.equal(await line.getAttribute('aria-expanded'), 'true');
  assert.equal(await box.isVisible(), true);
  assert.deepEqual(await textsIn(page, '.question .not-wanted-box p'), [words.notWanted.then, todo, words.notWanted.note]);
  assert.equal(await page.evaluate(() => document.activeElement?.textContent), words.notWanted.line);
  assert.equal(await page.locator('.command').count(), 0);
  assert.deepEqual(await numbers(page), before);
  await line.click();
  assert.equal(await line.getAttribute('aria-expanded'), 'false');
  assert.equal(await box.isVisible(), false);
  await line.click();
  await page.locator('.question .answer').first().click();
  assert.equal(await page.locator('.question .not-wanted > button').count(), 1);
  assert.equal(await page.locator('.question .not-wanted > button').getAttribute('aria-expanded'), 'false');
  assert.equal(await page.locator('.question .not-wanted-box').isVisible(), false);
  assert.equal(await page.locator('.command').count(), 1);
  assert.deepEqual(await numbers(page), before);
  await opened.done();
});

test('a question without what to do has a box of two sentences', async () => {
  const opened = await openOwn(changed('questions.0.what_to_do', undefined, 'own-server'));
  const { page } = opened;
  await page.locator('.question .not-wanted > button').first().click();
  assert.deepEqual(await textsIn(page, '.question .not-wanted-box p'), [words.notWanted.then, words.notWanted.note]);
  await opened.done();
});

test('a question with several parts has one line below the last part', async () => {
  const opened = await openOwn(file('every-answer'));
  const { page } = opened;
  assert.equal(await page.locator('.question').count(), 1);
  assert.equal(await page.locator('.question .part').count(), 2);
  assert.equal(await page.locator('.question .not-wanted').count(), 1);
  assert.equal(await page.locator('.question .part .not-wanted').count(), 0);
  const below = await page.evaluate(() => {
    const parts = [...document.querySelectorAll('.question .part')];
    const last = parts.at(-1)?.getBoundingClientRect();
    const line = document.querySelector('.question .not-wanted')?.getBoundingClientRect();
    return last && line ? line.top >= last.bottom - 1 : false;
  });
  assert.equal(below, true);
  await opened.done();
});

test('without data it says so', async () => {
  const opened = await openOwn();
  assert.deepEqual(await textsIn(opened.page, '#page'), [`${words.broken} ${words.brokenWhy.empty}`]);
  await opened.done();
});

test('a tap on an answer shows the line to type, and changes nothing else', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  const before = await numbers(page);
  assert.equal(await page.locator('.command').count(), 0);
  for (const [says, reply] of [['intended', 'intended'], ['not_true', 'wrong']] as const) {
    await tap(page, `pick-${says}-${key}`);
    assert.deepEqual(await textsIn(page, '.command code'), [`senn answer ${id} ${reply}`]);
    assert.deepEqual(await textsIn(page, '.not-yet'), [ownWords.typeIt]);
    assert.deepEqual(await textsIn(page, '.next-look'), [ownWords.countsLater]);
    const next = await page.locator('.next-look .whole').evaluate(node => ({
      text: node.textContent,
      font: getComputedStyle(node).fontFamily,
      rects: node.getClientRects().length,
    }));
    const commandFont = await page.locator('.reason .whole').evaluate(node => getComputedStyle(node).fontFamily);
    assert.deepEqual(next, { text: 'senn checkup', font: commandFont, rects: 1 });
    // How to add a reason is always the same sentence. The one below the card would say again what the card says.
    assert.equal(await page.locator('.part').getByText(ownWords.reason, { exact: true }).count(), 1);
    assert.equal(await page.locator('.leaves').count(), 0);
    assert.equal(await page.locator('.chip, input, #noted').count(), 0);
    // The page itself never says that somebody is wrong.
    assert.ok(!(await page.locator('#page').innerText()).replaceAll(`senn answer ${id} wrong`, '').includes('wrong'));
  }
  assert.deepEqual(await numbers(page), before);
  // The question still waits, because nothing was sent.
  assert.equal(await page.locator('.question').count(), 1);
  await tap(page, `pick-not_true-${key}`);
  assert.equal(await page.locator('.command').count(), 0);
  assert.deepEqual(await textsIn(page, '.leaves'), [ownWords.leaves]);
  await opened.done();
});

test('the command is copied, or marked where the browser does not allow it', async () => {
  const line = `senn answer ${id} intended`;
  const allowed = await openOwn(data, { permissions: ['clipboard-read', 'clipboard-write'] });
  await tap(allowed.page, `pick-intended-${key}`);
  await button(allowed.page, ownWords.copy);
  await allowed.page.getByText(ownWords.copied, { exact: true }).waitFor();
  assert.equal(await allowed.page.evaluate(() => navigator.clipboard.readText()), line);
  assert.equal(await allowed.page.evaluate(() => document.activeElement?.textContent), ownWords.copy);
  await allowed.done();

  // No clipboard API, and a working execCommand: it copies and takes the mark off.
  const fallback = await openOwn(data);
  await fallback.page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { value: undefined }));
  await fallback.page.evaluate(() => { document.execCommand = (command: string) => command === 'copy'; });
  await tap(fallback.page, `pick-intended-${key}`);
  await button(fallback.page, ownWords.copy);
  await fallback.page.getByText(ownWords.copied, { exact: true }).waitFor();
  assert.equal(await fallback.page.evaluate(marked), '');
  assert.equal(await fallback.page.evaluate(() => document.activeElement?.textContent), ownWords.copy);
  await fallback.done();

  // The clipboard refuses and execCommand fails on a computer: the mark stays.
  const refused = await openOwn(data);
  await refused.page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { value: { writeText: () => Promise.reject(new Error('no')) } }));
  await refused.page.evaluate(() => { document.execCommand = () => false; });
  await tap(refused.page, `pick-intended-${key}`);
  await button(refused.page, ownWords.copy);
  await refused.page.getByText(ownWords.notCopied, { exact: true }).waitFor();
  assert.equal(await refused.page.evaluate(marked), line);
  assert.equal(await refused.page.evaluate(() => document.activeElement?.textContent), ownWords.copy);
  await refused.done();

  // The same with a finger: no mark stays, because Android shows no menu on marked text.
  const finger = await openOwn(data, { hasTouch: true });
  await finger.page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { value: undefined }));
  await finger.page.evaluate(() => { document.execCommand = () => false; });
  assert.equal(await finger.page.evaluate(() => matchMedia('(pointer: coarse)').matches), true);
  await tap(finger.page, `pick-intended-${key}`);
  await button(finger.page, ownWords.copy);
  await finger.page.getByText(ownWords.holdCopy, { exact: true }).waitFor();
  assert.equal(await finger.page.evaluate(marked), '');
  assert.equal(await finger.page.evaluate(() => document.activeElement?.textContent), ownWords.copy);
  await finger.done();
});

test('what the copy button did stands between it and the sentence about --why', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  await tap(page, `pick-intended-${key}`);
  const empty = await page.locator('.copied').evaluate(node => ({
    text: node.textContent ?? '',
    height: node.getBoundingClientRect().height,
    afterCommand: node.previousElementSibling?.classList.contains('command'),
    beforeReason: node.nextElementSibling?.classList.contains('reason'),
  }));
  assert.deepEqual(empty, { text: '', height: 0, afterCommand: true, beforeReason: true });
  await button(page, ownWords.copy);
  await page.getByText(ownWords.copied, { exact: true }).waitFor();
  const order = await page.locator('.copied').evaluate(node => {
    const command = node.previousElementSibling?.getBoundingClientRect();
    const copied = node.getBoundingClientRect();
    const reason = node.nextElementSibling?.getBoundingClientRect();
    return {
      text: node.textContent ?? '',
      afterCommand: !!command && copied.top >= command.bottom,
      beforeReason: !!reason && reason.top >= copied.bottom,
    };
  });
  assert.deepEqual(order, { text: ownWords.copied, afterCommand: true, beforeReason: true });
  await opened.done();
});

test('an id that Senn does not make has no line and no button', async () => {
  for (const wrong of ['8b17492e006d794', '8B17492E006D7944', '8b17492e006d794;', 'reboot']) {
    const other = structuredClone(data);
    first(other.questions).id = wrong;
    other.tiles.forEach(tile => { tile.leads_to = tile.leads_to.map(one => one === id ? wrong : one); });
    const opened = await openOwn(other);
    assert.equal(await opened.page.locator('.answer').count(), 0, wrong);
    assert.ok(first(await textsIn(opened.page, '.question')).includes(ownWords.noLine));
    await opened.done();
  }
});

test('an answer that Senn has no word for has no button, whatever the file says', async () => {
  const opened = await openOwn({ ...data, answers: ['intended', 'not_intended', 'not_true'] });
  assert.deepEqual(await textsIn(opened.page, '.question .answer'), [words.answer.intended, words.answer.not_true]);
  assert.deepEqual(await textsIn(opened.page, '.nothing-changes'), [words.changesNothing]);
  await opened.done();
});

test('the sentence below the answers counts the buttons that are shown', async () => {
  const one = await openOwn({ ...data, answers: ['intended', 'not_intended'] });
  assert.deepEqual(await textsIn(one.page, '.question .answer'), [words.answer.intended]);
  assert.deepEqual(await textsIn(one.page, '.nothing-changes'), [words.noneChanges]);
  await one.done();
  const two = await openOwn({ ...data, answers: ['intended', 'not_intended', 'not_true'] });
  assert.equal(await two.page.locator('.question .answer').count(), 2);
  assert.deepEqual(await textsIn(two.page, '.nothing-changes'), [words.changesNothing]);
  await two.done();
});

test('two questions that are one item in the note are one card, and each has its own line', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  const two = data.questions.filter(question => question.item === 'containers-as-root');
  assert.equal(two.length, 2);
  await page.locator('.more').click();
  await page.locator('.waiting .line').filter({ hasText: said(first(first(two).says)) }).getByRole('button', { name: words.showQuestion }).click();
  assert.deepEqual(await textsIn(page, '.question .heading'), two.map(question => said(first(question.says))));
  assert.equal(await page.locator('.question .not-wanted').count(), 2);
  for (const nodes of [0, 1]) {
    const card = page.locator('.question').nth(nodes);
    await card.locator('.not-wanted > button').click();
    assert.equal(await card.locator('.not-wanted > button').getAttribute('aria-expanded'), 'true');
    await card.locator('.answer').first().click();
    assert.equal(await card.locator('.not-wanted > button').count(), 1);
    assert.equal(await card.locator('.not-wanted > button').getAttribute('aria-expanded'), 'false');
    assert.equal(await card.locator('.not-wanted-box').isVisible(), false);
  }
  assert.deepEqual(await textsIn(page, '.command code'), two.map(question => `senn answer ${question.id} intended`));
  await opened.done();
});

test('the findings that no number names are behind a box with their number, in the order of the file', async () => {
  const { unnamed } = view('own-server');
  assert.equal(unnamed.length, 1);
  const opened = await openOwn(data);
  const { page } = opened;
  assert.equal(first(await textsIn(page, '#tile-others .number')), '1');
  assert.equal(await page.locator('#others').count(), 0);
  await toPart(page, 'numbers');
  await tap(page, 'tile-others');
  assert.deepEqual(await textsIn(page, '#others .heading'), unnamed.map(found => said(first(found.says))));
  const shown = await page.locator('#others').innerText();
  assert.ok(unnamed.every(found => shown.includes(found.id)));
  // An answer to one of them was taken back after the visit.
  assert.ok(shown.includes('The next visit asks again.'));
  await opened.done();
});

test('Worth doing takes unnamed findings with something to do, worst rating first, and Also found is gone when nothing is left', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  await toPart(page, 'worth');
  assert.deepEqual(await textsIn(page, '.worth .heading'), view('own-server').worth.map(found => said(first(found.says))));
  await opened.done();
  const moved = structuredClone(data);
  const rest = first(moved.everything.filter(found => found.id === 'e31d7dd25c71c405'));
  rest.what_to_do = 'Do it.';
  const empty = await openOwn(moved);
  await toPart(empty.page, 'numbers');
  assert.equal(await empty.page.locator('#tile-others').count(), 0);
  assert.equal(await empty.page.locator('#others').count(), 0);
  await empty.page.emulateMedia({ media: 'print' });
  assert.equal(await empty.page.locator('#tile-others').count(), 0);
  assert.equal(await empty.page.locator('#others').count(), 0);
  await empty.done();
});

for (const [width, height] of [[390, 844], [360, 640]] as const) {
  test(`the box under "True, and I do not want it" comes into the window when its line is low at ${width} x ${height}`, async () => {
    const opened = await openOwn(data, { viewport: { width, height } });
    const { page } = opened;
    const line = page.locator('.question .not-wanted > button').first();
    const box = page.locator('.question .not-wanted-box').first();
    await line.evaluate(node => {
      scrollBy({ top: node.getBoundingClientRect().bottom - (innerHeight - 20), behavior: 'instant' });
    });
    await line.click();
    await box.waitFor({ state: 'visible' });
    const seen = await box.evaluate(node => {
      const { top, bottom } = node.getBoundingClientRect();
      return { top, bottom, height: innerHeight };
    });
    assert.ok(seen.bottom <= seen.height - 11, `${width} x ${height}: ${JSON.stringify(seen)}`);
    assert.ok(seen.top >= 0, `${width} x ${height}: ${JSON.stringify(seen)}`);
    const y = await page.evaluate(() => scrollY);
    await line.click();
    assert.equal(await box.isVisible(), false);
    assert.equal(await page.evaluate(() => scrollY), y);
    await opened.done();
  });
}

test('the box under "True, and I do not want it" begins in sight with double letters when it is higher than the window at 360 x 640', async () => {
  const opened = await openOwn(data, { viewport: { width: 360, height: 640 } });
  const { page } = opened;
  await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
  const line = page.locator('.question .not-wanted > button').first();
  const box = page.locator('.question .not-wanted-box').first();
  await line.evaluate(node => {
    scrollBy({ top: node.getBoundingClientRect().bottom - (innerHeight - 20), behavior: 'instant' });
  });
  await line.click();
  await box.waitFor({ state: 'visible' });
  const seen = await box.evaluate(node => {
    const { top, bottom, height } = node.getBoundingClientRect();
    const line = document.querySelector('.line-top')?.getBoundingClientRect().bottom ?? 0;
    return { top, bottom, height, window: innerHeight, line };
  });
  assert.ok(seen.height > seen.window, JSON.stringify(seen));
  // With double letters the line has scrolled away, so the box begins at the top of the window.
  assert.ok(seen.line <= 0, JSON.stringify(seen));
  assert.ok(seen.top >= 0 && seen.top <= 13, JSON.stringify(seen));
  await opened.done();
});
