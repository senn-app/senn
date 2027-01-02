// Turns the data file into what the page works with. Only this file and format.ts know the format.
// It checks the file and joins ids to what they stand for. It does not sort or judge anything, and it counts only to refuse.
// Every text it gives can be shown as it is: a sign that nobody sees is its code already. Only an id is as the file has it.
import * as format from './format.ts';
import { hasShortened, isShortOf, nameInId, namedIn, namesFor, wholeNames } from './ids.ts';
import type { Named } from './ids.ts';
import { isSameText } from './sentence.ts';
import type { Piece, Sentence } from './sentence.ts';
import { ownWords, short, visible, visibleName } from './signs.ts';

export type { Decider, FindingKind, GroupKey, KnownHoles, Says, Severity, Since, TileKey } from './format.ts';

export interface View {
  server: string;
  at: Day;
  sentence: Sentence;
  // That we saw some of it only in part, in Senn's words.
  partly: Sentence | null;
  // What "new" and "gone" are measured from. null means: there is nothing earlier, or it cannot be read.
  compared: { kind: format.ComparedKind; at: Day } | null;
  questions: Finding[];
  findings: Map<string, Finding>;
  // What stands under "Worth doing": Senn's crew may do it, and a finding that no tile names and that has something to do;
  // neither is gone or answered. Worst rating first, items of several findings together by their worst, file order for ties.
  worth: Finding[];
  // The rest that stand behind no tile, in the order of the file: no tile names them, or only the one for answers did, and the
  // answer was taken back after the visit.
  unnamed: Finding[];
  // Ports and sites that raise no question, and are new or have another program behind them.
  changed: Changed[];
  // The answers that this Senn takes.
  answers: format.Says[];
  leftOut: number;
  tiles: Tile[];
  groups: Group[];
  rows: Row[];
  // Whether a row says that nobody looked for known holes in it, though a look was due, or has a container and says nothing.
  isHolesUnsure: boolean;
  // Whether the same was not looked into in every image, and the tile for known holes says so. Then the rows do not say it before a tap.
  isHolesDoubtShared: boolean;
  couldNotSee: Sentence[];
  seenInPart: Sentence[];
  below: Sentence[];
}

export interface Day {
  year: number;
  month: number;
  day: number;
  time: string | null;
}

export interface Answer {
  says: format.Says;
  why: string | null;
  at: Day;
  covers: Sentence | null;
  until: Sentence | null;
}

// What the owner did after the visit. An answer that is null was taken back.
export interface Later {
  at: Day;
  answer: Answer | null;
}

export interface EarlierAnswer extends Answer {
  changed: Sentence;
  // What stood there before.
  then: Named & { kind: string } | null;
}

// What gets one answer: the finding itself, or each of the containers that its line names.
export interface Part {
  // Its place in the file. An id is not enough: two lines can name the same container.
  key: string;
  id: string;
  shownId: string;
  // Only a container in `each` has a name of its own.
  name: string | null;
  appKind: Named['appKind'];
  rows: string[];
  // What an answer that comes now would be for. What a given one was for stands in the answer.
  covers: Sentence | null;
  until: Sentence | null;
  answer: Answer | null;
  later: Later | null;
}

export interface Finding {
  // Its place in the file.
  key: string;
  id: string;
  // The id as it can be shown.
  shownId: string;
  rule: string;
  kind: format.FindingKind;
  decides: format.Decider;
  // The same for all that are one item in the note.
  item: string | null;
  says: Sentences;
  whyHere: Sentence | null;
  severity: format.Severity | null;
  reach: { group: format.GroupKey; restsOn: Sentence[]; notRead: Sentence[] } | null;
  todo: Sentence | null;
  notChecked: Sentence | null;
  since: format.Since | null;
  parts: Part[];
  reasons: format.Reasons | null;
  earlier: EarlierAnswer | null;
  // The rows of the map that it is about, each once.
  places: Place[];
}

export type Place = Pick<Row, 'index' | 'what' | 'appKind' | 'port'>;

export interface Changed {
  says: Sentence;
  places: Place[];
}

// The first is the heading.
export type Sentences = [Sentence, ...Sentence[]];

export interface Row {
  index: number;
  id: string;
  // Its name, and the kind behind it when the name alone does not tell it apart.
  what: string;
  appKind: Named['appKind'];
  // Something that listens, also when its protocol is none that the page knows. Then it has no `port`.
  isPort: boolean;
  port: format.Port | null;
  address: Sentence | null;
  // One that is a row with a port itself has that port.
  leadsTo: (Named & { id: string; port: format.Port | null })[];
  // What should stand behind it and was not read. null means: something stands there, or nothing has to.
  missing: 'program' | 'target' | null;
  // What is in doubt about where it leads to, such as that nothing listens there. It stands there before a tap.
  aboutTargets: Sentence[];
  // The names of the row and of what it leads to that are shown shorter than they are, in full.
  wholeNames: string[];
  // Whether Senn wrote one of them shorter than it is.
  hasShortened: boolean;
  restsOn: Sentence[];
  // What stands at its group, and then its own.
  notRead: Sentence[];
  hasContainer: boolean;
  // How many images can be behind it. A program beside a container, such as docker-proxy, is none.
  images: number;
  holes: format.KnownHoles | null;
  holesNotChecked: Sentence | null;
  // What is new about it without a question.
  changed: Sentence[];
  // Every finding that names this row, and those of them that are about known holes.
  about: Finding[];
  holesFindings: Finding[];
  answer: Answer | null;
  asks: { question: Finding; part: Part }[];
}

