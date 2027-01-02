// The data file: what read.ts takes, and what it refuses. npm test
import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { groupKeys } from '../src/format.ts';
import type { SennFile, Sentence } from '../src/format.ts';
import { limits, read, Unreadable } from '../src/read.ts';
import type { Finding, Tile, View } from '../src/read.ts';
import { ownWords, visible } from '../src/signs.ts';
import { asking, hiddenCount, holesAnswers, isBare, linesOf, openQuestions, ownAnswer, sharedBy, shownCount, statusAnswers, uncheckedOf } from '../src/state.ts';
import { asText, isSameText } from '../src/sentence.ts';
import { at, changed, file, first, full, large, names, portal, said, senn, sennNames, strings, text, view } from './files.ts';

const tile = (v: View, key: Tile['key']): Tile => {
  const found = v.tiles.find(one => one.key === key);
  assert.ok(found);
  return found;
};

const aboutHoles = (v: View): Finding[] => {
  const found = tile(v, 'known_holes');
  assert.ok(found.key === 'known_holes');
  return found.lines;
};
const refused = (data: unknown, field: string): void => {
  assert.throws(() => read(data), error => {
    assert.ok(error instanceof Unreadable, String(error));
    assert.deepEqual(error.problem, { why: 'field', field });
    return true;
  }, field);
};

test('the data folders hold the files we test', () => {
  assert.deepEqual(['data', 'test/data'].flatMap(folder => readdirSync(join(portal, folder))).sort(), names.map(name => `${name}.json`).sort());
});

for (const name of names) {
  test(`${name}: every number is the number of what is behind it`, () => {
    const v = view(name);
    assert.equal(v.tiles.length, 5);
    for (const one of v.tiles) {
      // Without a number nothing is behind it.
      assert.equal(one.lines.length, one.count ?? 0, one.key);
      if (one.key !== 'could_not_see') {
        assert.equal(one.lines.filter(found => found.notChecked !== null).length, one.notChecked, one.key);
      }
      if (one.key === 'since_last_visit') {
        assert.deepEqual([one.new ?? 0, one.gone ?? 0], ['new', 'gone'].map(since => one.lines.filter(found => found.since === since).length));
      }
    }
  });

  test(`${name}: every row of the map says what it rests on, and all that was not read for it`, () => {
    const data = file(name);
    const v = view(name);
    assert.deepEqual(v.groups.map(group => group.key), ['anywhere', 'unknown', 'private', 'containers', 'server']);
    data.reach.groups.forEach((group, g) => group.rows.forEach((row, r) => {
      const shown = at(at(v.groups, g).rows, r);
      assert.ok(shown.restsOn.length > 0);
      assert.deepEqual(shown.notRead.map(said), [...group.not_read, ...row.not_read].map(one => typeof one === 'string' ? visible(one) : said(one)));
    }));
  });
}

test('a group with rows says that something may pass traffic on, and an empty one does not', () => {
  for (const name of names.filter(one => one !== 'own-server')) {
    for (const { key, parts } of view(name).groups) {
      const [{ title, rows }] = parts as [View['groups'][number]['parts'][number]];
      const may = rows.length > 0 && key !== 'anywhere' && key !== 'unknown';
      assert.equal(/, unless .+ passes it on$/.test(asText(title)), may, `${name}: ${asText(title)}`);
    }
  }
});

test('each row stands under its own heading, and no heading names its own row', () => {
  const group = view('own-server').groups.find(one => one.key === 'containers');
  assert.ok(group);
  const inside = 'Only from this server and its containers';
  assert.deepEqual(group.parts.map(({ title, rows }) => [asText(title), rows.map(row => row.leadsTo[0]?.name ?? row.what)]), [
    [`${inside}, unless container caddy or container traefik passes it on`, ['shop', 'shop-worker']],
    [`${inside}, unless container traefik passes it on`, ['caddy']],
    [`${inside}, unless container caddy passes it on`, ['traefik']],
    [inside, ['batch']],
  ]);
  for (const name of names) {
    for (const { parts, rows } of view(name).groups) {
      assert.deepEqual(parts.flatMap(part => part.rows), rows);
    }
  }
});

test('a heading without a row, twice, or out of order is refused', () => {
  const place = 'reach.groups.3.titles';
  const field = 'reach.groups[3]';
  refused(changed(place, [], 'own-server'), `${field}.titles`);
  const { titles } = at(file('own-server').reach.groups, 3);
  refused(changed(place, [...titles, 'One more'], 'own-server'), `${field}.titles[4]`);
  refused(changed(place, titles.with(3, at(titles, 1)), 'own-server'), `${field}.titles[3]`);
  refused(changed(place, titles.slice(0, 3), 'own-server'), `${field}.rows[4].title`);
  refused(changed('reach.groups.3.rows.0.title', 3, 'own-server'), `${field}.rows[1].title`);
  refused(changed('reach.groups.0.rows.3.title', 1), 'reach.groups[0].rows[3].title');
  refused(changed('reach.groups.0.rows.0.title', undefined), 'reach.groups[0].rows[0].title');
  // A group without rows has exactly one.
  const empty = file('first-visit');
  const group = empty.reach.groups.find(one => one.rows.length === 0);
  assert.ok(group);
  group.titles = ['One', 'Two'];
  refused(empty, `reach.groups[${empty.reach.groups.indexOf(group)}].titles`);
});

// A container can be called by a sign that nobody sees, and another one by the letters of its code. The page shows both in the same
// way, and the names are still two.
const lookingTheSame = [['a\u200b', 'aU+200B'], ['a  b', 'a U+0020b'], [' ', 'U+0020']] as const;

test('two headings that only look the same are two, and the file is not refused', () => {
  const unless = (name: string): Sentence => ['Only from this server, unless ', { name }, ' passes it on'];
  const place = 'reach.groups.3.titles';
  const { titles } = at(file('own-server').reach.groups, 3);
  for (const [one, other] of lookingTheSame) {
    const { parts } = at(read(changed(place, titles.with(0, unless(one)).with(1, unless(other)), 'own-server')).groups, 3);
    assert.deepEqual(at(parts, 0).title, at(parts, 1).title);
    assert.notDeepEqual(at(parts, 0).rows, at(parts, 1).rows);
    for (const same of [one, other]) {
      refused(changed(place, titles.with(0, unless(same)).with(1, unless(same)), 'own-server'), 'reach.groups[3].titles[1]');
    }
  }
  // One part is the same alone and in a list.
  refused(changed(place, titles.with(0, { unsplit: 'One.' }).with(1, [{ unsplit: 'One.' }]), 'own-server'), 'reach.groups[3].titles[1]');
});

test('what was not read for a row stays when it only looks like what was not read for its group', () => {
  const about = (name: string): Sentence => ['Not read: ', { name }, '.'];
  const data = (ofGroup: string, ofRow: string): SennFile => {
    const own = changed('reach.groups.0.not_read', [about(ofGroup)]);
    first(first(own.reach.groups).rows).not_read = [about(ofRow)];
    return own;
  };
  for (const [one, other] of lookingTheSame) {
    assert.equal(first(read(data(one, other)).rows).notRead.length, 2);
    refused(data(one, one), 'reach.groups[0].rows[0].not_read[0]');
    refused(data(other, other), 'reach.groups[0].rows[0].not_read[0]');
  }
});

test('in a made-up file, a row that leads to a container says of its known holes what the container says', () => {
  for (const name of names.filter(one => !['strange-names', 'own-server', 'large-server'].includes(one))) {
    const { rows } = view(name);
    for (const row of rows) {
      const container = row.leadsTo.length > 0 ? rows.find(one => row.leadsTo.some(to => to.id === one.id) && one.id.startsWith('container:')) : undefined;
      if (container) {
        assert.deepEqual([row.holes, row.holesNotChecked], [container.holes, container.holesNotChecked], `${name}: ${row.id}`);
      }
    }
  }
});

