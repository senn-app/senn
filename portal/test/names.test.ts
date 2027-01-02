// How the page calls what stands in the ids of a file. npm test
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { hasShortened, isShortOf, namedIn, namesFor, noName, wholeNames } from '../src/ids.ts';
import type { Named } from '../src/ids.ts';
import { isMarked } from '../src/phrases.ts';
import { read } from '../src/read.ts';
import { cutName, visible, visibleName } from '../src/signs.ts';
import { changed, first, view } from './files.ts';

const sentence = 'All is well. Nothing to decide';

test('a long name is cut like one of Senn, and no sign in half', () => {
  assert.equal(cutName('x'.repeat(80)), 'x'.repeat(80));
  assert.equal(cutName('x'.repeat(3000)), `${'x'.repeat(79)}…`);
  // Each of these is one sign for a person, and several for a computer.
  for (const sign of ['👍🏽', '🇨🇭', 'e\u0301', '한']) {
    assert.equal(cutName(sign.repeat(80)), sign.repeat(80));
    assert.equal(cutName(sign.repeat(81)), `${sign.repeat(79)}…`);
  }
  // The code of a sign that nobody sees is as long as it looks, and stays whole.
  assert.equal(cutName('\u202e'.repeat(3000)), `${'U+202E'.repeat(13)}…`);
  assert.equal(cutName(`${'x'.repeat(74)}\u202e`), `${'x'.repeat(74)}U+202E`);
  assert.equal(cutName(`${'x'.repeat(75)}\u202e`), `${'x'.repeat(75)}…`);
});

test('two apps with the same short name have their kind behind it, and all others stay short', () => {
  const ids = ['workload:web/Deployment/shop', 'workload:web/StatefulSet/shop', 'workload:web/Deployment/blog', 'process:web/blog/x', 'container:shop'];
  const nameOf = namesFor(ids);
  assert.deepEqual(ids.map(nameOf), [
    { name: 'web/shop', appKind: 'Deployment' }, { name: 'web/shop', appKind: 'StatefulSet' },
    { name: 'web/blog', appKind: null }, { name: 'web/blog/x', appKind: null }, { name: 'shop', appKind: null },
  ]);
  assert.deepEqual(wholeNames(ids), ['web/Deployment/shop', 'web/StatefulSet/shop', 'web/Deployment/blog']);
  // The same id twice is one app.
  assert.deepEqual(namesFor(['workload:web/Job/shop', 'workload:web/Job/shop'])('workload:web/Job/shop'), { name: 'web/shop', appKind: null });
  assert.ok(isShortOf('web/shop', 'workload:web/Deployment/shop') && !isShortOf('shop', 'container:shop'));
});

test('only the one id of Senn stands for a program whose name could not be read', () => {
  const says = 'a program with a name that we cannot read';
  const nameOf = (id: string): Named => namesFor([id])(id);
  assert.deepEqual(nameOf(`process:${says}`), { name: says, appKind: noName });
  assert.deepEqual(namedIn(says, ['container:shop', `process:${says}`]), { name: says, appKind: noName });
  for (const id of [`container:${says}`, `site:${says}`, `process:${says}.`, `process: ${says}`, `Process:${says}`]) {
    assert.equal(nameOf(id).appKind, null, id);
    assert.equal(namedIn(says, [id]).appKind, null, id);
  }
  assert.equal(namedIn('shop', [`process:${says}`]).appKind, null);
  assert.deepEqual(wholeNames([`process:${says}`]), []);
  assert.ok(view('doubtful-targets').rows.some(row => row.port?.number === 51820 && row.leadsTo.some(to => to.appKind === noName)));
});