export interface Group {
  key: format.GroupKey;
  // Each heading with the rows that it is true for. A group without rows has one.
  parts: { title: Sentence; rows: Row[] }[];
  blind: Sentence | null;
  notRead: Sentence[];
  rows: Row[];
}

export type FindingTile = { key: 'open_questions' | 'known_holes' | 'answered'; count: number | null; notChecked: number; blind: Sentence | null; lines: Finding[] };
export type BlindTile = { key: 'could_not_see'; count: number; notChecked: number; blind: null; lines: Sentence[] };
export type SinceTile = { key: 'since_last_visit'; new: number | null; gone: number | null; withoutQuestion: number | null; count: number; notChecked: number; blind: Sentence | null; lines: Finding[] };
export type Tile = FindingTile | BlindTile | SinceTile;

export type Problem = { why: 'format'; format: string } | { why: 'size' } | { why: 'field'; field: string };

// The size of a file as JSON, with each sign that nobody sees as its code, and how many texts, numbers, lists and objects are
// in it. Senn stops adding findings at three quarters of these, by its own count. The made-up files have
// up to 20,000 characters and 900 values. A file with 400 findings and 200 rows has about 470,000 and 16,000, so there is
// room for four times as much. At the limits a slow phone needs a few seconds. Far above them the page would hang.
export const limits = { characters: 2_000_000, values: 60_000 } as const;

export class Unreadable extends Error {
  readonly problem: Problem;

  constructor(problem: Problem) {
    super(JSON.stringify(problem));
    this.problem = problem;
  }
}

// An object from the file. Its fields have the names of the format, and nobody has looked at what is in them yet.
type Unchecked<T> = { readonly [Field in keyof T]?: unknown };
// The names of all its fields.
type Names<T> = { readonly [Field in keyof T]-?: true };

type Check<T> = (value: unknown, field: string) => T;

const refuse = (field: string): never => {
  throw new Unreadable({ why: 'field', field });
};
const isObject = (value: unknown): value is object => typeof value === 'object' && value !== null && !Array.isArray(value);
const object = <T>(value: unknown, field: string, names: Names<T>): Unchecked<T> => {
  if (!isObject(value)) {
    return refuse(field);
  }
  // A misspelt name must not pass, because then what it says would be missing without a word.
  const unknown = Object.keys(value).find(name => !Object.hasOwn(names, name));
  if (unknown === undefined) {
    return value;
  }
  // The name is from a file that is refused, so it can be anything.
  const name = unknown === '' ? '""' : short(unknown);
  return refuse(field === '' ? name : `${field}.${name}`);
};
// As the file has it. Only for ids, and for what is shown in another way than a sentence.
const raw: Check<string> = (value, field) => typeof value === 'string' && value.trim() !== '' ? value : refuse(field);
const text: Check<string> = (value, field) => visible(raw(value, field));
// A name of nothing but spaces is a name. Refusing it would hide the whole file because of it, so it is shown as codes.
const rawName: Check<string> = (value, field) => typeof value === 'string' && value !== '' ? value : refuse(field);
const nameText: Check<string> = (value, field) => visibleName(rawName(value, field));
const personText: Check<string> = (value, field) => ownWords(raw(value, field));
const number: Check<number> = (value, field) => typeof value === 'number' && Number.isInteger(value) && value >= 0 ? value : refuse(field);
const isLeftOut = (value: unknown): value is null | undefined => value === null || value === undefined;
const maybe = <T>(check: Check<T>): Check<T | null> => (value, field) => isLeftOut(value) ? null : check(value, field);
// It can be null, but it cannot be left out.
const orNull = <T>(check: Check<T>): Check<T | null> => (value, field) => value === null ? null : check(value, field);
const list = <T>(check: Check<T>): Check<T[]> => (value, field) =>
  Array.isArray(value) ? value.map((one: unknown, i) => check(one, `${field}[${i}]`)) : refuse(field);
const oneOf = <T extends string>(allowed: readonly T[]): Check<T> => (value, field) => allowed.find(one => one === value) ?? refuse(field);
const texts = list(text);