test('how many images are behind a row is the number of its containers, and not of all that it leads to', () => {
  const images = (leadsTo: string[]): number => at(read(changed('reach.groups.0.rows.1.leads_to', leadsTo)).rows, 1).images;
  assert.deepEqual([images(['process:docker-proxy', 'container:proxy']), images(['container:proxy', 'container:other']), images(['process:nc', 'socket:/run/a.sock']), images([])], [1, 2, 0, 0]);
  // A site can lead to a port, and that port to a container, or to an image that nobody looked into.
  const { rows } = view('large-server');
  assert.deepEqual(['status.example.org', 'search.example.org'].map(what => rows.find(row => row.what === what)?.images), [2, 2]);
  assert.equal(at(view('own-server').rows.filter(row => row.id.startsWith('container:')), 0).images, 1);
});

test('what we know of a target in doubt stands at its row, also when the row leads nowhere', () => {
  const rows = view('doubtful-targets').rows.filter(row => row.aboutTargets.length > 0);
  assert.equal(rows.length, 5);
  assert.ok(rows.some(row => row.leadsTo.length === 0) && rows.some(row => row.leadsTo.length > 1));
  assert.ok(rows.every(row => row.aboutTargets.every(one => typeof one !== 'string')));
  const place = 'reach.groups.0.rows.0.about_targets';
  for (const nothing of [undefined, null]) {
    assert.deepEqual(first(read(nothing === null ? changed(place, null) : file('one-question')).rows).aboutTargets, []);
  }
  const field = 'reach.groups[0].rows[0].about_targets';
  refused(changed(place, []), field);
  refused(changed(place, 'One.'), field);
  refused(changed(place, ['One.', '']), `${field}[1]`);
});

test('a port whose program was not read stands among the others when there is something to say about where it leads', () => {
  const row = view('many-ports').rows.find(isBare);
  assert.ok(row);
  assert.equal(isBare({ ...row, aboutTargets: ['Nothing listens there.'] }), false);
});

test('a name in a sentence is told apart from the words around it', () => {
  const says = (value: unknown): unknown => first(first(read(changed('questions.0.says.0', value)).questions).says);
  assert.deepEqual(says([{ name: 'nc' }, ' listens.']), [{ kind: 'name', text: 'nc' }, ' listens.']);
  assert.deepEqual(says({ unsplit: 'nc listens.' }), [{ kind: 'unsplit', text: 'nc listens.' }]);
  // A kind that is new is as foreign as a name.
  assert.deepEqual(says(['The file ', { path: '/srv/a\u202eb' }]), ['The file ', { kind: 'path', text: '/srv/aU+202Eb' }]);
  assert.deepEqual(says([{ name: ' ' }]), [{ kind: 'name', text: 'U+0020' }]);
  for (const wrong of [[], [''], [' '], [{}], [{ name: '' }], [{ name: 7 }], [{ name: 'a', other: 'b' }], [['a']], [null], {}, { unsplit: ' ' }, { name: ['a'] }]) {
    assert.throws(() => says(wrong), Unreadable, JSON.stringify(wrong));
  }
  // The same signs with a name at another place are another sentence.
  assert.equal(isSameText('nc listens.', [{ kind: 'name', text: 'nc' }, ' listens.']), false);
});

test('a port has a number and a protocol, or it is none', () => {
  const port = (value: unknown): unknown => first(read(changed('reach.groups.0.rows.0.port', value)).rows).port;
  for (const right of [null, { number: 1, protocol: 'sctp' }, { number: 65535, protocol: 'udp' }]) {
    assert.deepEqual(port(right), right);
  }
  for (const [wrong, field] of [[{ number: 0, protocol: 'tcp' }, '.number'], [{ number: 65536, protocol: 'tcp' }, '.number'], [{ number: 22, protocol: 'dccp' }, '.protocol'], [{ number: 22 }, '.protocol'], [22, ''], [undefined, '']] as const) {
    refused(changed('reach.groups.0.rows.0.port', wrong), `reach.groups[0].rows[0].port${field}`);
  }
  // One with another protocol still listens, and has no program behind it.
  const other = view('own-server').rows.find(row => row.what === 'port 5001 (other)');
  assert.ok(other?.isPort && other.port === null);
});

test('a kind of thing that is new is taken, and its name is shown', () => {
  const data = changed('reach.groups.0.rows.0.leads_to', ['tunnel:home:1']);
  first(first(data.reach.groups).rows).id = 'balloon:up';
  assert.equal(first(first(read(data).rows).leadsTo).name, 'home:1');
});

test('the file says which answers this Senn takes', () => {
  assert.deepEqual(view('own-server').answers, ['intended', 'not_true']);
  refused(changed('answers', []), 'answers');
  refused(changed('answers', ['intended', 'intended']), 'answers[1]');
  refused(changed('answers', ['wrong']), 'answers[0]');
  refused(changed('answers'), 'answers');
});

test('what was seen only in part has a list of its own, and the tile counts both', () => {
  const data = file('one-question');
  data.visit.partly = 'Some of it we saw only in part. The list says what is missing.';
  refused(data, 'visit.partly');
  data.seen_in_part = ['The timers.'];
  refused(data, 'tiles[2].count');
  Object.assign(at(data.tiles, 2), { count: 4 });
  const v = read(data);
  assert.deepEqual([v.couldNotSee.length, v.seenInPart, tile(v, 'could_not_see').lines.length], [3, ['The timers.'], 4]);
  refused(changed('visit.partly'), 'visit.partly');
  refused(changed('seen_in_part'), 'seen_in_part');
  // It is enough for a group that may miss rows.
  assert.deepEqual([view('own-server').couldNotSee, view('own-server').groups.filter(group => group.blind !== null).length], [[], 1]);
});

test('a finding says its rule, what it is about and who decides', () => {
  for (const [name, wrong] of [['rule', ' '], ['kind', 'balloon'], ['decides', 'me'], ['item', '']] as const) {
    refused(changed(`questions.0.${name}`, wrong), `questions[0].${name}`);
  }
  for (const name of ['rule', 'kind', 'decides']) {
    refused(changed(`everything.0.${name}`), `everything[0].${name}`);
  }
  const v = view('own-server');
  // One item in the note is several findings in the file, one after the other.
  const items = [...v.findings.values()].map(found => found.item).filter((item, i, all) => item !== null && item !== all[i - 1]);
  assert.equal(new Set(items).size, items.length);
  assert.ok(items.length > 1);
  assert.deepEqual([...new Set([...v.findings.values()].map(found => found.severity))].sort(), ['critical', 'high', 'informational', 'low', 'medium', null].sort());
});

test('what was answered after the visit holds, and the numbers of the file stay those of the visit', () => {
  const v = view('own-server');
  const [open, answered] = [tile(v, 'open_questions'), tile(v, 'answered')];
  assert.ok(open.key === 'open_questions' && answered.key === 'answered');
  assert.deepEqual([open.count, answered.count], [6, 1]);
  // One question has its answer and an answer was taken back.
  assert.equal(openQuestions(new Map(), v).length, 5);
  assert.deepEqual([open, answered].map(one => linesOf(one, new Map(), v).length), [5, 1]);
  const back = [...v.findings.values()].find(found => found.parts.some(one => one.later?.answer === null));
  assert.ok(back && answered.lines.includes(back) && !linesOf(answered, new Map(), v).includes(back));
  refused(changed('questions.0.later', { at: '2030-03-06' }), 'questions[0].later.answer');
  refused(changed('questions.0.later', { answer: null }), 'questions[0].later.at');
  refused(changed('questions.0.later', { at: '2030-03-06', answer: null }, 'every-answer'), 'questions[0].later');
});

test('a question whose answer was taken back after the visit is asked again', () => {
  const data = changed('questions.0.answer', { says: 'intended', at: '2030-03-05' });
  const { id } = first(data.questions);
  Object.assign(first(data.tiles), { count: 0, leads_to: [] });
  const answered = at(data.tiles, 3);
  Object.assign(answered, { count: 5, leads_to: [...answered.leads_to, id] });
  assert.equal(openQuestions(new Map(), read(data)).length, 0);
  first(data.questions).later = { at: '2030-03-06', answer: null };
  const v = read(data);
  const open = first(v.tiles);
  assert.ok(open.key === 'open_questions');
  assert.deepEqual(linesOf(open, new Map(), v), openQuestions(new Map(), v));
  assert.equal(openQuestions(new Map(), v).length, 1);
});

