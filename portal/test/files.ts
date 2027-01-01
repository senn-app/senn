// The made-up files, for the tests.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Answer, Change, EarlierAnswer, Finding, Group, Later, NamedPart, Row, SennFile, Sentence, Tile } from '../src/format.ts';
import { isMarked } from '../src/phrases.ts';
import { read } from '../src/read.ts';
import type { View } from '../src/read.ts';
import type { Sentence as Shown } from '../src/sentence.ts';
import { visibleName } from '../src/signs.ts';
import { words } from '../src/words.ts';

export const portal = join(import.meta.dirname, '..');
export const text = (name: string): string => readFileSync(join(portal, name), 'utf8');
export const names = ['one-question', 'quiet-week', 'docker-not-read', 'every-answer', 'many-ports', 'first-visit', 'doubtful-targets', 'strange-names', 'own-server', 'large-server', 'nearly-nothing', 'many-questions'];
// These are only for the tests, and not in the page that build.ts makes.
const onlyHere = ['strange-names', 'own-server', 'large-server', 'nearly-nothing', 'many-questions'];
const folder = (name: string): string => onlyHere.includes(name) ? 'test/data' : 'data';

// These files are right, and the tests read each of them. So a test may take one for what it should be.
export const file = (name: string): SennFile => JSON.parse(text(`${folder(name)}/${name}.json`)) as SennFile;
export const view = (name: string): View => read(file(name));
export const strange: Record<string, SennFile> = Object.fromEntries(onlyHere.map(name => [name, file(name)]));

// What Senn itself writes for three made-up servers. Its own tests hold it to these bytes, and they are changed only there. So a test
// here may look at what a file means, and never at the words of a sentence. Only the tests read them: the build needs nothing
// from outside of this folder but the packages.
export const sennNames = ['second-visit', 'nearly-nothing-read', 'names-that-break-out'] as const;
export const senn = (name: typeof sennNames[number]): SennFile => JSON.parse(text(`../tests/Checkup.Tests/Fixtures/view/${name}.json`)) as SennFile;

// A sentence as a test finds it in the text of the page. A name that looks like a sentence, or like words of the page, is marked there.
export const said = (sentence: Sentence | Shown | null | undefined): string => {
  const parts = typeof sentence === 'string' ? [sentence] : Array.isArray(sentence) ? sentence as readonly (string | object)[] : sentence ? [sentence as object] : [];
  return parts.map(part => {
    if (typeof part === 'string') {
      return part;
    }
    // In the file the kind is the key. What read.ts gives has it in a field.
    const [kind, text] = 'kind' in part ? Object.values(part) as [string, string] : Object.entries(part)[0] as [string, string];
    const name = visibleName(text);
    return kind === 'unsplit' ? `${words.unsplit} ${text}` : isMarked(name) ? `${words.theName} “${name}”` : name;
  }).join('');
};

export const at = <T>(list: readonly T[], index: number): T => {
  const one = list[index];
  assert.ok(one !== undefined, `there is no number ${index}`);
  return one;
};
export const first = <T>(list: readonly T[]): T => at(list, 0);

export const strings = (value: unknown): string[] => {
  if (typeof value === 'string') {
    return [value];
  }
  return typeof value === 'object' && value !== null ? Object.values(value).flatMap(strings) : [];
};

// Takes a right file, puts a value at a place in it, such as "tiles.0.count", or takes out what is there when there is no value.
export const changed = (place: string, value?: unknown, name = 'one-question'): SennFile => {
  const data = file(name);
  const keys = place.split('.');
  const last = keys.pop() ?? '';
  const inside = (outer: object, key: string): object => {
    const found: unknown = Object.entries(outer).find(([one]) => one === key)?.[1];
    assert.ok(typeof found === 'object' && found !== null, place);
    return found;
  };
  const holder = keys.reduce(inside, data);
  if (value === undefined) {
    assert.ok(Reflect.deleteProperty(holder, last), place);
  } else {
    Object.assign(holder, { [last]: value });
  }
  return data;
};