// A name in a sentence, or a whole sentence that Senn could not split. A kind that is new is taken, and set apart like them.
const marked: Check<Piece> = (value, field) => {
  const [one, ...others] = isObject(value) ? Object.entries(value) : [];
  if (one === undefined || others.length > 0) {
    return refuse(field);
  }
  const [kind, said] = one;
  return { kind: visible(kind), text: kind === 'unsplit' ? text(said, field) : nameText(said, field) };
};
const piece: Check<Piece> = (value, field) => typeof value === 'string' && value !== '' ? visible(value) : marked(value, field);
const sentence: Check<Sentence> = (value, field) => {
  if (typeof value === 'string') {
    return text(value, field);
  }
  const pieces = Array.isArray(value) ? list(piece)(value, field) : [marked(value, field)];
  return pieces.every(one => typeof one === 'string' && one.trim() === '') ? refuse(field) : pieces;
};
const sentences = list(sentence);
const maybeSentence = maybe(sentence);
// An empty list says nothing, and whoever wrote it may have wanted to.
const oneOrMore: Check<Sentence[]> = (value, field) => {
  const all = sentences(value, field);
  return all.length === 0 ? refuse(field) : all;
};
// What tells a sentence from another one, as the file has them. The page can show two names in the same way, such as one with a sign
// that nobody sees and one with the letters of its code, and they are still two.
const inFile = (value: unknown): string => JSON.stringify(isObject(value) ? [value] : value);
const allInFile = (values: unknown): string[] => Array.isArray(values) ? values.map(inFile) : [];

const thingId: Check<string> = (value, field) => {
  const id = raw(value, field);
  return id.slice(0, Math.max(0, id.indexOf(':'))).trim() !== '' && nameInId(id) !== '' ? id : refuse(field);
};
const thingIds = list(thingId);

// Each of these stands once.
const once = (all: readonly string[], fieldOf: (index: number) => string): void => {
  const seen = new Set<string>();
  all.forEach((one, i) => {
    if (seen.has(one)) {
      refuse(fieldOf(i));
    }
    seen.add(one);
  });
};
// Each of the keys stands once, and none is missing.
const allOnce = (all: readonly { key: string }[], keys: readonly string[], field: string): void => {
  once(all.map(one => one.key), i => `${field}[${i}].key`);
  if (all.length !== keys.length) {
    refuse(field);
  }
};

const day: Check<Day> = (value, field) => {
  const match = /^(\d{4})-(\d\d)-(\d\d)(?:T((?:[01]\d|2[0-3]):[0-5]\d):[0-5]\d(?:\.\d+)?Z)?$/.exec(raw(value, field)) ?? refuse(field);
  const [year, month, date] = [Number(match[1]), Number(match[2]), Number(match[3])];
  // The days of a month repeat every 400 years. JavaScript reads the years 0 to 99 as 1900 to 1999.
  const days = new Date(Date.UTC(2000 + year % 400, month, 0)).getUTCDate();
  if (month < 1 || month > 12 || date < 1 || date > days) {
    refuse(field);
  }
  return { year, month, day: date, time: match[4] ?? null };
};

const answerFields = { says: true, why: true, at: true, covers: true, until: true } as const;
const answerParts = (given: Unchecked<format.Answer>, field: string): Answer => ({
  says: oneOf(format.answers)(given.says, `${field}.says`),
  why: maybe(personText)(given.why, `${field}.why`),
  at: day(given.at, `${field}.at`),
  covers: maybeSentence(given.covers, `${field}.covers`),
  until: maybeSentence(given.until, `${field}.until`),
});
const answer: Check<Answer> = (value, field) => answerParts(object<format.Answer>(value, field, answerFields), field);
// The names in ids wait until all ids of the file are known.
type EarlierOfFile = Omit<EarlierAnswer, 'then'> & { then: string | null };
type FindingOfFile = Omit<Finding, 'places' | 'earlier'> & { earlier: EarlierOfFile | null };
const earlierAnswer: Check<EarlierOfFile> = (value, field) => {
  const given = object<format.EarlierAnswer>(value, field, { ...answerFields, changed: true, then: true });
  return {
    ...answerParts(given, field),
    changed: sentence(given.changed, `${field}.changed`),
    then: maybe(thingId)(given.then, `${field}.then`),
  };
};

const later: Check<Later> = (value, field) => {
  const given = object<format.Later>(value, field, { at: true, answer: true });
  return { at: day(given.at, `${field}.at`), answer: orNull(answer)(given.answer, `${field}.answer`) };
};

const part = (value: Unchecked<format.Part>, field: string, name: string | null): Part => {
  const rows = thingIds(value.rows ?? [], `${field}.rows`);
  return {
    key: field,
    id: raw(value.id, `${field}.id`),
    shownId: text(value.id, `${field}.id`),
    ...name === null ? { name, appKind: null } : namedIn(name, rows),
    rows,
    covers: maybeSentence(value.covers, `${field}.covers`),
    until: maybeSentence(value.until, `${field}.until`),
    answer: maybe(answer)(value.answer, `${field}.answer`),
    later: maybe(later)(value.later, `${field}.later`),
  };
};

const namedPart: Check<Part> = (value, field) => {
  const one = object<format.NamedPart>(value, field, { id: true, name: true, rows: true, covers: true, until: true, answer: true, later: true });
  return part(one, field, nameText(one.name, `${field}.name`));
};

