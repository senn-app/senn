// What only the files that Senn itself writes bring, by its meaning and not by its words. every-browser.ts opens all of each.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { nameInId } from '../../src/ids.ts';
import { isMarked } from '../../src/phrases.ts';
import { read } from '../../src/read.ts';
import { isSameText } from '../../src/sentence.ts';
import { visibleName } from '../../src/signs.ts';
import { words } from '../../src/words.ts';
import { first, said, senn, sennNames } from '../files.ts';
import { openOwn, tap, textsIn, toPart } from './open.ts';

test('a number that Senn did not count is "not known", and every other one is a number', async () => {
  let unknown = 0;
  for (const name of sennNames) {
    const data = senn(name);
    const opened = await openOwn(data);
    for (const tile of data.tiles) {
      const isUnknown = tile.key === 'since_last_visit' ? tile.new === null || data.visit.compared_with === null : tile.count === null;
      unknown += (tile.key === 'since_last_visit' ? tile.new : tile.count) === null ? 1 : 0;
      const [shown = ''] = await textsIn(opened.page, `#tile-${tile.key} .number`);
      assert.equal(shown === words.notKnown, isUnknown, `${name} ${tile.key}: ${shown}`);
      assert.ok(isUnknown || /\d/.test(shown), `${name} ${tile.key}: ${shown}`);
    }
    await opened.done();
  }
  assert.ok(unknown > 0, 'no file has a null');
});

test('when Senn could read nearly nothing, the doubt stands once above the map', async () => {
  const data = senn('nearly-nothing-read');
  const { groups } = read(data);
  const doubt = first(groups).blind;
  assert.ok(doubt !== null && groups.every(group => isSameText(group.blind, doubt)));
  const opened = await openOwn(data);
  assert.deepEqual(await textsIn(opened.page, '.maybe-more'), [`${words.maybeMore} ${said(doubt)}`]);
  assert.equal(await opened.page.locator('.group .maybe-more').count(), 0);
  const empty = groups.filter(group => group.rows.length === 0).length;
  assert.ok(empty > 0);
  assert.equal((await textsIn(opened.page, '.group')).filter(group => group.endsWith(words.cannotSay)).length, empty);
  await opened.done();
});

test('a long name is cut on the map, and its row has all that the file has. A name with a blank has its marks', async () => {
  const data = senn('names-that-break-out');
  const { rows } = read(data);
  const opened = await openOwn(data);
  const { page } = opened;
  await toPart(page, 'map');
  // How long they are is a matter of Senn. The map has room for 80 signs.
  const namesOf = (row: typeof rows[number]): string[] => [row.id, ...row.leadsTo.map(to => to.id)].map(id => visibleName(nameInId(id))).filter(name => [...name].length > 80);
  const long = rows.filter(row => namesOf(row).length > 0);
  assert.ok(long.length > 0);
  for (const row of long) {
    const place = `.row:has(#row-${row.index})`;
    // Two apps with the same name have their kind behind it, such as "web/shop… (StatefulSet)".
    const cut = (await textsIn(page, `${place} :is(.name, .program)`)).filter(shown => /…”?(?: \([A-Za-z]+\))?$/.test(shown));
    assert.equal(cut.length, namesOf(row).length);
    assert.ok(cut.every(shown => shown.length < 120), cut.join());
    await tap(page, `row-${row.index}`);
    const [says = ''] = await textsIn(page, place);
    for (const name of namesOf(row)) {
      assert.ok(says.includes(name), name);
    }
  }
  const blank = rows.filter(row => row.leadsTo.some(to => to.port === null && to.appKind === null && to.name.includes(' ')));
  assert.ok(blank.length > 0);
  for (const { index, leadsTo } of blank) {
    assert.ok(leadsTo.every(to => isMarked(to.name)));
    assert.deepEqual(await textsIn(page, `.row:has(#row-${index}) .program`), leadsTo.map(to => `${words.theName} “${to.name}”`));
  }
  await opened.done();
});