test('the made-up files hold every new field, with and without something in it', () => {
  const all = names.map(file);
  const rows = all.flatMap(one => one.reach.groups.flatMap(group => group.rows));
  const both = (values: unknown[], what: string): void => {
    assert.ok(values.some(value => value === null || value === undefined || value === 0), `${what}: nothing`);
    assert.ok(values.some(value => value !== null && value !== undefined && value !== 0), `${what}: something`);
  };
  both(all.map(one => one.left_out), 'left_out');
  both(rows.map(row => row.known_holes), 'known_holes');
  both(rows.map(row => row.known_holes_not_checked), 'known_holes_not_checked');
  both(all.flatMap(one => one.tiles.map(other => other.could_not_see)), 'could_not_see of a tile');
  both(all.flatMap(one => one.reach.groups.map(group => group.not_read.length)), 'not_read of a group');
  both(all.flatMap(one => one.questions.map(question => question.earlier_answer?.then)), 'then');
  assert.ok(rows.some(row => row.known_holes?.critical === 0 && row.known_holes.high === 0));
  assert.ok(rows.some(row => row.known_holes?.critical === 0 && row.known_holes.high > 0));
  assert.ok(rows.some(row => (row.known_holes?.critical ?? 0) > 0));
  assert.equal(file('many-ports').reach.groups.flatMap(group => group.rows).length, 37);
});

test('the made-up files say what Senn would say', () => {
  const own = view('own-server');
  const rank: Record<string, number> = { critical: 5, high: 4, medium: 3, low: 2, informational: 1 };
  const severities = own.questions.map(question => rank[question.severity ?? ''] ?? 0);
  assert.deepEqual(severities, [...severities].sort((a, b) => b - a));
  assert.equal(own.questions[0]?.id, 'a2f0c6d19b7e4835');
  const openIds = openQuestions(new Map(), own).map(found => found.id);
  const answeredTile = tile(own, 'answered');
  assert.ok(answeredTile.key === 'answered');
  const answeredIds = linesOf(answeredTile, new Map(), own).map(found => found.id);
  assert.deepEqual(openIds.filter(id => answeredIds.includes(id)), []);

  const many = view('many-questions');
  const data = file('many-questions');
  const anywhere = many.groups.find(group => group.key === 'anywhere');
  const containers = many.groups.find(group => group.key === 'containers');
  assert.ok(anywhere && containers);
  const publicContainers = new Set(anywhere.rows.flatMap(row => row.leadsTo.filter(to => to.id.startsWith('container:')).map(to => to.id)));
  assert.deepEqual(containers.rows.map(row => row.id).filter(id => publicContainers.has(id)), []);
  for (const [id, port] of [['0000000000000109', 8080], ['000000000000010a', 9443]] as const) {
    const found = many.findings.get(id);
    assert.ok(found);
    assert.equal(found.reach?.group, 'anywhere');
    assert.ok(found.places.some(place => place.port?.number === port));
    assert.ok(found.whyHere !== null && asText(found.whyHere).includes('anywhere'));
  }
  assert.equal(many.findings.get('0000000000000118'), undefined);
  const group = data.reach.groups.find(one => one.key === 'containers');
  assert.ok(group);
  assert.ok(Array.isArray(group.titles[0]));
  assert.ok(JSON.stringify(group.titles[0]).includes('"name":"front"'));
  assert.ok(!JSON.stringify(data).includes('proxy'));
});

test('the page keeps the order of the file', () => {
  const data = file('docker-not-read');
  data.questions.reverse();
  const ids = at(data.tiles, 1).leads_to.reverse();
  const v = read(data);
  assert.deepEqual(v.questions.map(question => question.id), data.questions.map(question => question.id));
  assert.deepEqual(linesOf(tile(v, 'known_holes') as Exclude<Tile, { key: 'could_not_see' }>, new Map(), v).map(found => found.id), ids);
});

test('a file in another format is refused', () => {
  for (const wrong of [undefined, null, 'text', [], {}, { ...file('one-question'), format: 'senn.view/v9' }]) {
    assert.throws(() => read(wrong), error => {
      assert.ok(error instanceof Unreadable);
      assert.deepEqual(error.problem, { why: 'format', format: 'senn.view/v0-draft' });
      return true;
    });
  }
});

test('a value of the wrong kind is refused, with the place that is wrong', () => {
  refused(changed('everything.3.answer.says', 'wrong'), 'everything[3].answer.says');
  refused(changed('questions.0.severity', 'huge'), 'questions[0].severity');
  refused(changed('questions.0.each', 'x'), 'questions[0].each');
  refused(changed('reach.groups.0.key', 'moon'), 'reach.groups[0].key');
  refused(changed('reach.groups.0.rows.0.rests_on', 'x'), 'reach.groups[0].rows[0].rests_on');
  refused(changed('tiles.0.count', -1), 'tiles[0].count');
  refused(changed('tiles.0.count', '1'), 'tiles[0].count');
  refused(changed('server', null), 'server');
});

test('a text is refused when it is empty, only spaces, or no text, also where it can be left out', () => {
  const places: [string, string][] = [
    ['server', 'server'],
    ['visit.sentence', 'visit.sentence'],
    ['questions.0.says.0', 'questions[0].says[0]'],
    ['questions.0.says.1', 'questions[0].says[1]'],
    ['questions.0.why_here', 'questions[0].why_here'],
    ['questions.0.what_to_do', 'questions[0].what_to_do'],
    ['questions.0.not_checked', 'questions[0].not_checked'],
    ['questions.0.covers', 'questions[0].covers'],
    ['questions.0.until', 'questions[0].until'],
    ['questions.0.earlier_answer.why', 'questions[0].earlier_answer.why'],
    ['questions.0.earlier_answer.changed', 'questions[0].earlier_answer.changed'],
    ['questions.0.reasons.intended.0', 'questions[0].reasons.intended[0]'],
    ['everything.3.answer.why', 'everything[3].answer.why'],
    ['everything.3.answer.covers', 'everything[3].answer.covers'],
    ['everything.3.answer.until', 'everything[3].answer.until'],
    ['reach.groups.0.titles.0', 'reach.groups[0].titles[0]'],
    ['visit.partly', 'visit.partly'],
    ['questions.0.rule', 'questions[0].rule'],
    ['reach.groups.0.could_not_see', 'reach.groups[0].could_not_see'],
    ['reach.groups.0.not_read.0', 'reach.groups[0].not_read[0]'],
    ['reach.groups.0.rows.0.known_holes_not_checked', 'reach.groups[0].rows[0].known_holes_not_checked'],
    ['tiles.1.could_not_see', 'tiles[1].could_not_see'],
    ['tiles.4.could_not_see', 'tiles[4].could_not_see'],
    ['reach.groups.0.rows.0.what', 'reach.groups[0].rows[0].what'],
    ['reach.groups.0.rows.0.address', 'reach.groups[0].rows[0].address'],
    ['reach.below.0', 'reach.below[0]'],
    ['could_not_see.0', 'could_not_see[0]'],
  ];
  for (const [place, field] of places) {
    for (const wrong of ['', ' ', '\u00a0', 7, true, []]) {
      // A name of blanks is a name.
      if (!['server', 'what'].includes(place.split('.').at(-1) ?? '') || typeof wrong !== 'string' || wrong === '') {
        refused(changed(place, wrong), field);
      }
    }
  }
});

test('format, rule 1: an unknown field is refused, everywhere', () => {
  const places: [string, string][] = [
    ['', ''],
    ['visit.', 'visit.'],
    ['questions.0.', 'questions[0].'],
    ['questions.0.reach.', 'questions[0].reach.'],
    ['questions.0.reasons.', 'questions[0].reasons.'],
    ['questions.0.earlier_answer.', 'questions[0].earlier_answer.'],
    ['questions.0.each.0.', 'questions[0].each[0].'],
    ['visit.compared_with.', 'visit.compared_with.'],
    ['everything.3.answer.', 'everything[3].answer.'],
    ['tiles.1.', 'tiles[1].'],
    ['tiles.4.', 'tiles[4].'],
    ['reach.', 'reach.'],
    ['reach.groups.0.', 'reach.groups[0].'],
    ['reach.groups.0.rows.0.', 'reach.groups[0].rows[0].'],
    ['reach.groups.0.rows.1.known_holes.', 'reach.groups[0].rows[1].known_holes.'],
  ];
  for (const [place, field] of places) {
    const name = place.includes('each') ? 'every-answer' : 'one-question';
    refused(changed(`${place}not_cheked`, null, name), `${field}not_cheked`);
  }
  // These have a field that the other kind of tile or answer has.
  refused(changed('tiles.4.count', 2), 'tiles[4].count');
  refused(changed('tiles.1.new', 0), 'tiles[1].new');
  refused(changed('everything.3.answer.changed', 'x'), 'everything[3].answer.changed');
  refused(changed('everything.3.answer.then', 'process:x'), 'everything[3].answer.then');
});