const partsOf = (found: Unchecked<format.Finding>, field: string): Part[] => {
  if (isLeftOut(found.each)) {
    return [part(found, field, null)];
  }
  const each = list(namedPart)(found.each, `${field}.each`);
  if (each.length === 0) {
    refuse(`${field}.each`);
  }
  once(each.map(one => one.id), i => `${field}.each[${i}].id`);
  for (const name of ['rows', 'answer', 'later', 'covers', 'until'] as const) {
    // An empty list says nothing, so nothing gets lost with it.
    if (!isLeftOut(found[name]) && !(name === 'rows' && Array.isArray(found[name]) && found[name].length === 0)) {
      refuse(`${field}.${name}`);
    }
  }
  return each;
};

const findingReach: Check<Finding['reach']> = (value, field) => {
  const reach = object<format.FindingReach>(value, field, { group: true, rests_on: true, not_read: true });
  return {
    group: oneOf(format.groupKeys)(reach.group, `${field}.group`),
    restsOn: sentences(reach.rests_on, `${field}.rests_on`),
    notRead: sentences(reach.not_read, `${field}.not_read`),
  };
};

const reasons: Check<format.Reasons> = (value, field) => {
  const given = object<format.Reasons>(value, field, { intended: true, not_intended: true });
  return {
    intended: texts(given.intended, `${field}.intended`),
    not_intended: texts(given.not_intended, `${field}.not_intended`),
  };
};

const saysOfFile: Check<Sentences> = (value, field) => {
  const [heading, ...rest] = sentences(value, field);
  return heading === undefined ? refuse(field) : [heading, ...rest];
};

const finding: Check<FindingOfFile> = (value, field) => {
  const found = object<format.Finding>(value, field, {
    id: true,
    rule: true,
    kind: true,
    decides: true,
    item: true,
    says: true,
    why_here: true,
    severity: true,
    reach: true,
    what_to_do: true,
    rows: true,
    not_checked: true,
    since: true,
    each: true,
    reasons: true,
    earlier_answer: true,
    covers: true,
    until: true,
    answer: true,
    later: true,
  });
  return {
    key: field,
    id: raw(found.id, `${field}.id`),
    shownId: text(found.id, `${field}.id`),
    rule: text(found.rule, `${field}.rule`),
    kind: oneOf(format.findingKinds)(found.kind, `${field}.kind`),
    decides: oneOf(format.deciders)(found.decides, `${field}.decides`),
    item: maybe(raw)(found.item, `${field}.item`),
    says: saysOfFile(found.says, `${field}.says`),
    whyHere: maybeSentence(found.why_here, `${field}.why_here`),
    severity: maybe(oneOf(format.severities))(found.severity, `${field}.severity`),
    reach: maybe(findingReach)(found.reach, `${field}.reach`),
    todo: maybeSentence(found.what_to_do, `${field}.what_to_do`),
    notChecked: orNull(sentence)(found.not_checked, `${field}.not_checked`),
    since: maybe(oneOf(format.sinceKeys))(found.since, `${field}.since`),
    parts: partsOf(found, field),
    reasons: maybe(reasons)(found.reasons, `${field}.reasons`),
    earlier: maybe(earlierAnswer)(found.earlier_answer, `${field}.earlier_answer`),
  };
};

const knownHoles: Check<format.KnownHoles> = (value, field) => {
  const holes = object<format.KnownHoles>(value, field, { critical: true, high: true });
  return { critical: number(holes.critical, `${field}.critical`), high: number(holes.high, `${field}.high`) };
};

const port: Check<format.Port> = (value, field) => {
  const given = object<format.Port>(value, field, { number: true, protocol: true });
  const digits = number(given.number, `${field}.number`);
  return {
    number: digits >= 1 && digits <= 65_535 ? digits : refuse(`${field}.number`),
    protocol: oneOf(format.protocols)(given.protocol, `${field}.protocol`),
  };
};

const rowOfFile: Check<Omit<Row, 'index' | 'appKind' | 'images' | 'leadsTo' | 'asks' | 'about' | 'holesFindings' | 'changed'> & { title: number; leadsTo: string[]; notReadInFile: string[] }> = (value, field) => {
  const row = object<format.Row>(value, field, {
    id: true,
    title: true,
    what: true,
    port: true,
    address: true,
    leads_to: true,
    about_targets: true,
    rests_on: true,
    not_read: true,
    known_holes: true,
    known_holes_not_checked: true,
    answer: true,
  });
  const id = thingId(row.id, `${field}.id`);
  const portOfRow = orNull(port)(row.port, `${field}.port`);
  const holes = orNull(knownHoles)(row.known_holes, `${field}.known_holes`);
  const holesNotChecked = orNull(sentence)(row.known_holes_not_checked, `${field}.known_holes_not_checked`);
  const leadsTo = thingIds(row.leads_to, `${field}.leads_to`);
  const notRead = sentences(row.not_read, `${field}.not_read`);
  const isPort = portOfRow !== null || id.startsWith('listener:');
  return {
    id,
    title: number(row.title, `${field}.title`),
    what: nameText(row.what, `${field}.what`),
    isPort,
    port: portOfRow,
    address: maybeSentence(row.address, `${field}.address`),
    leadsTo,
    aboutTargets: maybe(oneOrMore)(row.about_targets, `${field}.about_targets`) ?? [],
    hasContainer: [id, ...leadsTo].some(one => one.startsWith('container:')),
    restsOn: sentences(row.rests_on, `${field}.rests_on`),
    notRead,
    notReadInFile: allInFile(row.not_read),
    // Only when the file says that something was not read is the target of a site missing. A site can also be a folder.
    missing: leadsTo.length > 0 ? null : isPort ? 'program' : id.startsWith('site:') && notRead.length > 0 ? 'target' : null,
    wholeNames: wholeNames([id, ...leadsTo]),
    hasShortened: [id, ...leadsTo].some(hasShortened),
    holes,
    holesNotChecked,
    answer: maybe(answer)(row.answer, `${field}.answer`),
  };
};