// A file for a server with very much on it, made here and not stored in data/. Each finding and each row is as long as one
// that Senn would write. Half of the findings are questions, and every tenth finding names three containers.
export const large = (findings: number, rows: number): SennFile => {
  const data = file('many-ports');
  const model = first(data.questions);
  const port = (i: number): string => `listener:tcp/0.0.0.0/${1000 + i}`;
  const container = (i: number): string => `container:service-number-${i}`;
  const inside = Math.floor(rows / 2);
  const all = Array.from({ length: findings }, (_, i): Finding => {
    const about = { covers: model.covers ?? null, until: model.until ?? null };
    const name = `service-number-${i % rows}`;
    const found: Finding = {
      ...structuredClone(model),
      id: i.toString(16).padStart(16, '0'),
      says: [`${name} listens on port ${1000 + i} (tcp) on every network of this server.`, ...model.says.slice(1)],
      rows: [i % rows < inside ? port(i % rows) : container(i % rows)],
      ...about,
      since: null,
    };
    if (i % 10 === 0) {
      const rows = found.rows ?? [];
      delete found.rows;
      delete found.covers;
      delete found.until;
      delete found.later;
      found.earlier_answer = null;
      found.each = [0, 1, 2].map(n => ({ id: `${i}-${n}`, name: `${name}-${n}`, rows, ...about, answer: null }));
    }
    return found;
  });
  const half = Math.floor(findings / 2);
  data.questions = all.slice(0, half);
  data.everything = all.slice(half).map(({ reasons: _, earlier_answer: __, ...found }) => found);
  const rowOf = (i: number, id: string, what: string): Row => ({
    id, title: 0, what, port: id.startsWith('listener') ? { number: 1000 + i, protocol: 'tcp' } : null, address: 'all addresses', leads_to: id.startsWith('listener') ? [container(i)] : [], rests_on: [`Docker publishes port ${1000 + i} on every address.`],
    not_read: [], known_holes: { critical: i, high: 2 * i }, known_holes_not_checked: null, answer: null,
  });
  for (const group of data.reach.groups) {
    group.rows = group.key === 'anywhere' ? Array.from({ length: inside }, (_, i) => rowOf(i, port(i), `port ${1000 + i} (tcp)`))
      : group.key === 'containers' ? Array.from({ length: rows - inside }, (_, i) => rowOf(inside + i, container(inside + i), `service-number-${inside + i}`))
      : [];
  }
  const ids = (list: readonly Finding[]): string[] => list.map(found => found.id);
  data.could_not_see = [];
  data.changed_without_question = [];
  data.tiles = [
    { key: 'open_questions', count: half, leads_to: ids(data.questions), not_checked: 0, could_not_see: null },
    { key: 'known_holes', count: findings - half, leads_to: ids(data.everything), not_checked: 0, could_not_see: null },
    { key: 'could_not_see', count: 0, leads_to: [], not_checked: 0, could_not_see: null },
    { key: 'answered', count: 0, leads_to: [], not_checked: 0, could_not_see: null },
    { key: 'since_last_visit', new: 0, gone: 0, without_question: 0, leads_to: [], not_checked: 0, could_not_see: null },
  ];
  return data;
};

// Names as long as real containers have them. Each row has known holes, asks three things, and stands at a door. Every name is there twice: a
// port leads to it, and in the group "Not known" it is the row itself. The last one is short.
export const longNames = ['photos_machine_learning', 'example-log-collector', 'web/kubernetes-dashboard-metrics-scraper', 'mail'] as const;
export const withLongNames = (): SennFile => {
  const count = longNames.length;
  const data = JSON.parse(JSON.stringify(large(12 * count, 2 * count)).replaceAll(/service-number-(\d+)/g, (_, i: string) =>
    Number(i) < count ? at(longNames, Number(i)) : `${at(longNames, Number(i) - count)}.2`)) as SennFile;
  const rowsOf = (key: Group['key']): Group => {
    const found = data.reach.groups.find(group => group.key === key);
    assert.ok(found);
    return found;
  };
  rowsOf('unknown').rows = rowsOf('containers').rows;
  rowsOf('containers').rows = [];
  data.reach.groups.flatMap(group => group.rows).forEach(row => { row.known_holes = { critical: 2, high: 13 }; });
  return data;
};

// A server on which somebody looked into every image, and in none of them into all of it. "app" has holes, and in "photos" was
// nothing. Two sites lead to them, so four rows have the sentence.
export const inPart = (tileSays: Sentence | null = 'In no image did we look into Java archives, so there may be more.'): { data: SennFile; photos: Row[]; app: Row[] } => {
  const data = file('doubtful-targets');
  const of = (id: string): Row[] => data.reach.groups.flatMap(group => group.rows).filter(row => [row.id, ...row.leads_to].includes(id));
  const [photos, app] = [of('container:photos'), of('container:app')];
  photos.forEach(row => { row.known_holes = { critical: 0, high: 0 }; });
  app.forEach(row => { row.known_holes = { critical: 0, high: 2 }; });
  [...photos, ...app].forEach(row => { row.known_holes_not_checked = 'There may be more: we did not look into Java archives.'; });
  data.tiles.forEach(tile => { tile.could_not_see = tile.key === 'known_holes' ? tileSays : tile.could_not_see; });
  return { data, photos, app };
};

// Every field that a part of the format has, and something in each of them. A field that is new in format.ts and missing
// here does not pass the check of the types.
type Full<T> = [Sentence] extends [T] ? T : T extends readonly (infer One)[] ? Full<One>[] : T extends object ? { [Field in keyof T]-?: Full<NonNullable<T[Field]>> } : T;

