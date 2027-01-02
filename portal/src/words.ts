import { asText } from './sentence.ts';
import type { Sentence } from './sentence.ts';

// The page's own words, all of them. What is said about the server is in the data file.
// {slots} are filled in.
export const words = {
  looked: 'Looked on {when}.',
  madeUp: 'An example with made-up data. Senn can make this page for your own server too.',
  whatIsSenn: 'What is Senn?',
  // In the title of the tab, after the name of the server.
  anExample: ', an example',
  show: 'Show another example:',
  visits: { 'one-question': 'an open question', 'quiet-week': 'a quiet week', 'docker-not-read': 'Docker not read', 'many-ports': 'many ports', 'first-visit': 'a first visit', 'doubtful-targets': 'targets in doubt' },
  nothingLeaves: 'Nothing leaves this page yet. Load it again, and your answers here are gone.',

  question: 'Yours to decide',
  parts: { question: 'Questions', worth: 'Worth doing', map: 'Map', numbers: 'Numbers' },
  partsNav: 'Parts of the page',
  navQuestions: 'Questions, {count} open',
  noQuestion: 'No open question.',
  allAnswered: 'You answered every question.',
  // Below one of these two. It leads to the list behind the tile.
  butChanged: { one: 'But 1 port or site is new or has another program behind it.', many: 'But {count} ports or sites are new or have another program behind them.' },
  // The part of the card that opens. The second is for when the file says what was not read.
  fold: { why: 'Why', unread: 'Why, and what we did not read' },
  whyHere: 'Why it is here',
  rated: 'Rated {severity}.',
  severity: { informational: 'informational', low: 'low', medium: 'medium', high: 'high', critical: 'critical' },
  todo: 'What to do',
  itsNumber: 'Its number:',
  notWanted: {
    line: 'True, and I do not want it',
    then: 'Then change it on the server.',
    note: 'No answer is needed. When Senn sees the change, it stops asking.',
  },
  changed: 'Asked again',
  // For a screen reader, where the eye sees a line through the name.
  before: 'Before, this was',
  // Before a sentence in which Senn could not tell the names from its own words. For a screen reader, the eye sees a line around it.
  unsplit: 'with names from the server in it:',
  // Before a name with a blank or with words of this page in it. For a screen reader, the eye sees quotation marks.
  theName: 'the name',
  beforeSaid: 'For {name} you said {answer} on {when}: “{why}”.',
  beforeSaidOnly: 'For {name} you said {answer} on {when}.',
  imageSaid: 'For the image {name} you said {answer} on {when}: “{why}”.',
  imageSaidOnly: 'For the image {name} you said {answer} on {when}.',
  // Over what that answer was for, when the change itself stands above.
  answerBefore: 'Your earlier answer',
  coversThen: 'That answer was for: {covers}',
  untilThen: 'We said then: {until}',
  yourAnswer: 'Your answer',
  places: 'On the map',
  // A number never stands at the start of a line without its word, so the blank between them does not break.
  port: 'port\u00a0{number}',
  portAnd: 'port {number} ({protocol})',
  onMap: 'Show it on the map',
  more: { one: '1 more waits for you', many: '{count} more wait for you' },
  moreHigh: '{count} more wait for you, {high} of them rated high',
  moreOneHigh: '1 more waits for you, rated high',
  moreCritical: '{count} more wait for you, {critical} of them rated critical',
  moreOneCritical: '1 more waits for you, rated critical',
  moreKind: '{count} more of this kind',
  moreKindHigh: '{count} more of this kind, {high} of them rated high',
  moreKindCritical: '{count} more of this kind, {critical} of them rated critical',
  worth: 'Worth doing',
  worthNote: 'Nothing to answer here. When you have done it on the server, it goes away the next time Senn looks.',

  answer: { intended: 'Intended', not_intended: 'Not intended', not_true: 'Not true' },
  answerInText: { intended: 'intended', not_intended: 'not intended', not_true: 'not true' },
  each: 'Each of these has its own answer.',
  answeredOf: '{count} of {all} answered.',
  changesNothing: 'Neither answer changes how your server runs.',
  // When there are not two buttons.
  noneChanges: 'No answer changes how your server runs.',
  covers: 'Your answer is for: {covers}',
  coversNow: 'An answer now would be for: {covers}',
  until: 'Until when: {until}',
  // The part that opens in the note after an answer.
  holds: 'What this answer is for',
  untilNow: 'After “intended”: {until}',
  goesToFix: 'It goes to “Yours to fix”.',
  // After a tap on an answer, until there is a reason.
  notYet: 'This counts once you say why.',
  oneTap: 'One tap is enough.',
  notYetThere: 'You tapped an answer here. It counts once you say why.',
  own: 'In your own words',
  save: 'Use these words',
  takeBack: 'Take it back',
  toFix: 'Yours to fix',
  showQuestion: 'Show the question',

  numbers: 'In numbers',
  tiles: {
    open_questions: 'Open questions',
    known_holes: 'Known holes with a fix',
    answered: 'Answered',
  },
  // The tile that counts what we could not see and what we saw only in part. It says which of the two are in its number.
  notAllSeen: { none: 'Could not see', part: 'Seen only in part', both: 'Could not see, or only in part' },
  // The fifth tile. What it compares with is in the file.
  compared: {
    visit: { title: 'Since the last visit', new: 'New since the last visit', gone: 'Gone since the last visit' },
    weekly_note: { title: 'Since the last weekly note', new: 'New since the last weekly note', gone: 'Gone since the last weekly note' },
  },
  comparedOn: 'That was on {when}.',
  newOrGone: 'New or gone',
  nothingToCompare: 'There is nothing earlier to compare with.',
  // "Such" is one with a fix, as the title above it says. Without that, a 0 would say too much.
  whichHoles: 'images with such a hole, critical or high',
  since: '{new} new, {gone} gone',
  // Below the two numbers. A port or a site that raises no question is no finding, and has a line of its own.
  whichSince: 'findings that are new or gone',
  withoutQuestion: { one: '1 port or site is new or has another program. That alone raises no question.', many: '{count} ports or sites are new or have another program. That alone raises no question.' },
  changedTitle: 'Ports and sites that are new or have another program',
  sinceParts: { new: 'New', gone: 'Gone' },
  notChecked: 'not checked: {count}',
  // Before the sentence of a small tile, which stands below all three.
  tileSays: '{tile}:',
  // Where nobody looked, and a number would say that somebody counted.
  notKnown: 'not known',
  // When the file does not say it at the tile itself.
  imagesNotChecked: 'Not every image was checked. The map says which.',
  // Before what stands word for word in every finding of a list, and before what holds for every row under a heading.
  forEach: 'For each of these:',
  leftOut: {
    one: 'The full note on the server has 1 more finding. It does not ask you anything.',
    many: 'The full note on the server has {count} more findings. None of them asks you anything.',
  },
  // The two lists behind that tile, when both have something in them.
  notSeen: 'Not seen',
  inPart: 'Seen only in part',
  // Behind a tile with nothing in it.
  none: {
    known_holes: 'We found no image with a critical or high hole that has a fix.',
    could_not_see: 'Nothing that we know of.',
    answered: 'No answer yet.',
    since_last_visit: 'Nothing is new, and nothing is gone.',
  },
  close: 'Close',

  map: 'What can reach what',
  mapHead: 'Known holes stand here only when they are critical or high and a fix is out.',
  mapTap: 'Tap a row to see whether we looked for them.',
  leadsTo: 'leads to',
  // Where the program behind a port, or what a site is passed on to, should stand.
  missing: { program: 'program not read', target: 'target not read' },
  // Before the ports of a group that have none, where they stand together.
  noPrograms: 'Program not read:',
  maybeMore: 'Some may be missing.',
  // Of what is shown with a shorter name.
  wholeName: 'Whole name',
  // When Senn itself has shortened one of them, nobody knows here what the whole one is.
  shortenedName: 'Name, shortened',
  address: 'Address',
  restsOn: 'We know this from',
  notRead: 'What we did not read',
  holes: 'known holes: {counts}',
  // When nobody looked into some of the images behind the row, or not into all of its one image.
  holesAtLeast: 'known holes: at least {counts}',
  // The answer to them, beside the numbers.
  holesAnswer: '({answer})',
  holesAnswerOf: '({count} of {all} answered)',
  // The same for the row, as long as not everything about it has an answer.
  statusOf: '{count} of {all} answered',
  // Beside known holes that have their own answer.
  statusOther: { one: '1 other finding: {status}', many: '{count} other findings: {status}' },
  holeCounts: { critical: '{count}\u00a0critical', high: '{count}\u00a0high' },
  holesNotChecked: 'holes not checked',
  // Some of the images were, or some of the one image, and nothing was found there.
  holesNotAllChecked: 'holes not all checked',
  knownHoles: 'Known holes',
  holesFound: '{counts}, with a fix.',
  // A row can lead to several containers. Its numbers are those of one image.
  holesFoundMany: '{counts}, with a fix, in the worst of the images behind it.',
  // Not all of its image was looked into, or not all of its images.
  holesFoundAtLeast: 'At least {counts}, with a fix, in what we looked into.',
  holesFoundAtLeastMany: 'At least {counts}, with a fix, in the worst of the images that we looked into.',
  // Then the numbers have no link.
  holesUnnamed: 'No finding under “Known holes with a fix” names this row.',
  noHoles: 'We looked for critical and high holes with a fix, and found none.',
  noHolesInPart: 'In what we looked into, we found no critical or high hole with a fix.',
  holesOnlyImages: 'We look for known holes only in the images of Docker containers.',
  holesNobody: 'Nobody looked for known holes here.',
  holesNoProgram: 'We did not read what is behind this port, so we did not look for known holes here.',
  youSaid: 'You said on {when}: {answer}, “{why}”.',
  youSaidOnly: 'You said on {when}: {answer}.',
  // What was answered after the visit that the file is from.
  countsLater: 'It counts from the next visit on.',
  tookBack: 'You took this answer back on {when}. The next visit asks again.',
  youSaidHere: 'You said just now: {answer}, “{why}”.',
  asksYou: 'asks you',
  asksYouMany: 'asks you: {count}',
  emptyGroup: 'We saw none.',
  // The same, when a doubt about every group stands above the map.
  cannotSay: 'We cannot say.',

  blind: 'What we could not see',

  months: ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'],
  when: '{day} {month} {year}',
  whenTime: '{day} {month} {year}, {time} UTC',

  noScript: 'This page needs JavaScript, and it is turned off here.',
  // When the file ends too early, or its script changed on the way.
  cutOff: 'This page did not arrive whole. Get it again.',
  tooOld: 'This page did not start. This browser may be too old for it: it needs Safari 16.4, Firefox 125, Chrome 93 or something newer.',
  broken: 'This page cannot show the data file.',
  brokenWhy: {
    // The name is not said, because it is from the address, and anybody can write a link.
    missing: 'There is no example with this name.',
    empty: 'There is none in this page yet.',
    before: 'Something stands before this page in the file, such as a line that the server prints when you log in. So the page shows nothing. Stop the server from printing it, and get the page again.',
    format: 'It is not a {format} file.',
    field: 'A field is missing or not as it should be: {field}',
    size: 'It is too big. This page shows files of up to {characters} characters and {values} values.',
    mistake: 'The page made a mistake while it showed the file.',
  },
} as const;