// Each heading is true for the rows below it. One without a row would say that there is something, and a row without its heading
// would stand under one that says something else about it.
const checkTitles = (titles: readonly string[], rows: readonly { title: number }[], field: string): void => {
  if (titles.length === 0 || (rows.length === 0 && titles.length > 1)) {
    refuse(`${field}.titles`);
  }
  titles.forEach((title, i) => {
    if (titles.indexOf(title) < i || (rows.length > 0 && !rows.some(row => row.title === i))) {
      refuse(`${field}.titles[${i}]`);
    }
  });
  rows.forEach((row, i) => {
    if (row.title >= titles.length || row.title < (rows[i - 1]?.title ?? 0)) {
      refuse(`${field}.rows[${i}].title`);
    }
  });
};

const groupOfFile = (value: unknown, field: string) => {
  const group = object<format.Group>(value, field, { key: true, titles: true, could_not_see: true, not_read: true, rows: true });
  const notRead = sentences(group.not_read, `${field}.not_read`);
  const rows = list(rowOfFile)(group.rows, `${field}.rows`);
  const titles = sentences(group.titles, `${field}.titles`);
  checkTitles(allInFile(group.titles), rows, field);
  const ofGroup = new Set(allInFile(group.not_read));
  rows.forEach((row, r) => row.notReadInFile.forEach((one, i) => {
    if (ofGroup.has(one)) {
      refuse(`${field}.rows[${r}].not_read[${i}]`);
    }
  }));
  return {
    key: oneOf(format.groupKeys)(group.key, `${field}.key`),
    titles,
    blind: orNull(sentence)(group.could_not_see, `${field}.could_not_see`),
    notRead,
    // What the page works with has only texts that can be shown.
    rows: rows.map(({ notReadInFile: _, ...row }) => row),
  };
};

const tileFields = { key: true, leads_to: true, not_checked: true, could_not_see: true } as const;
const countTileFields = { ...tileFields, count: true } as const;
const sinceTileFields = { ...tileFields, new: true, gone: true, without_question: true } as const;

const changedOfFile: Check<{ says: Sentence; rows: string[]; field: string }> = (value, field) => {
  const changed = object<format.Change>(value, field, { says: true, rows: true });
  return { says: sentence(changed.says, `${field}.says`), rows: thingIds(changed.rows, `${field}.rows`), field };
};

interface Behind {
  findings: ReadonlyMap<string, Finding>;
  open: readonly Finding[];
  answered: readonly Finding[];
  notSeen: Sentence[];
  changed: readonly Changed[];
  // Whether there is something earlier to compare with.
  isCompared: boolean;
}