test('format, rule 2: an id stands once', () => {
  const twice = file('one-question');
  twice.questions.push(first(twice.questions));
  refused(twice, 'questions[1].id');
  refused(changed('everything.0.id', first(file('one-question').questions).id), 'everything[0].id');
  refused(changed('reach.groups.1.rows.0.id', 'listener:tcp/0.0.0.0/22'), 'reach.groups[1].rows[0].id');
  refused(changed('questions.0.each.1.id', '83d0b1d4c60b3fac', 'every-answer'), 'questions[0].each[1].id');
});

test('format, rule 3: each has an entry, and then the finding itself has no answer', () => {
  refused(changed('questions.0.each', []), 'questions[0].each');
  refused(changed('everything.0.each', []), 'everything[0].each');
  refused(changed('questions.0.covers', 'x', 'every-answer'), 'questions[0].covers');
  refused(changed('questions.0.until', 'x', 'every-answer'), 'questions[0].until');
  refused(changed('questions.0.answer', { says: 'intended', at: '2030-03-05' }, 'every-answer'), 'questions[0].answer');
  refused(changed('questions.0.rows', ['container:shop'], 'every-answer'), 'questions[0].rows');
  // An empty list says nothing, so nothing gets lost with it.
  assert.equal(first(read(changed('questions.0.rows', [], 'every-answer')).questions).places.length, 2);
});

test('format, rule 4: what an answer is for, what brings it back, and the reasons can be missing', () => {
  for (const name of ['covers', 'until', 'reasons']) {
    for (const nothing of [undefined, null]) {
      const [question] = read(changed(`questions.0.${name}`, nothing)).questions;
      const { covers, until } = first(question?.parts ?? []);
      assert.equal({ covers, until, reasons: question?.reasons }[name], null);
    }
  }
  read(changed('questions.0.each.1.covers', undefined, 'every-answer'));
});

test('format, rule 5: an earlier answer says what changed', () => {
  refused(changed('questions.0.earlier_answer.changed'), 'questions[0].earlier_answer.changed');
  refused(changed('questions.0.earlier_answer.changed', null), 'questions[0].earlier_answer.changed');
});

test('format, rule 6: what we could not look at cannot be left out', () => {
  refused(changed('questions.0.not_checked'), 'questions[0].not_checked');
  refused(changed('everything.1.not_checked'), 'everything[1].not_checked');
  refused(changed('tiles.1.not_checked'), 'tiles[1].not_checked');
  refused(changed('tiles.1.not_checked', null), 'tiles[1].not_checked');
  refused(changed('reach.groups.3.could_not_see'), 'reach.groups[3].could_not_see');
  refused(changed('reach.groups.3.not_read'), 'reach.groups[3].not_read');
  refused(changed('tiles.1.could_not_see'), 'tiles[1].could_not_see');
  refused(changed('tiles.4.could_not_see'), 'tiles[4].could_not_see');
  refused(changed('reach.groups.0.rows.0.known_holes'), 'reach.groups[0].rows[0].known_holes');
  refused(changed('reach.groups.0.rows.0.known_holes_not_checked'), 'reach.groups[0].rows[0].known_holes_not_checked');
  refused(changed('left_out'), 'left_out');
  refused(changed('left_out', null), 'left_out');
  refused(changed('left_out', -1), 'left_out');
});

test('format, rule 7: all five tiles and all five groups, once each, and the groups in their order', () => {
  const { tiles, reach: { groups } } = file('one-question');
  refused(changed('tiles', tiles.slice(1)), 'tiles');
  refused(changed('tiles', []), 'tiles');
  refused(changed('tiles', [...tiles, at(tiles, 1)]), 'tiles[5].key');
  refused(changed('reach.groups', groups.filter(group => group.rows.length !== 1)), 'reach.groups');
  refused(changed('reach.groups', []), 'reach.groups');
  refused(changed('reach.groups.1.key', 'anywhere'), 'reach.groups[1].key');
  assert.deepEqual(groups.map(group => group.key), groupKeys);
  refused(changed('reach.groups', groups.toReversed()), 'reach.groups[0].key');
});

test('format, rule 8: a tile names only findings of the file, and its numbers fit them', () => {
  refused(changed('tiles.1.leads_to.0', 'nobody'), 'tiles[1].leads_to[0]');
  refused(changed('tiles.1.leads_to.1', '4244549e53e72404'), 'tiles[1].leads_to[1]');
  refused(changed('tiles.1.count', 5), 'tiles[1].count');
  refused(changed('tiles.2.count', 2), 'tiles[2].count');
  refused(changed('tiles.2.leads_to', ['4244549e53e72404']), 'tiles[2].leads_to');
  refused(changed('tiles.1.not_checked', 1), 'tiles[1].not_checked');
  refused(changed('tiles.1.not_checked', 0, 'docker-not-read'), 'tiles[1].not_checked');
  refused(changed('tiles.4.new', 2), 'tiles[4].new');
  refused(changed('tiles.4.gone', 0), 'tiles[4].gone');
  refused(changed('tiles.4.not_checked', 1), 'tiles[4].not_checked');
  refused(changed('tiles.4.not_checked', 0, 'docker-not-read'), 'tiles[4].not_checked');
});

test('the tile for the open questions names each of them', () => {
  const none = file('one-question');
  Object.assign(first(none.tiles), { count: 0, leads_to: [] });
  refused(none, 'tiles[0].leads_to');
  refused(changed('tiles.0.leads_to.0', '4244549e53e72404'), 'tiles[0].leads_to');
});

test('format, rule 9: what is behind "Since the last visit" is new, gone or not checked', () => {
  const data = changed('everything.2.since', null);
  Object.assign(at(data.tiles, 4), { new: 0 });
  refused(data, 'tiles[4].leads_to[0]');
});

test('format, rule 10: a finding names rows that are on the map', () => {
  refused(changed('questions.0.rows.0', 'listener:none'), 'questions[0].rows[0]');
  refused(changed('everything.0.each.0.rows.0', 'container:proxy'), 'everything[0].each[0].rows[0]');
  refused(changed('questions.0.each.1.rows.0', 'container:none', 'every-answer'), 'questions[0].each[1].rows[0]');
});

test('a finding, and an entry in its each, names a row once', () => {
  const twice = ['listener:tcp/0.0.0.0/9100', 'listener:tcp/0.0.0.0/9100'];
  refused(changed('questions.0.rows', twice), 'questions[0].rows[1]');
  const data = large(10, 4);
  const found = first(data.questions);
  const part = first(found.each ?? []);
  part.rows = [...part.rows ?? [], ...part.rows ?? []];
  refused(data, 'questions[0].each[0].rows[1]');
});

test('format, rule 11: a day is a real day, and a time a real time', () => {
  for (const wrong of ['2030-13-05', '2030-00-05', '2030-02-29', '2030-04-31', '2030-03-00', '2100-02-29', '2030-03-05T24:00:00Z', '2030-03-05T12:60:00Z', '2030-03-05T12:00:60Z', '5 March 2030']) {
    refused(changed('visit.at', wrong), 'visit.at');
  }
  for (const right of ['2028-02-29', '2000-02-29', '2030-12-31T23:59:59.5Z']) {
    read(changed('visit.at', right));
  }
});

test('an id of a thing has a kind and a name', () => {
  for (const wrong of ['container:', ':shop', ' :shop', 'shop', ':']) {
    refused(changed('reach.groups.0.rows.0.leads_to.0', wrong), 'reach.groups[0].rows[0].leads_to[0]');
  }
});