// The names of the {slots} in a text.
type Slot<T extends string> = T extends `${string}{${infer Name}}${infer Rest}` ? Name | Slot<Rest> : never;

// What is not the page's own words. It never stands bare in a sentence: Say.svelte gives it an element of its own.
const foreign = ['name', 'why', 'covers', 'until', 'field'] as const;
type Foreign = typeof foreign[number];
// Only what an answer is for, and until when, are sentences of the file. They can hold names.
type Filling<S extends string> = S extends 'covers' | 'until' ? Sentence : string | number;
type Slots<T extends string> = { readonly [S in Slot<T>]: Filling<S> };
type OnlyOurs<T extends string> = [Extract<Slot<T>, Foreign>] extends [never] ? T : never;

export interface Phrase {
  text: string;
  slots: ReadonlyMap<string, Sentence | number>;
}
export const phrase = <T extends string>(text: T, slots: Slots<T>): Phrase => ({ text, slots: new Map<string, Sentence | number>(Object.entries<Sentence | number>(slots)) });

// A sentence in its pieces. `slot` is the name of what was filled in, when it is not the page's own.
export const pieces = ({ text, slots }: Phrase): { text: Sentence; slot: Foreign | null }[] =>
  text.split(/\{(\w+)\}/).map((piece, i) => {
    if (i % 2 === 0) {
      return { text: piece, slot: null };
    }
    const filling = slots.get(piece) ?? `{${piece}}`;
    return { text: typeof filling === 'number' ? String(filling) : filling, slot: foreign.find(one => one === piece) ?? null };
  });

// As one text, for a sentence that holds nothing but the page's own words, numbers and dates.
export const say = <T extends string>(text: OnlyOurs<T>, slots: Slots<T>): string => pieces(phrase<T>(text, slots)).map(piece => asText(piece.text)).join('');