const tileOfFile = ({ findings, open, answered, notSeen, changed, isCompared }: Behind): Check<Tile> => (value, field) => {
  // Which fields a tile has depends on its key.
  const { key: keyOfFile } = object<Omit<format.CountTile, 'key'> & format.SinceTile>(value, field, { ...countTileFields, ...sinceTileFields });
  const key = oneOf(format.tileKeys)(keyOfFile, `${field}.key`);
  const ids = (given: unknown): Finding[] => {
    const all = list(raw)(given, `${field}.leads_to`);
    once(all, i => `${field}.leads_to[${i}]`);
    return all.map((id, i) => findings.get(id) ?? refuse(`${field}.leads_to[${i}]`));
  };
  // The number in the file has to be the number of what is there.
  const fits = (given: unknown, name: string, there: readonly unknown[]): number => {
    const count = number(given, `${field}.${name}`);
    return count === there.length ? count : refuse(`${field}.${name}`);
  };
  const unchecked = (lines: Finding[]): Finding[] => lines.filter(found => found.notChecked !== null);

  const blindOf = (given: unknown): Sentence | null => orNull(sentence)(given, `${field}.could_not_see`);
  // Without a number nobody looked where this could be. Then nothing is behind the tile, and it says why.
  const fitsOrNull = (given: unknown, name: string, there: readonly unknown[], lines: readonly Finding[], blind: Sentence | null): number | null => {
    if (given !== null) {
      return fits(given, name, there);
    }
    if (lines.length > 0) {
      refuse(`${field}.leads_to`);
    }
    return blind === null ? refuse(`${field}.could_not_see`) : null;
  };

  if (key === 'since_last_visit') {
    const tile = object<format.SinceTile>(value, field, sinceTileFields);
    const lines = ids(tile.leads_to);
    lines.forEach((found, i) => {
      if (found.since === null && found.notChecked === null) {
        refuse(`${field}.leads_to[${i}]`);
      }
    });
    const blind = blindOf(tile.could_not_see);
    if (!isCompared) {
      // A 0 would say that somebody counted. That there is nothing earlier says why, so the tile does not have to.
      for (const name of ['new', 'gone', 'without_question'] as const) {
        if (tile[name] !== null) {
          refuse(`${field}.${name}`);
        }
      }
      if (lines.length > 0) {
        refuse(`${field}.leads_to`);
      }
      return { key, new: null, gone: null, withoutQuestion: null, count: 0, notChecked: fits(tile.not_checked, 'not_checked', []), blind, lines };
    }
    // Both are counted, or none is.
    if ((tile.new === null) !== (tile.gone === null)) {
      refuse(`${field}.${tile.new === null ? 'new' : 'gone'}`);
    }
    return {
      key,
      new: fitsOrNull(tile.new, 'new', lines.filter(found => found.since === 'new'), lines, blind),
      gone: fitsOrNull(tile.gone, 'gone', lines.filter(found => found.since === 'gone'), lines, blind),
      withoutQuestion: tile.without_question === null && changed.length > 0 ? refuse(`${field}.without_question`) : fitsOrNull(tile.without_question, 'without_question', changed, [], blind),
      count: lines.length,
      notChecked: fits(tile.not_checked, 'not_checked', unchecked(lines)),
      blind,
      lines,
    };
  }
  const tile = object<format.CountTile>(value, field, countTileFields);
  const lines = ids(tile.leads_to);
  const notChecked = fits(tile.not_checked, 'not_checked', unchecked(lines));
  const blind = blindOf(tile.could_not_see);
  if (key === 'could_not_see') {
    // It shows the two lists of the file, and no findings.
    if (lines.length > 0) {
      refuse(`${field}.leads_to`);
    }
    // This tile is the list of what we could not see.
    if (blind !== null) {
      refuse(`${field}.could_not_see`);
    }
    return { key, count: fits(tile.count, 'count', notSeen), notChecked, blind: null, lines: notSeen };
  }
  // Otherwise the tile could say 0 beside a question that waits, or call something answered that is not.
  const wanted = key === 'open_questions' ? open : key === 'answered' ? answered : null;
  if (wanted !== null && (lines.length !== wanted.length || !wanted.every(found => lines.includes(found)))) {
    refuse(`${field}.leads_to`);
  }
  return { key, count: fitsOrNull(tile.count, 'count', lines, lines, blind), notChecked, blind, lines };
};

const comparedWith: Check<NonNullable<View['compared']>> = (value, field) => {
  const given = object<format.ComparedWith>(value, field, { kind: true, at: true });
  return { kind: oneOf(format.comparedKinds)(given.kind, `${field}.kind`), at: day(given.at, `${field}.at`) };
};

const isTooBig = (value: object): boolean => {
  let values = 0;
  const json = JSON.stringify(value, (_, one: unknown) => {
    // A name in a sentence is one value, and not an object with a text in it.
    values += isObject(one) && Object.keys(one).length === 1 && Object.values(one).every(inner => typeof inner === 'string') ? 0 : 1;
    return one;
  });
  // A sign that nobody sees is shown as its code, and that is longer.
  return json.length > limits.characters || values > limits.values || visible(json).length > limits.characters;
};

