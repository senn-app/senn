// What was tapped so far. It is gone when the page is loaded again.
import { hasText, isSameText } from './sentence.ts';
import type { Sentence } from './sentence.ts';
import type { Answer, Finding, Later, Part, Row, Says, Tile, TileKey, View } from './read.ts';
import { say, words } from './words.ts';

export interface Given {
  says: Says;
  why: string;
}

// What was answered on this page, by the key of the part.
export type Answers = ReadonlyMap<string, Given>;

// An answer that was tapped and still waits for its reason, with the own words that were typed for it so far.
export interface Pick {
  says: Says;
  own: string;
  // Whether the field for own words is there, when there are also reasons to tap.
  ownOpen: boolean;
}

export interface State {
  answers: Answers;
  // By the key of the part. One stays until it has its reason or is tapped again, whatever else is tapped.
  picks: ReadonlyMap<string, Pick>;
  tile: TileKey | null;
  current: string | null;
  moreOpen: boolean;
  // The items whose fourth and later cards or Worth-doing findings are shown, by their item key.
  openItems: ReadonlySet<string>;
  last: string | null;
  // The rows of the map that are open, by their index.
  rows: ReadonlySet<number>;
}

export const start = (): State => ({
  answers: new Map(), picks: new Map(), tile: null, current: null, moreOpen: false, openItems: new Set(), last: null, rows: new Set(),
});

// The answer in the file that holds: the one that came after the visit takes the place of the one before, also when it was taken back.
export const answerOf = (part: { answer: Answer | null; later?: Later | null }): Answer | null => part.later ? part.later.answer : part.answer;
// An answer can be in the file already, or given on this page.
export const saysOf = (answers: Answers, part: Part): Says | null => answers.get(part.key)?.says ?? answerOf(part)?.says ?? null;
// Also an answer that was taken back has something to say.
export const wasAnswered = (answers: Answers, part: Part): boolean => saysOf(answers, part) !== null || part.answer !== null || part.later !== null;

// A line can name several containers, and each has its own answer. The question is open until the last one has one.
export const openQuestions = (answers: Answers, view: View): Finding[] =>
  view.questions.filter(question => question.parts.some(part => saysOf(answers, part) === null));

export const currentQuestion = (open: readonly Finding[], current: string | null): Finding | null =>
  open.find(question => question.key === current) ?? open[0] ?? null;

// Like the file: a finding has an answer as soon as one of its containers has one. An earlier answer is none.
export const hasAnswer = (answers: Answers, found: Finding): boolean => found.parts.some(part => saysOf(answers, part) !== null);

// What a tile shows after a tap. Only two change after an answer, here or in the file after the visit: with its first answer a
// question comes to "Answered", and with its last one it leaves "Open questions". One that was taken back goes the other way.
// Both count questions and not the containers in them.
export const linesOf = (tile: Exclude<Tile, { key: 'could_not_see' }>, answers: Answers, view: View): Finding[] => {
  const open = openQuestions(answers, view);
  switch (tile.key) {
    case 'open_questions':
      return [...tile.lines.filter(found => open.includes(found)), ...open.filter(found => !tile.lines.includes(found))];
    case 'answered': {
      const others = [...view.findings.values()].filter(found => hasAnswer(answers, found) && !tile.lines.includes(found));
      return [...others, ...tile.lines.filter(found => hasAnswer(answers, found))];
    }
    default:
      return tile.lines;
  }
};

// How many of the findings that a tile shows could not be checked. It goes with the number above it.
export const uncheckedOf = (tile: Tile, answers: Answers, view: View): number =>
  tile.key === 'could_not_see' ? 0 : linesOf(tile, answers, view).filter(found => found.notChecked !== null).length;

// The questions about a row that still wait. One question can name the row for several containers.
export const asking = (answers: Answers, row: Row): Finding[] =>
  [...new Set(row.asks.filter(({ part }) => saysOf(answers, part) === null).map(({ question }) => question))];

// A port whose program was not read, and about which there is nothing else to say. It does not depend on what is tapped, so no row
// moves after a tap.
export const isBare = (row: Row): boolean =>
  row.port !== null && row.missing === 'program' && row.aboutTargets.length === 0 && row.asks.length === 0 && row.answer === null && row.holes === null && row.holesNotChecked === null && row.changed.length === 0
  && !row.about.some(found => found.parts.some(part => part.rows.includes(row.id) && (part.answer !== null || part.later !== null)));