test('format, rule 12: a finding that no tile names is kept apart, and a question always has a tile', () => {
  const data = file('one-question');
  assert.deepEqual(read(data).unnamed, []);
  data.everything.push({ ...first(data.everything), id: 'nobody names me', each: null, what_to_do: null });
  assert.deepEqual(read(data).unnamed.map(found => found.id), ['nobody names me']);
  // Six, and one whose answer was taken back after the visit, so that it stands behind no tile any more.
  const { unnamed } = view('own-server');
  assert.deepEqual([unnamed.length, unnamed.filter(found => found.parts.some(part => part.later !== null)).map(found => found.id)], [1, ['e31d7dd25c71c405']]);
  // The example has no place for them.
  assert.ok(names.every(name => ['own-server', 'large-server', 'many-questions'].includes(name) || view(name).unnamed.length === 0));
  // A question with its answer in the file is not open, so another tile has to name it.
  const answered = changed('questions.0.answer', { says: 'intended', at: '2030-03-05' });
  Object.assign(first(answered.tiles), { count: 0, leads_to: [] });
  refused(answered, 'tiles[3].leads_to');
});

test('Worth doing takes unnamed findings with something to do, worst rating first, items together, and no rating last', () => {
  const own = view('own-server');
  assert.deepEqual(own.worth.map(found => found.key), ['everything[0]', 'everything[1]', 'everything[2]', 'everything[3]', 'everything[5]', 'everything[6]']);
  assert.deepEqual(own.unnamed.map(found => found.key), ['everything[4]']);
  // Item of two counts with its worst, stays together, ties keep file order, no rating last.
  const data = structuredClone(file('own-server'));
  const items = data.everything;
  at(items, 0).severity = 'low';
  at(items, 0).item = 'pair';
  at(items, 1).severity = 'critical';
  at(items, 2).severity = 'high';
  at(items, 2).item = 'pair';
  at(items, 3).severity = 'medium';
  at(items, 5).severity = 'low';
  at(items, 6).severity = null;
  assert.deepEqual(read(data).worth.map(found => found.key), ['everything[1]', 'everything[0]', 'everything[2]', 'everything[3]', 'everything[5]', 'everything[6]']);
  // The one left in Also found moves there when it has something to do, and Also found is empty.
  at(items, 4).what_to_do = 'Do it.';
  assert.deepEqual(read(data).unnamed, []);
  assert.ok(read(data).worth.some(found => found.key === 'everything[4]'));
});

test('format, rule 13: a finding says at least one sentence, in a list', () => {
  refused(changed('questions.0.says', []), 'questions[0].says');
  refused(changed('questions.0.says', 'One text.'), 'questions[0].says');
});

test('format, rule 14: what was not read for a whole group does not stand at a row again', () => {
  refused(changed('reach.groups.0.rows.1.not_read', ['Something else.', 'Not tried from outside.']), 'reach.groups[0].rows[1].not_read[1]');
});

test('format, rule 15: a row has known holes, or says why nobody looked, or both when somebody looked into some of its images', () => {
  const both = at(read(changed('reach.groups.0.rows.1.known_holes_not_checked', 'Nobody looked into the other image.')).rows, 1);
  assert.deepEqual([both.holes, both.holesNotChecked], [{ critical: 0, high: 3 }, 'Nobody looked into the other image.']);
  for (const wrong of [0, 3, '3', [], {}, { critical: 1 }, { critical: 1, high: null }, { critical: -1, high: 0 }]) {
    assert.throws(() => read(changed('reach.groups.0.rows.1.known_holes', wrong)), Unreadable);
  }
});

test('format, rule 16: the tile "Could not see" has no text of its own', () => {
  refused(changed('tiles.2.could_not_see', 'Something.'), 'tiles[2].could_not_see');
});

test('what stood there before is an id, and does not have to be on the map', () => {
  refused(changed('questions.0.earlier_answer.then', 'node_exporter'), 'questions[0].earlier_answer.then');
  assert.deepEqual(first(read(changed('questions.0.earlier_answer.then', 'process:gone\u202e')).questions).earlier?.then, { kind: 'process', name: 'goneU+202E', appKind: null });
  assert.equal(first(read(changed('questions.0.earlier_answer.then')).questions).earlier?.then, null);
});

test('the name of an unknown field is cut, and shows what nobody sees', () => {
  const long = { ...file('one-question'), ['x'.repeat(300)]: 1 };
  refused(long, `${'x'.repeat(60)}…`);
  refused({ ...file('one-question'), ['a\u202eb']: 1 }, 'aU+202Eb');
  refused({ ...file('one-question'), '': 1 }, '""');
});

test('an answer to known holes is for one container and its counts', () => {
  const { parts } = first(view('every-answer').questions);
  assert.equal(parts.length, 2);
  for (const part of parts) {
    assert.ok(asText(part.covers ?? '').startsWith(`the container ${part.name}, and the known holes with a fix in its image as counted`));
    assert.equal(part.until, 'We do not ask again, unless it gets more severe, or the critical holes with a fix reach 30, or the high ones with a fix reach 200, or the last critical hole is fixed and high ones are left.');
  }
});

test('an id is split at its first colon only', () => {
  const data = file('one-question');
  first(first(data.reach.groups).rows).leads_to = ['address:[fd00::7]:443', 'image:registry.example.org:5000/shop:1'];
  assert.deepEqual(first(read(data).rows).leadsTo.map(to => to.name), ['[fd00::7]:443', 'registry.example.org:5000/shop:1']);
});

test('a finding and its rows know each other', () => {
  const v = view('many-ports');
  const holes = v.rows.filter(row => row.holesFindings.length > 0).map(row => [row.what, asText(row.holesFindings[0]?.says[0] ?? '')]);
  assert.equal(holes.length, 5);
  assert.ok(holes.filter(([, says]) => says?.includes('proxy')).length === 3);
  const shop = view('every-answer').rows.find(row => row.what === 'shop');
  assert.ok(shop);
  assert.deepEqual(asking(new Map(), shop).length, 1);
});

test('"Answered" counts questions, like the file, and not the containers in them', () => {
  const v = view('every-answer');
  const [shop, worker] = first(v.questions).parts;
  const answered = tile(v, 'answered');
  assert.ok(shop && worker && answered.key === 'answered');
  const given = { says: 'intended', why: 'because' } as const;
  const one = new Map([[shop.key, given]]);
  const both = new Map([...one, [worker.key, given]]);
  assert.deepEqual([new Map(), one, both].map(answers => linesOf(answered, answers, v).length), [6, 7, 7]);
  assert.deepEqual([new Map(), one, both].map(answers => openQuestions(answers, v).length), [1, 1, 0]);
});

test('the first answer to one of several containers counts under "Answered", the last one ends the question', () => {
  const half = changed('questions.0.each.0.answer', { says: 'intended', at: '2030-03-05' }, 'every-answer');
  const { id } = first(half.questions);
  refused(half, 'tiles[3].leads_to');
  const answered = at(half.tiles, 3);
  Object.assign(answered, { count: 7, leads_to: [...answered.leads_to, id] });
  const v = read(half);
  assert.deepEqual([tile(v, 'open_questions').count, tile(v, 'answered').count], [1, 7]);
});

test('"not checked" is counted anew after an answer, like the number above it', () => {
  const v = view('docker-not-read');
  const [open, answered] = [tile(v, 'open_questions'), tile(v, 'answered')];
  const count = (answers: Parameters<typeof uncheckedOf>[1]): number[] => [open, answered].map(one => uncheckedOf(one, answers, v));
  assert.deepEqual(count(new Map()), [2, 1]);
  const given = { says: 'intended', why: 'because' } as const;
  assert.deepEqual(count(new Map(v.questions.flatMap(question => question.parts.map(part => [part.key, given])))), [0, 3]);
});