// A file with something in every field, and each text in it only once. So a test can look whether all of it is on the page.
// The first question has no `each`, the second has two containers, and `everything` has one of each kind with answers.
export const full = (): SennFile => {
  let n = 0;
  const some = (what: string): string => `${what} number ${++n}.`;
  const day = (): string => `2030-0${1 + n % 9}-${10 + n++ % 18}`;
  // With a name in it, it comes in parts.
  const named = (what: string): Sentence => [`${what} `, { name: `name-${++n}` }, ` number ${++n}.`];
  const answer = (): Full<Answer> => ({ says: 'not_intended', why: some('why'), at: day(), covers: named('covers'), until: named('until') });
  const earlier = (): Full<EarlierAnswer> => ({ ...answer(), says: 'intended', changed: named('changed'), then: `image:${some('then')}` });
  const same = (group: 'anywhere' | 'containers') => ({
    id: some('id'),
    rule: some('rule'),
    kind: 'out_of_date' as const,
    decides: 'crew' as const,
    item: some('item'),
    says: [named('heading'), some('second'), named('third')],
    why_here: { unsplit: some('why here') },
    severity: 'high' as const,
    reach: { group, rests_on: [named('rests on'), some('rests on')], not_read: [named('not read'), some('not read')] },
    what_to_do: named('to do'),
    not_checked: named('not checked'),
    since: 'new' as const,
    reasons: { intended: [some('reason')], not_intended: [some('reason')] },
    earlier_answer: earlier(),
  });
  const later = (): Full<Later> => {
    const given = answer();
    return { at: given.at, answer: given };
  };
  const alone = (row: string): Full<Omit<Finding, 'each'>> => ({ ...same('anywhere'), rows: [row], covers: named('covers now'), until: named('until now'), answer: answer(), later: later() });
  const part = (row: string): Full<NamedPart> => ({ id: some('id'), name: some('container'), rows: [row], covers: named('covers now'), until: named('until now'), answer: answer(), later: later() });
  const several = (rows: [string, string]): Full<Omit<Finding, 'rows' | 'covers' | 'until' | 'answer' | 'later'>> => ({ ...same('containers'), each: [part(rows[0]), part(rows[1])] });
  type Loose = 'known_holes_not_checked' | 'known_holes' | 'port';
  const row = (id: string, what: string, port: Row['port'] = null, title = 0): Full<Omit<Row, Loose>> & Pick<Row, Loose> => ({
    id, title, what, port, address: named('address'), leads_to: [`process:${some('program')}`], about_targets: [named('about target'), named('about another')], rests_on: [named('rests on')], not_read: [named('row not read')],
    known_holes: null, known_holes_not_checked: named('holes not checked'), answer: answer(),
  });

  const open: Finding = alone('listener:1');
  Object.assign(open, { answer: null, later: null });
  const half: Finding = several(['container:1', 'container:2']);
  Object.assign(at(half.each ?? [], 1), { answer: null, later: null });
  const questions = [open, half];
  const everything: Finding[] = [alone('listener:2'), several(['container:3', 'container:4'])];
  // One of them has no answer, and its name has to be there too.
  Object.assign(at(at(everything, 1).each ?? [], 1), { answer: null, later: null });
  const all = [...questions, ...everything];
  const ids = (list: Finding[]): string[] => list.map(found => found.id);
  const group = (key: Group['key'], rows: Row[], titles = [named('title')]): Full<Omit<Group, 'rows'>> & Pick<Group, 'rows'> =>
    ({ key, titles, could_not_see: named('group could not see'), not_read: [named('group not read')], rows });
  const holes = { ...row('listener:2', 'port 4002 (tcp)', { number: 4002, protocol: 'tcp' }), known_holes: { critical: 77, high: 88 } };
  const changed: Full<Change>[] = [{ says: named('without a question'), rows: ['listener:2'] }];
  const tiles: Full<Tile>[] = [
    { key: 'open_questions', count: 2, leads_to: ids(questions), not_checked: 2, could_not_see: named('tile could not see') },
    { key: 'known_holes', count: 4, leads_to: ids(all), not_checked: 4, could_not_see: named('tile could not see') },
    { key: 'answered', count: 3, leads_to: ids([half, ...everything]), not_checked: 3, could_not_see: named('tile could not see') },
    { key: 'since_last_visit', new: 4, gone: 0, without_question: 1, leads_to: ids(all), not_checked: 4, could_not_see: named('tile could not see') },
  ];
  return {
    format: 'senn.view/v0-draft',
    server: some('server'),
    visit: { at: day(), sentence: named('sentence'), partly: named('partly'), compared_with: { kind: 'visit', at: day() } },
    answers: ['intended', 'not_intended'],
    left_out: 99,
    questions,
    everything,
    changed_without_question: changed,
    tiles: [...tiles, { key: 'could_not_see', count: 4, leads_to: [], not_checked: 0, could_not_see: null }],
    reach: {
      groups: [
        group('anywhere', [row('listener:1', 'port 4001 (udp)', { number: 4001, protocol: 'udp' }), holes]),
        group('unknown', []),
        group('private', []),
        group('containers', ['1', '2', '3', '4'].map((name, i) => row(`container:${name}`, some('box'), null, i < 2 ? 0 : 1)), [named('title'), named('title')]),
        group('server', []),
      ],
      below: [named('below')],
    },
    could_not_see: [named('could not see'), some('could not see')],
    seen_in_part: [named('seen in part'), some('seen in part')],
  };
};