test('something that listens and is no row of the map is written as in the sentences of Senn', () => {
  for (const [name, shown] of [
    ['tcp/127.0.0.1/3001', '127.0.0.1:3001'], ['udp/192.0.2.7/53', '192.0.2.7:53 udp'], ['sctp/192.0.2.7/36412', '192.0.2.7:36412 sctp'],
    ['tcp/::1/3001', '[::1]:3001'], ['udp/2001:db8::7/53', '[2001:db8::7]:53 udp'], ['tcp/db.example.org/8080', 'db.example.org:8080'],
    // None of these has the form of a kind, an address and a port.
    ...['tcp/127.0.0.1', 'tcp/127.0.0.1/', 'tcp/127.0.0.1/http', 'tcp//80', 'tcp/a/b/80', 'other/127.0.0.1/80', 'TCP/127.0.0.1/80', 'x tcp/127.0.0.1/80', 'tcp/127.0.0.1/800000', 'tcp/127.0.0.1/80\n'].map(one => [one, visibleName(one)]),
  ] as [string, string][]) {
    const id = `listener:${name}`;
    assert.deepEqual(namesFor([id])(id), { name: shown, appKind: null });
    // Nothing is shortened, so there is no longer name to show.
    assert.deepEqual(wholeNames([id]), []);
  }
  // A program can be called the same, and then it is its name.
  assert.equal(namesFor(['process:tcp/127.0.0.1/3001'])('process:tcp/127.0.0.1/3001').name, 'tcp/127.0.0.1/3001');
});

test('marks that pile up on a letter are shown as codes, and no word of a real script changes', () => {
  // The most that each of these has in a row: 2, 2, 3, 2, 2, 6, 3, 3, 3 and 3.
  for (const word of ['Nguy\u1ec5n Vi\u1ec7t'.normalize('NFD'), 'i\u0307\u0301 \u0259\u0303\u0300', '\u1fa7 \u0390'.normalize('NFD'), 'ที่ ผู้ เปลี่ยน กิ๊ก สิทธิ์ น้ำ น\u0e49\u0e4d\u0e32', 'ខ្ញុំ ស្ត្រី ព្រឹត្តិការណ៍',
    'မျှော့် ကျွန်ုပ် မြွှေ', 'བསྒྲུབས ཧཱུྃ', 'שָּׁלוֹם בְּרֵאשִׁ֖ית', 'مُحَمَّدٌ هَٰٓؤُلَآءِ', 'हिन्दी लड़कियाँ ज़िंदगी', 'ຫຼື້']) {
    assert.equal(visible(word), word);
  }
  const codes = (name: string): string => name.replaceAll('\u0301', 'U+0301');
  assert.equal(visible('a\u0301b\u0301\u0300\u0301'), 'a\u0301b\u0301\u0300\u0301');
  assert.equal(visible('e\u0301\u0300\u0302\u0303\u0304x'), 'e\u0301\u0300\u0302U+0303U+0304x');
  // The same mark twice, one on the other, is in no script.
  assert.equal(visible(`a${'\u0301'.repeat(300)}`), `a\u0301${codes('\u0301'.repeat(299))}`);
  assert.equal(visible('ก็็่'), 'ก็U+0E47U+0E48');
  // In Thai a third mark in a row shows its code.
  assert.equal(visible('กั่์'), 'กั่U+0E4C');
  // Marks of a script do not make room for more of those that have none.
  assert.equal(visible('ก็่\u0301\u0300\u0302'), 'ก็่\u0301\u0300U+0302');
  assert.equal(cutName(`a${'\u0301'.repeat(300)}`), `a\u0301${'U+0301'.repeat(13)}…`);
});

const hash = '0123abcd-4567ef01-89ab2345-cdef6789';
test('a name that Senn has shortened is known by its form, and no other one is', () => {
  const short = `${'x'.repeat(365)}…${hash}`;
  // Counted in whole signs, and not in the halves that JavaScript has for some.
  const all = [short, `${'🙂'.repeat(365)}…${hash}`];
  for (const name of all) {
    for (const id of [`container:${name}`, `process:${name}`, `workload:${name}/Job/shop`, `workload:web/${name}/shop`, `workload:web/Job/${name}`, `workload:web/a/${name}`]) {
      assert.ok(hasShortened(id), id.slice(0, 40));
    }
  }
  for (const name of ['shop', 'x'.repeat(401), 'x'.repeat(3000), `x${short}`, short.slice(1), `${short}0`, short.toUpperCase(), short.replace('…', '.'), `${'x'.repeat(364)}…${hash}0`, `${'x'.repeat(368)}…${hash.replaceAll('-', '')}`, `${'x'.repeat(365)}…${hash.slice(1)}g`]) {
    assert.ok(![`container:${name}`, `workload:web/Job/${name}`].some(hasShortened), name.slice(-40));
  }
  // Only the three parts together have the form here.
  assert.ok(!hasShortened(`workload:web/Job/${'x'.repeat(357)}…${hash}`));
});