test('a file that contradicts itself is refused, with the field that is wrong', () => {
  // "Answered" names a finding without an answer, or misses one that has one.
  const data = file('one-question');
  const answered = at(data.tiles, 3);
  Object.assign(answered, { count: 5, leads_to: [...answered.leads_to, at(data.everything, 4).id] });
  refused(data, 'tiles[3].leads_to');
  Object.assign(answered, { count: 2, leads_to: answered.leads_to.slice(0, 2) });
  refused(data, 'tiles[3].leads_to');
  // An earlier answer alone is none.
  const earlier = file('one-question');
  Object.assign(at(earlier.tiles, 3), { count: 5, leads_to: [...at(earlier.tiles, 3).leads_to, first(earlier.questions).id] });
  refused(earlier, 'tiles[3].leads_to');
  // Something new that its tile does not name.
  refused(changed('everything.0.since', 'new'), 'everything[0].since');
  // A group that could not be read, and nothing that we could not see.
  const blind = changed('reach.groups.1.could_not_see', 'We could not look.');
  blind.could_not_see = [];
  Object.assign(at(blind.tiles, 2), { count: 0 });
  refused(blind, 'could_not_see');
});

test('known holes of a row that no finding names are read, unless the tile says that there are none', () => {
  const holes = { critical: 0, high: 1 };
  const row = first(read(changed('reach.groups.0.rows.0.known_holes', holes)).rows);
  assert.deepEqual([row.holes, row.holesFindings], [holes, []]);
  // Nobody has a finding about known holes, every image was checked, and still a row has some.
  const none = file('one-question');
  const about = at(none.tiles, 1);
  none.everything = none.everything.filter(found => !about.leads_to.includes(found.id));
  const answered = at(none.tiles, 3);
  answered.leads_to = answered.leads_to.filter(id => !about.leads_to.includes(id));
  Object.assign(answered, { count: answered.leads_to.length });
  Object.assign(at(none.tiles, 4), { new: 0, leads_to: at(none.tiles, 4).leads_to.filter(id => !about.leads_to.includes(id)) });
  Object.assign(about, { count: 0, leads_to: [], could_not_see: null });
  const rows = none.reach.groups.flatMap(group => group.rows);
  rows.filter(one => one.known_holes_not_checked !== null).forEach(one => Object.assign(one, { known_holes: { critical: 0, high: 0 }, known_holes_not_checked: null }));
  refused(none, 'reach.groups[0].rows[1].known_holes');
  // With a text at the tile, or a row that was not checked, the tile says a doubt beside its 0.
  about.could_not_see = 'We could not look into every image.';
  read(none);
  about.could_not_see = null;
  first(rows).known_holes_not_checked = 'We could not look.';
  assert.equal(read(none).isHolesUnsure, true);
  first(rows).known_holes_not_checked = null;
  rows.filter(one => one.known_holes !== null).forEach(one => Object.assign(one, { known_holes: { critical: 0, high: 0 } }));
  assert.equal(read(none).isHolesUnsure, false);
  // A container about which the row says nothing at all was not checked either.
  const container = none.reach.groups.flatMap(group => group.rows).find(one => one.id.startsWith('container:'));
  assert.ok(container);
  container.known_holes = null;
  assert.equal(read(none).isHolesUnsure, true);
});

test('Senn asks about known holes until there is an answer: so do the made-up files', () => {
  for (const name of names) {
    const v = view(name);
    assert.ok(aboutHoles(v).every(found => v.questions.includes(found) || found.parts.every(part => part.answer !== null)), name);
  }
});

test('the status of a row and the answer beside its holes are for its own containers only', () => {
  const v = view('every-answer');
  const [shop, worker] = first(v.questions).parts;
  const row = v.rows.find(one => one.what === 'shop');
  assert.ok(shop && worker && row);
  const one = (key: string): Map<string, { says: 'intended'; why: string }> => new Map([[key, { says: 'intended', why: 'because' }]]);
  assert.deepEqual(holesAnswers(one(shop.key), row), { says: ['intended'], count: 1, all: 1 });
  assert.deepEqual(holesAnswers(one(worker.key), row), { says: [], count: 0, all: 1 });
  // The same without numbers, where the row itself has to say it.
  const bare = { ...row, holes: null };
  assert.deepEqual(statusAnswers(one(shop.key), bare), { says: ['intended'], count: 1, all: 1 });
  assert.deepEqual(statusAnswers(one(worker.key), bare).count, 0);
});

test('a row says how many are answered as long as one of its findings has no answer', () => {
  const data = file('one-question');
  const last = at(data.everything, 4);
  last.rows = at(data.everything, 3).rows ?? [];
  const row = at(read(data).findings.get(last.id)?.places ?? [], 0).index;
  assert.deepEqual(statusAnswers(new Map(), at(read(data).rows, row)), { says: [], count: 1, all: 2 });
  last.answer = { says: 'not_true', at: '2030-03-05' };
  const answered = at(data.tiles, 3);
  Object.assign(answered, { count: 5, leads_to: [...answered.leads_to, last.id] });
  assert.deepEqual(statusAnswers(new Map(), at(read(data).rows, row)), { says: ['intended', 'not_true'], count: 2, all: 2 });
});

test('the status of a row waits for its known holes too, also when the finding about them does not ask', () => {
  const data = file('one-question');
  const [holes, other] = [first(data.everything), at(data.everything, 4)];
  const row = at(first(data.reach.groups).rows, 1);
  assert.ok(row.known_holes);
  first(holes.each ?? []).answer = null;
  Object.assign(other, { rows: [row.id], answer: { says: 'intended', at: '2030-03-05' } });
  const answered = at(data.tiles, 3);
  answered.leads_to = answered.leads_to.map(id => id === holes.id ? other.id : id);
  assert.deepEqual(statusAnswers(new Map(), at(read(data).rows, 1)), { says: [], count: 1, all: 2 });
});

test('the answer of a row is its own only when no finding about it has the same one', () => {
  const data = file('one-question');
  const found = at(data.everything, 3);
  const id = first(found.rows ?? []);
  const row = data.reach.groups.flatMap(group => group.rows).find(one => one.id === id);
  assert.ok(row && found.answer);
  const own = (): string | null => {
    const shown = read(data).rows.find(one => one.id === id);
    assert.ok(shown);
    return ownAnswer(shown)?.says ?? null;
  };
  // The row may leave out what the answer is for. The finding has it.
  row.answer = { says: found.answer.says, why: found.answer.why ?? null, at: found.answer.at };
  assert.equal(own(), null);
  for (const other of [{ says: 'not_true' as const }, { why: 'something else' }, { at: '2030-01-01' }, { covers: 'something else' }, { until: 'Something else.' }]) {
    row.answer = { ...found.answer, ...other };
    assert.equal(own(), row.answer.says, JSON.stringify(other));
  }
});

test('a list says once what stands word for word in all of its findings, and nothing else', () => {
  const v = view('one-question');
  const lines = aboutHoles(v);
  const shared = sharedBy(lines);
  assert.ok(shared && shared.says.length > 0);
  for (const sentence of [...shared.says, shared.todo]) {
    assert.ok(lines.every(found => found.says.slice(1).some(one => isSameText(one, sentence)) || isSameText(found.todo, sentence)));
  }
  assert.equal(sharedBy([]), null);
  assert.equal(sharedBy(lines.slice(0, 1)), null);
  // One finding without a sentence, or with another thing to do, and it stands at each of the others again.
  const [one, two] = lines;
  assert.ok(one && two);
  assert.equal(sharedBy([one, { ...two, says: ['Another.'], todo: 'Another.' }]), null);
  const like = (todo: string | null, ...says: Finding['says']): Finding => ({ ...one, says, todo });
  // Two of three are not all, wherever the third one stands.
  const [a, b, c] = [like('Do it.', 'One.', 'Shared.'), like('Do it.', 'Two.', 'Shared.'), like('Do that.', 'Three.', 'Another.')];
  for (const three of [[a, b, c], [a, c, b], [c, a, b]]) {
    assert.equal(sharedBy(three), null);
  }
  assert.deepEqual(sharedBy([a, b]), { says: ['Shared.'], todo: 'Do it.' });
  // What is a heading in one of them is no shared sentence.
  const [plain, titled] = [like(null, 'One.', 'Two.'), like(null, 'Two.', 'Three.')];
  assert.deepEqual([sharedBy([plain, titled]), sharedBy([titled, plain])], [null, null]);
  // The heading is never moved, also when it is the same.
  assert.deepEqual(sharedBy([{ ...one, says: ['The same.'], todo: 'Do it.' }, { ...two, says: ['The same.'], todo: 'Do it.' }]), { says: [], todo: 'Do it.' });
});