export const read = (value: unknown): View => {
  const given: Unchecked<format.SennFile> | null = isObject(value) ? value : null;
  if (given?.format !== format.format) {
    throw new Unreadable({ why: 'format', format: format.format });
  }
  if (isTooBig(given)) {
    throw new Unreadable({ why: 'size' });
  }
  const file = object<format.SennFile>(value, '', {
    format: true,
    server: true,
    visit: true,
    questions: true,
    everything: true,
    answers: true,
    left_out: true,
    changed_without_question: true,
    tiles: true,
    reach: true,
    could_not_see: true,
    seen_in_part: true,
  });
  const visit = object<format.Visit>(file.visit, 'visit', { at: true, sentence: true, partly: true, compared_with: true });
  const compared = orNull(comparedWith)(visit.compared_with, 'visit.compared_with');
  const reach = object<format.Reach>(file.reach, 'reach', { groups: true, below: true });

  const groupsOfFile = list(groupOfFile)(reach.groups, 'reach.groups');
  allOnce(groupsOfFile, format.groupKeys, 'reach.groups');
  // The drawing needs them in this order, and the page does not sort.
  groupsOfFile.forEach((group, i) => {
    if (group.key !== format.groupKeys[i]) {
      refuse(`reach.groups[${i}].key`);
    }
  });
  const rowsOfFile = groupsOfFile.flatMap((group, g) => group.rows.map((row, r) => ({ ...row, field: `reach.groups[${g}].rows[${r}]` })));
  once(rowsOfFile.map(row => row.id), i => `${rowsOfFile[i]?.field}.id`);
  const questionsOfFile = list(finding)(file.questions, 'questions');
  const others = list(finding)(file.everything, 'everything');
  const nameOf = namesFor([
    ...rowsOfFile.flatMap(row => [row.id, ...row.leadsTo]),
    ...[...questionsOfFile, ...others].flatMap(found => found.earlier?.then ?? []),
  ]);
  const rowsById = new Map(rowsOfFile.map(({ id, what, port }, index) => {
    const { name, appKind } = isShortOf(what, id) ? nameOf(id) : namedIn(what, [id]);
    return [id, { what: name, appKind, port, index }];
  }));

  // Each row that something names, once in it.
  const placesOf = (rows: readonly string[], field: string): Place[] => {
    once(rows, i => `${field}.rows[${i}]`);
    return rows.map((id, i) => rowsById.get(id) ?? refuse(`${field}.rows[${i}]`));
  };
  const onMap = (found: FindingOfFile): Finding => {
    const places = new Map(found.parts.flatMap(({ rows, key }) => placesOf(rows, key)).map(place => [place.index, place]));
    const { earlier } = found;
    const then = earlier?.then ?? null;
    return {
      ...found,
      earlier: earlier && { ...earlier, then: then === null ? null : { kind: then.slice(0, then.indexOf(':')), ...nameOf(then) } },
      places: [...places.values()],
    };
  };
  const questions = questionsOfFile.map(onMap);
  const everything = others.map(onMap);
  const all = [...questions, ...everything];
  once(all.map(found => found.id), i => i < questions.length ? `questions[${i}].id` : `everything[${i - questions.length}].id`);
  const findings = new Map(all.map(found => [found.id, found]));
  const isAnswered = (found: Finding): boolean => found.parts.some(part => (part.later ? part.later.answer : part.answer) !== null);

  // A question asks about the row it names, not about everything that leads there.
  const asks = new Map<string, Row['asks']>(rowsOfFile.map(row => [row.id, []]));
  for (const question of questions) {
    for (const one of question.parts) {
      one.rows.forEach(id => asks.get(id)?.push({ question, part: one }));
    }
  }
  const answers = list(oneOf(format.answers))(file.answers, 'answers');
  if (answers.length === 0) {
    refuse('answers');
  }
  once(answers, i => `answers[${i}]`);
  const couldNotSee = sentences(file.could_not_see, 'could_not_see');
  const seenInPart = sentences(file.seen_in_part, 'seen_in_part');
  const partly = orNull(sentence)(visit.partly, 'visit.partly');
  // It says that what is missing is in the list.
  if (partly !== null && seenInPart.length === 0) {
    refuse('visit.partly');
  }
  // Otherwise the page would say on top that we saw everything, and in the map that we did not.
  if (couldNotSee.length + seenInPart.length === 0 && groupsOfFile.some(group => group.blind !== null)) {
    refuse('could_not_see');
  }
  const changed = list(changedOfFile)(file.changed_without_question, 'changed_without_question')
    .map(({ says, rows, field }): Changed => ({ says, places: placesOf(rows, field) }));
  // Nothing is new when there is nothing earlier.
  if (compared === null && changed.length > 0) {
    refuse('changed_without_question');
  }
  const open = questions.filter(question => question.parts.some(one => one.answer === null));
  const answered = all.filter(found => found.parts.some(one => one.answer !== null));
  const tiles = list(tileOfFile({ findings, open, answered, notSeen: [...couldNotSee, ...seenInPart], changed, isCompared: compared !== null }))(file.tiles, 'tiles');
  allOnce(tiles, format.tileKeys, 'tiles');

  const linesOf = (key: format.TileKey): Set<Finding> => new Set(tiles.flatMap(tile => tile.key === key && tile.key !== 'could_not_see' ? tile.lines : []));
  const sinceFindings = linesOf('since_last_visit');
  for (const found of all) {
    // With nothing earlier to compare with nothing can be new or gone, and what is new or gone is counted by its tile.
    if (found.since !== null && (compared === null || !sinceFindings.has(found))) {
      refuse(`${found.key}.since`);
    }
  }

  const holesFindings = linesOf('known_holes');
  const about = new Map<number, Finding[]>(rowsOfFile.map((_, i) => [i, []]));
  all.forEach(found => found.places.forEach(place => about.get(place.index)?.push(found)));
  // A row with known holes that no finding names is shown, only without a link. But the tile must not say 0 beside it.
  const isHolesUnsure = rowsOfFile.some(row => row.holesNotChecked !== null || (row.hasContainer && row.holes === null));
  // One image that is worse off than the others has another sentence. Then each row says that there may be more.
  const [oneDoubt, ...otherDoubts] = rowsOfFile.filter(row => row.hasContainer || row.holes !== null || row.holesNotChecked !== null).map(row => row.holesNotChecked);
  const isHolesDoubtShared = oneDoubt !== undefined && oneDoubt !== null && otherDoubts.every(one => isSameText(one, oneDoubt))
    && tiles.some(tile => tile.key === 'known_holes' && tile.blind !== null);
  const saysNone = !isHolesUnsure && tiles.some(tile => tile.key === 'known_holes' && tile.count === 0 && tile.blind === null);
  const withHoles = rowsOfFile.find(row => row.holes !== null && row.holes.critical + row.holes.high > 0);
  if (saysNone && withHoles) {
    refuse(`${withHoles.field}.known_holes`);
  }
  // Behind the tile for answers stands only what still has one.
  const behindTile = new Set(tiles.flatMap((tile): Finding[] => tile.key === 'could_not_see' ? [] : tile.key === 'answered' ? tile.lines.filter(isAnswered) : tile.lines));
  const crewWorth = (found: Finding): boolean => found.decides === 'crew' && found.since !== 'gone' && !isAnswered(found);
  const todayWorth = all.filter(crewWorth);
  // A finding with something to do that no tile names belongs to Worth doing too, unless it is already there or a question.
  const unnamedWorth = all.filter(found => !todayWorth.includes(found) && !behindTile.has(found) && !questions.includes(found)
    && found.todo !== null && found.since !== 'gone' && !isAnswered(found));
  const ratingOf = (found: Finding): number => found.severity === null ? -1 : format.severities.indexOf(found.severity);
  const fileOrder = new Map(all.map((found, index) => [found.key, index]));
  const worse = (item: readonly Finding[]): number => Math.max(...item.map(ratingOf));
  const firstInFile = (item: readonly Finding[]): number => Math.min(...item.map(found => fileOrder.get(found.key) ?? 0));
  // An item of several findings stays together and stands where its worst finding puts it. Equal ratings stay in file order.
  const items = new Map<string, Finding[]>();
  for (const found of [...todayWorth, ...unnamedWorth]) {
    const key = found.item ?? found.key;
    const item = items.get(key);
    if (item) {
      item.push(found);
    } else {
      items.set(key, [found]);
    }
  }
  const worth = [...items.values()]
    .sort((a, b) => worse(b) - worse(a) || firstInFile(a) - firstInFile(b))
    .flatMap(item => item.sort((a, b) => (fileOrder.get(a.key) ?? 0) - (fileOrder.get(b.key) ?? 0)));
  // A site can lead to a port that is a row of its own, and that one to a container. A port without one counts too,
  // because the file can speak of an image behind it that nobody looked into.
  const targetsById = new Map(rowsOfFile.map(({ id, leadsTo }) => [id, leadsTo]));
  const imagesBehind = ({ id, leadsTo }: { id: string; leadsTo: string[] }): number =>
    new Set([id, ...leadsTo].flatMap(one => {
      if (one.startsWith('container:')) {
        return [one];
      }
      const behind = (targetsById.get(one) ?? []).filter(to => to.startsWith('container:'));
      return one !== id && one.startsWith('listener:') && behind.length === 0 ? [one] : behind;
    })).size;
  let next = 0;
  const groups = groupsOfFile.map(({ titles, ...group }): Group => {
    const rows = group.rows.map(({ title: _, ...row }): Row => {
      const index = next++;
      const named = about.get(index) ?? [];
      const { what, appKind } = rowsById.get(row.id) ?? { what: row.what, appKind: null };
      return {
        ...row,
        what,
        appKind,
        index,
        images: imagesBehind(row),
        changed: changed.filter(one => one.places.some(place => place.index === index)).map(one => one.says),
        notRead: [...group.notRead, ...row.notRead],
        about: named,
        holesFindings: named.filter(found => holesFindings.has(found)),
        // When a row has that id, the row knows its name better.
        leadsTo: row.leadsTo.map(id => {
          const there = rowsById.get(id);
          return there ? { id, name: there.what, appKind: there.appKind, port: there.port } : { id, ...nameOf(id), port: null };
        }),
        asks: asks.get(row.id) ?? [],
      };
    });
    return { ...group, rows, parts: titles.map((title, t) => ({ title, rows: rows.filter((_, r) => group.rows[r]?.title === t) })) };
  });

  return {
    server: nameText(file.server, 'server'),
    at: day(visit.at, 'visit.at'),
    sentence: sentence(visit.sentence, 'visit.sentence'),
    partly,
    compared,
    questions,
    findings,
    worth,
    changed,
    unnamed: all.filter(found => !worth.includes(found) && !behindTile.has(found) && !questions.includes(found)),
    answers,
    leftOut: number(file.left_out, 'left_out'),
    tiles,
    groups,
    rows: groups.flatMap(group => group.rows),
    isHolesUnsure,
    isHolesDoubtShared,
    couldNotSee,
    seenInPart,
    below: sentences(reach.below, 'reach.below'),
  };
};