// What the answers about a row say together. As long as one is missing `says` is empty, and only their number is given:
// otherwise one answer would look like the answer to everything.
export interface Together {
  says: Says[];
  count: number;
  all: number;
}
const together = (given: readonly (Says | null)[]): Together => {
  const says = given.filter(one => one !== null);
  return { says: says.length === given.length ? [...new Set(says)] : [], count: says.length, all: given.length };
};
// Of a finding with several containers, only the answers for those that this row leads to.
const answersAbout = (answers: Answers, row: Row, findings: readonly Finding[]): (Says | null)[] =>
  findings.flatMap(found => found.parts.filter(part => part.rows.includes(row.id)).map(part => saysOf(answers, part)));

// The answers to the known holes of a row, beside the numbers.
export const holesAnswers = (answers: Answers, row: Row): Together => together(answersAbout(answers, row, row.holesFindings));

const isSameAnswer = (one: Answer, other: Answer): boolean =>
  one.says === other.says && one.why === other.why && JSON.stringify(one.at) === JSON.stringify(other.at)
  && (one.covers === null || isSameText(one.covers, other.covers)) && (one.until === null || isSameText(one.until, other.until));
// The answer that stands on the row itself, unless a finding about the row has it too.
export const ownAnswer = (row: Row): Answer | null =>
  row.answer !== null && row.about.some(found => found.parts.some(part => part.answer !== null && row.answer !== null && isSameAnswer(row.answer, part.answer))) ? null : row.answer;

// What the row says about answers. Those to its known holes stand beside the numbers already, so alone they are not said again.
export const statusAnswers = (answers: Answers, row: Row): Together => {
  const own = ownAnswer(row);
  const others = [...answersAbout(answers, row, row.about.filter(found => row.holes === null || !row.holesFindings.includes(found))), ...own ? [own.says] : []];
  const holes = row.holes === null ? [] : answersAbout(answers, row, row.holesFindings);
  if (others.every(one => one === null)) {
    return together([]);
  }
  return holes.includes(null) ? together([...others, ...holes]) : together(others);
};

// The line of a group that has more findings than fit at first.
export const moreKind = (hidden: number, critical: number, high: number): string =>
  critical > 0
    ? say(words.moreKindCritical, { count: hidden, critical })
    : high === 0 ? say(words.moreKind, { count: hidden }) : say(words.moreKindHigh, { count: hidden, high });

export const isRatedHigh = (found: Finding): boolean => found.severity === 'high' || found.severity === 'critical';
export const isRatedCritical = (found: Finding): boolean => found.severity === 'critical';

// The key of an item under "Yours to decide" and "Worth doing", for what somebody opened.
export const itemKey = (found: Finding): string => found.item ?? found.key;

// Three stand first. A fourth is not hidden alone: four need no line.
export const shownCount = (count: number, open: boolean): number => open || count <= 4 ? count : 3;
export const hiddenCount = (count: number, open: boolean): number => count - shownCount(count, open);

// Neighbours in a list that are one item in the note stand in one line. Each keeps its own answer.
export const itemsOf = (list: readonly Finding[]): [Finding, ...Finding[]][] => {
  const items: [Finding, ...Finding[]][] = [];
  for (const found of list) {
    const last = items.at(-1);
    if (last && found.item !== null && last[0].item === found.item) {
      last.push(found);
    } else {
      items.push([found]);
    }
  }
  return items;
};

// What stands word for word in every finding of a list: sentences after the heading, and what to do. The list says it once.
export interface Shared {
  says: readonly Sentence[];
  todo: Sentence | null;
}
export const sharedBy = (list: readonly Finding[]): Shared | null => {
  const [one, ...others] = list;
  if (!one || others.length === 0) {
    return null;
  }
  const says = one.says.slice(1).filter(sentence => others.every(found => hasText(found.says.slice(1), sentence)));
  const todo = others.every(found => isSameText(found.todo, one.todo)) ? one.todo : null;
  return says.length > 0 || todo !== null ? { says, todo } : null;
};