test('what "new" and "gone" are measured from has to be there, and without it nothing is new', () => {
  refused(changed('visit.compared_with'), 'visit.compared_with');
  refused(changed('visit.compared_with', { kind: 'note', at: '2030-03-05' }), 'visit.compared_with.kind');
  refused(changed('visit.compared_with', { kind: 'visit' }), 'visit.compared_with.at');
  const nothing = changed('visit.compared_with', null);
  refused(nothing, 'tiles[4].new');
  Object.assign(at(nothing.tiles, 4), { new: null, gone: null, without_question: null, leads_to: [] });
  refused(nothing, 'everything[2].since');
  assert.equal(view('strange-names').compared, null);
  assert.equal(read(changed('visit.compared_with', { kind: 'visit', at: '2030-03-01' })).compared?.kind, 'visit');
});

test('a name of nothing but blanks is shown as its codes, and hides no file', () => {
  const place = 'reach.groups.0.rows.0';
  for (const [name, shown] of [[' ', 'U+0020'], ['\u00a0', 'U+00A0'], ['\u3000', 'U+3000'], ['  ', 'U+0020U+0020'], ['\t', 'U+0009']] as const) {
    assert.equal(first(first(read(changed(`${place}.leads_to`, [`process:${name}`])).rows).leadsTo).name, shown);
    assert.equal(first(read(changed(`${place}.what`, name)).rows).what, shown);
    assert.equal(read(changed('server', name)).server, shown);
    assert.equal(first(read(changed('questions.0.earlier_answer.then', `process:${name}`)).questions).earlier?.then?.name, shown);
    assert.equal(first(first(read(changed('questions.0.each.0.name', name, 'every-answer')).questions).parts).name, shown);
  }
  refused(changed('questions.0.each.0.name', '', 'every-answer'), 'questions[0].each[0].name');
});

test('an answer from the file keeps its own words, and the newer ones do not take their place', () => {
  const place = 'everything.3';
  const data = changed(`${place}.covers`, 'something newer');
  at(data.everything, 3).until = 'Something newer.';
  const part = first(at([...read(data).findings.values()], 4).parts);
  assert.deepEqual([part.covers, part.answer?.covers], ['something newer', 'the port and the address']);
  assert.deepEqual([part.until, part.answer?.until], ['Something newer.', 'We do not ask again, unless we see which program listens there, or another account opens it, or the device it may belong to is not up any more.']);
});

test('a row with several containers says an answer beside its holes only when each of them has one', () => {
  const data = file('one-question');
  const proxy = first(data.everything);
  const row = at(first(data.reach.groups).rows, 1);
  row.leads_to = ['container:proxy', 'container:other'];
  const v = read(data);
  assert.deepEqual(holesAnswers(new Map(), at(v.rows, 1)), { says: ['intended'], count: 1, all: 1 });
  // The answer to the holes stands beside them, and not a second time at the end of the row.
  assert.deepEqual(statusAnswers(new Map(), at(v.rows, 1)), { says: [], count: 0, all: 0 });
  first(proxy.each ?? []).rows = [row.id];
  proxy.each?.push({ id: 'other', name: 'other', rows: [row.id] });
  assert.deepEqual(holesAnswers(new Map(), at(read(data).rows, 1)), { says: [], count: 1, all: 2 });
});

test('every finding about an image has its containers in each, as Senn writes it', () => {
  for (const name of names) {
    for (const found of aboutHoles(view(name))) {
      assert.ok(found.parts.every(part => part.name !== null), name);
    }
  }
});

test('the full file of the tests has every field of the format', () => {
  const fields = new Set([...text('src/format.ts').matchAll(/^ {2}(\w+)\??:/gm)].map(match => at(match, 1)));
  const has = new Set<string>();
  const walk = (value: unknown): void => {
    if (typeof value === 'object' && value !== null) {
      Object.entries(value).forEach(([key, one]: [string, unknown]) => {
        if (!Array.isArray(value)) {
          has.add(key);
        }
        walk(one);
      });
    }
  };
  walk(full());
  assert.ok(fields.size > 50);
  // How a name and a sentence that could not be split are written.
  assert.deepEqual([...has].sort(), [...fields, 'unsplit'].sort());
  read(full());
});

// Every sign on its own, because a rule that knows fewer of them would not be noticed.
const unseen = [0x09, 0x0a, 0x0d, 0x7f, 0x85, 0xa0, 0xad, 0x34f, 0x61c, 0x115f, 0x1160, 0x17b4, 0x180e, 0x2000, 0x200b, 0x200c, 0x200d, 0x200e, 0x200f,
  0x2028, 0x2029, 0x202a, 0x202e, 0x202f, 0x205f, 0x2060, 0x2064, 0x2066, 0x2069, 0x2800, 0x3000, 0x3164, 0xfe0f, 0xfeff, 0xffa0, 0xe0001, 0xe0041, 0xe0100];

test('a sign that nobody sees is shown as its code, in every name and sentence', () => {
  for (const sign of unseen) {
    const shown = `aU+${sign.toString(16).toUpperCase().padStart(4, '0')}b`;
    assert.equal(first(read(changed('reach.groups.0.rows.0.what', `a${String.fromCodePoint(sign)}b`)).rows).what, shown);
  }
  for (const [name, shown] of [['a ', 'aU+0020'], ['a  b', 'a U+0020b'], ['a b', 'a b'], ['Zürich 雪', 'Zürich 雪']]) {
    assert.equal(first(read(changed('reach.groups.0.rows.0.what', name)).rows).what, shown);
  }
  // Every text of the file, but for the ids, which only join things, and what a person wrote.
  const poison = (value: unknown, key = ''): unknown => {
    if (typeof value === 'string') {
      return ['id', 'format', 'at', 'key', 'kind', 'group', 'severity', 'since', 'why', 'protocol', 'decides', 'answers', 'item'].includes(key) || (key === 'says' && /^\w+$/.test(value)) ? value : `${value}\u202e`;
    }
    if (Array.isArray(value)) {
      return value.map(one => poison(one, ['rows', 'leads_to'].includes(key) && typeof one === 'string' ? 'id' : key));
    }
    return typeof value === 'object' && value !== null ? Object.fromEntries(Object.entries(value).map(([name, one]) => [name, poison(one, name)])) : value;
  };
  const seen = new Set<unknown>();
  const texts = (value: unknown, key = ''): string[] => {
    if (typeof value === 'string') {
      return key === 'id' ? [] : [value];
    }
    if (typeof value !== 'object' || value === null || seen.has(value)) {
      return [];
    }
    seen.add(value);
    return (value instanceof Map ? [...value.values()].map((one): [string, unknown] => ['', one]) : Object.entries(value)).flatMap(([name, one]) => texts(one, name === 'rows' ? 'id' : name));
  };
  for (const name of names) {
    const all = [...texts(read(poison(file(name)))), ...read(poison(file(name))).rows.flatMap(row => texts(row))];
    assert.ok(all.filter(one => one.includes('U+202E')).length > (name === 'nearly-nothing' ? 20 : 40), name);
    assert.deepEqual(all.filter(one => one.includes('\u202e')), []);
  }
});

test('what a person wrote stays as it was typed, but for signs that could deceive', () => {
  for (const typed of ['one\ntwo', 'one\r\ntwo', '❤️', '👨‍👩‍👧', '👍🏽', '🏴\u{e0067}\u{e0062}\u{e0073}\u{e0063}\u{e0074}\u{e007f}', 'می‌خواهم', 'क्‍ष', 'a  b']) {
    assert.equal(ownWords(typed), typed);
    assert.equal(first(read(changed('questions.0.earlier_answer.why', typed)).questions).earlier?.why, typed);
  }
  assert.equal(ownWords('a\u202eb\u200bc\u3164d\u{e0041}'), 'aU+202EbU+200BcU+3164dU+E0041');
});

test('no reason to tap holds a name from the machine', () => {
  for (const name of names) {
    const v = view(name);
    const machine = [v.server, ...v.rows.flatMap(row => [row.what, ...row.leadsTo.map(to => to.name)])];
    for (const reason of v.questions.flatMap(question => strings(question.reasons))) {
      assert.ok(!machine.some(one => reason.split(/[^\w-]+/).includes(one) || (one.includes(' ') && reason.includes(one))), reason);
    }
  }
});

