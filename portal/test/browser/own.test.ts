// The page for somebody's own server, in Chromium: what a tap on an answer does there. npm run test:browser
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { ownWords } from '../../src/own-words.ts';
import { words } from '../../src/words.ts';
import { file, first, said, view } from '../files.ts';
import { button, numbers, openOwn, tap, textsIn } from './open.ts';

const data = file('own-server');
const id = first(data.questions).id;
const key = 'questions[0]';
const marked = (): string => getSelection()?.toString() ?? '';

test('it says that it is private and how old it is, and nothing that the example says', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  assert.deepEqual(await textsIn(page, '.top'), [ownWords.about]);
  assert.equal(await page.title(), `Senn: ${data.server}`);
  assert.equal(await page.locator('a').count(), 0);
  assert.ok(!(await page.locator('body').innerText()).includes('made-up'));
  assert.deepEqual(await textsIn(page, '.leaves'), [ownWords.leaves]);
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

test('the line is copied, or marked where the browser does not allow it', async () => {
  const line = `senn answer ${id} intended`;
  const allowed = await openOwn(data, { permissions: ['clipboard-read', 'clipboard-write'] });
  await tap(allowed.page, `pick-intended-${key}`);
  await button(allowed.page, ownWords.copy);
  await allowed.page.getByText(ownWords.copied, { exact: true }).waitFor();
  assert.equal(await allowed.page.evaluate(() => navigator.clipboard.readText()), line);
  await allowed.done();

  const refused = await openOwn(data);
  await refused.page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { value: { writeText: () => Promise.reject(new Error('no')) } }));
  await tap(refused.page, `pick-intended-${key}`);
  await button(refused.page, ownWords.copy);
  await refused.page.getByText(ownWords.notCopied, { exact: true }).waitFor();
  assert.equal(await refused.page.evaluate(marked), line);
  await refused.done();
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
  await opened.done();
});

test('two questions that are one item in the note are one card, and each has its own line', async () => {
  const opened = await openOwn(data);
  const { page } = opened;
  const two = data.questions.filter(question => question.item === 'containers-as-root');
  assert.equal(two.length, 2);
  await page.locator('.more').click();
  await page.locator('.waiting .line').filter({ hasText: said(first(first(two).says)) }).getByRole('button', { name: words.showQuestion }).click();
  assert.deepEqual(await textsIn(page, '.question .heading'), two.map(question => said(first(question.says))));
  for (const nodes of [0, 1]) {
    await page.locator('.question').nth(nodes).locator('.answer').first().click();
  }
  assert.deepEqual(await textsIn(page, '.command code'), two.map(question => `senn answer ${question.id} intended`));
  await opened.done();
});

test('the findings that no number names are behind a box with their number, in the order of the file', async () => {
  const { unnamed } = view('own-server');
  assert.equal(unnamed.length, 7);
  const opened = await openOwn(data);
  const { page } = opened;
  assert.equal(first(await textsIn(page, '#tile-others .number')), '7');
  assert.equal(await page.locator('#others').count(), 0);
  await tap(page, 'tile-others');
  assert.deepEqual(await textsIn(page, '#others .heading'), unnamed.map(found => said(first(found.says))));
  const shown = await page.locator('#others').innerText();
  assert.ok(unnamed.every(found => shown.includes(found.id)));
  // An answer to one of them was taken back after the visit.
  assert.ok(shown.includes('The next visit asks again.'));
  await opened.done();
});