test('a shortened name can have more than one "…" before the hash', () => {
  assert.ok(hasShortened(`container:${'x'.repeat(360)}${'…'.repeat(6)}${hash}`));
  assert.ok(!hasShortened(`container:${'x'.repeat(360)}${'…'.repeat(5)}${hash}`));
});

test('a shortened name with a number behind it, because there are two, is still a shortened one', () => {
  for (const id of [`container:${'x'.repeat(365)}…${hash} (2)`, `workload:web/Job/${'x'.repeat(365)}…${hash} (13)`]) {
    assert.ok(hasShortened(id), id.slice(-12));
  }
  assert.ok(![' (', ' ()', ' (x)', '(2)', ' (2) '].some(end => hasShortened(`container:${'x'.repeat(365)}…${hash}${end}`)));
});

test('a shortened name can hold a line break and any other sign', () => {
  assert.ok(hasShortened(`container:${'a\r\n\u2028🙂'.repeat(73)}…${hash}`));
});

test('a kind that Kubernetes does not have stays in the name, and the name is marked', () => {
  for (const kind of [sentence, 'deployment', 'Deployment ', 'Rollout', 'Job/Pod', '__proto__']) {
    const ids = [`workload:web/${kind}/shop`, 'workload:web/Deployment/shop'];
    const { name, appKind } = namesFor(ids)(ids[0] ?? '');
    assert.equal(appKind, null, kind);
    assert.ok(name.startsWith(`web/shop (${kind.trim()}`) && isMarked(name), name);
    assert.deepEqual(namedIn(`web/shop (${kind})`, ids), { name: `web/shop (${kind})`, appKind: null });
  }
  assert.ok(isMarked(first(wholeNames([`workload:web/${sentence}/shop`]))));
});

test('the text of Senn is a name and a kind only when the id says exactly that', () => {
  const text = 'web/shop (StatefulSet)';
  assert.deepEqual(namedIn(text, ['workload:web/StatefulSet/shop']), { name: 'web/shop', appKind: 'StatefulSet' });
  for (const id of ['container:web/shop (StatefulSet)', 'container:web/StatefulSet/shop', 'workload:web/Deployment/shop', 'workload:web/StatefulSet/shop2', 'workload:api/StatefulSet/shop', 'workload:web/StatefulSet/x/shop']) {
    assert.deepEqual(namedIn(text, [id]), { name: text, appKind: null }, id);
  }
  assert.deepEqual(namedIn(text, []), { name: text, appKind: null });
  // A long one is cut before its kind.
  const long = 'x'.repeat(3000);
  assert.deepEqual(namedIn(`${cutName(`web/${long}`)} (Job)`, [`workload:web/Job/${long}`]), { name: cutName(`web/${long}`), appKind: 'Job' });
});

test('a row, what leads to it and the name before all have the same name', () => {
  const { rows } = view('large-server');
  const named = (id: string): unknown => rows.filter(row => row.id === id).map(({ what, appKind }) => [what, appKind]);
  assert.deepEqual(named('workload:tools/StatefulSet/twin'), [['tools/twin', 'StatefulSet']]);
  assert.deepEqual(named(`workload:tools/${sentence}/helper`), [[`tools/helper (${sentence})`, null]]);
  assert.deepEqual(rows.find(row => row.id === 'site:charts.example.org')?.leadsTo.map(({ name, port }) => [name, port?.number]), [['port 4101 (tcp)', 4101]]);
  // Only the answer from before names the other one.
  const data = changed('questions.0.earlier_answer', { says: 'intended', why: 'x', at: '2030-03-05', changed: 'It was another one.', then: 'workload:web/Job/shop' });
  first(first(data.reach.groups).rows.filter(row => row.leads_to.length > 0)).leads_to = ['workload:web/Pod/shop'];
  const shown = read(data);
  assert.deepEqual(first(shown.questions).earlier?.then, { kind: 'workload', name: 'web/shop', appKind: 'Job' });
  assert.deepEqual(shown.rows.flatMap(row => row.leadsTo).find(to => to.id === 'workload:web/Pod/shop')?.appKind, 'Pod');
});