test('a file that is too big is refused, whatever makes it big', () => {
  const tooBig = (data: unknown): void => assert.throws(() => read(data), (error: unknown) => error instanceof Unreadable && error.problem.why === 'size');
  // Few characters, but many small texts.
  tooBig(changed('reach.below', Array<string>(limits.values).fill('a')));
  tooBig(changed('questions.0.says.0', 'a'.repeat(limits.characters)));
  // Each of these signs is shown as its code, with six letters.
  tooBig(changed('questions.0.says.0', '\u202e'.repeat(limits.characters / 5)));
});

test('a file just under a limit is read, and one just over it is refused', () => {
  const size = (data: unknown): { characters: number; values: number } => {
    let values = 0;
    const json = JSON.stringify(data, (_, one: unknown) => (values++, one));
    // A name in a sentence is one value, and not two.
    return { characters: json.length, values: values - (json.match(/\{"(name|unsplit)":"[^"]*"\}/g)?.length ?? 0) };
  };
  const isRead = (data: unknown): boolean => {
    try {
      read(data);
      return true;
    } catch (error) {
      assert.ok(error instanceof Unreadable && error.problem.why === 'size', String(error));
      return false;
    }
  };
  const now = size(changed('reach.below', ['']));
  const letters = (left: number): SennFile => changed('reach.below', ['a'.repeat(limits.characters - now.characters + left)]);
  assert.equal(size(letters(0)).characters, limits.characters);
  assert.deepEqual([isRead(letters(0)), isRead(letters(1))], [true, false]);
  const many = (left: number): SennFile => changed('reach.below', Array<string>(limits.values - now.values + 1 + left).fill('a'));
  assert.equal(size(many(0)).values, limits.values);
  assert.deepEqual([isRead(many(0)), isRead(many(1))], [true, false]);
});

test('a file with 400 findings and 200 rows is read, and there is room for three times as much', () => {
  const { findings, rows } = read(large(400, 200));
  assert.deepEqual([findings.size, rows.length], [400, 200]);
  assert.equal(read(large(1200, 600)).findings.size, 1200);
});

test('format, rule 22: a tile without a number has nothing behind it, and says why', () => {
  const tiles = (place: number, fields: object): SennFile => {
    const data = file('nearly-nothing');
    Object.assign(at(data.tiles, place), fields);
    return data;
  };
  const v = view('nearly-nothing');
  assert.deepEqual(v.tiles.map(one => one.key === 'since_last_visit' ? [one.new, one.gone, one.withoutQuestion] : one.count), [null, null, 5, 0, [null, null, null]]);
  for (const [place, field] of [[0, 'open_questions'], [1, 'known_holes']] as const) {
    refused(tiles(place, { could_not_see: null }), `tiles[${place}].could_not_see`);
    assert.equal(at(v.tiles, place).key, field);
  }
  const held = file('one-question');
  Object.assign(at(held.tiles, 1), { count: null, not_checked: at(held.tiles, 1).not_checked, could_not_see: 'We could not look.' });
  refused(held, 'tiles[1].leads_to');
  // Both are counted, or none is.
  const quiet = (fields: object): SennFile => {
    const data = file('quiet-week');
    Object.assign(at(data.tiles, 4), fields);
    return data;
  };
  refused(quiet({ new: null, could_not_see: 'We could not compare.' }), 'tiles[4].new');
  refused(quiet({ gone: null, could_not_see: 'We could not compare.' }), 'tiles[4].gone');
  refused(quiet({ new: null, gone: null }), 'tiles[4].could_not_see');
  read(quiet({ new: null, gone: null, could_not_see: 'We could not compare the findings.' }));
  // What we could not see is a list of the file, and always has a number.
  refused(tiles(2, { count: null }), 'tiles[2].count');
  refused(tiles(1, { count: undefined }), 'tiles[1].count');
});

test('format, rule 23: what is new without a question is counted by its tile, and names rows on the map', () => {
  const quiet = (fields: object, list?: unknown): SennFile => {
    const data = file('quiet-week');
    Object.assign(at(data.tiles, 4), fields);
    return Object.assign(data, list === undefined ? {} : { changed_without_question: list });
  };
  const v = view('quiet-week');
  assert.deepEqual(v.changed.map(one => [said(one.says), one.places.map(place => place.what)]), [['New: site photos.example.org. It can be reached from anywhere, as far as we can see.', ['photos.example.org']]]);
  assert.deepEqual(v.rows.filter(row => row.changed.length > 0).map(row => row.what), ['photos.example.org']);
  for (const wrong of [0, 2, '1', undefined, -1]) {
    refused(quiet({ without_question: wrong }), 'tiles[4].without_question');
  }
  refused(changed('changed_without_question', undefined, 'quiet-week'), 'changed_without_question');
  for (const [entry, field] of [
    [{ says: 'New.' }, '.rows'], [{ rows: [] }, '.says'], [{ says: '', rows: [] }, '.says'], [{ says: 'New.', rows: [], id: 'x' }, '.id'], ['New.', ''],
    [{ says: 'New.', rows: ['site:none'] }, '.rows[0]'], [{ says: 'New.', rows: ['container:shop', 'container:shop'] }, '.rows[1]'],
  ] as const) {
    refused(quiet({}, [entry]), `changed_without_question[0]${field}`);
  }
  // One that is no row of the map is still said.
  assert.deepEqual(first(read(quiet({}, [{ says: 'A program with the name of a tunnel.', rows: [] }])).changed).places, []);
  // The ports can be unknown alone. Then nothing is in the list, and the tile says why.
  refused(quiet({ without_question: null, could_not_see: 'The list is from an older Senn.' }), 'tiles[4].without_question');
  refused(quiet({ without_question: null }, []), 'tiles[4].could_not_see');
  const alone = tile(read(quiet({ without_question: null, could_not_see: 'The list is from an older Senn.' }, [])), 'since_last_visit');
  assert.ok(alone.key === 'since_last_visit');
  assert.deepEqual([alone.new, alone.gone, alone.withoutQuestion], [0, 0, null]);
  read(quiet({ could_not_see: 'We could compare only some of them.' }));
  // And the other way round: the findings are unknown, and the ports are counted.
  refused(quiet({ new: null, gone: null }), 'tiles[4].could_not_see');
  const ports = tile(read(quiet({ new: null, gone: null, could_not_see: 'We could not compare the findings.' })), 'since_last_visit');
  assert.ok(ports.key === 'since_last_visit');
  assert.deepEqual([ports.new, ports.gone, ports.withoutQuestion], [null, null, 1]);
});

test('format, rule 24: with nothing earlier to compare with, nothing is counted, and the tile does not have to say why', () => {
  const visit = (fields: object, data = file('first-visit')): SennFile => {
    Object.assign(at(data.tiles, 4), fields);
    return data;
  };
  assert.equal(at(file('first-visit').tiles, 4).could_not_see, null);
  read(visit({ could_not_see: 'There is no earlier weekly note to count from.' }));
  for (const name of ['new', 'gone', 'without_question']) {
    refused(visit({ [name]: 0 }), `tiles[4].${name}`);
  }
  refused(visit({ leads_to: [first(file('first-visit').questions).id] }), 'tiles[4].leads_to[0]');
  refused(Object.assign(file('first-visit'), { changed_without_question: [{ says: 'New.', rows: [] }] }), 'changed_without_question');
});

test('what Senn itself writes is read, with all of its findings and rows', () => {
  for (const name of sennNames) {
    const data = senn(name);
    const v = read(data);
    assert.equal(v.findings.size, data.questions.length + data.everything.length, name);
    assert.equal(v.rows.length, data.reach.groups.flatMap(group => group.rows).length, name);
  }
});

test('three cards stand first, and one hidden card is shown instead of a line', () => {
  for (const [count, open, shown, hidden] of [
    [3, false, 3, 0], [4, false, 4, 0], [5, false, 3, 2], [9, false, 3, 6],
    [3, true, 3, 0], [4, true, 4, 0], [5, true, 5, 0], [9, true, 9, 0],
  ] as const) {
    assert.equal(shownCount(count, open), shown, `${count} ${open}`);
    assert.equal(hiddenCount(count, open), hidden, `${count} ${open}`);
  }
});
