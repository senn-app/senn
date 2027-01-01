// What the card that asks can draw. It draws only what the file says, and nothing when that is not sure.
import type { Named } from './ids.ts';
import type { Finding, Row, View } from './read.ts';
import { asText, hasText } from './sentence.ts';
import type { Sentence } from './sentence.ts';

export interface Drawn {
  // The heading that the rows stand under: where something can come from.
  from: Sentence;
  // It stands above the drawing, and not at its left.
  isLong: boolean;
  rows: Row[];
  // What is in doubt about where they lead to. Two of them can lead to the same place.
  doubts: Sentence[];
  // The name of what was behind the port before.
  then: Named | null;
}

// At the left of the drawing is only a narrow column. A title up to "From the private network" fits there in a few lines.
const longest = 'From the private network'.length;

export const drawn = (view: View, question: Finding): Drawn | null => {
  const rows = question.places.flatMap(({ index }) => view.rows[index] ?? []);
  const group = view.groups.find(one => rows.every(row => one.rows.includes(row)));
  const part = group?.parts.find(one => rows.every(row => one.rows.includes(row)));
  // What was not checked this time may have changed, and rows under two headings have no one place to come from.
  if (rows.length === 0 || !group || !part || question.notChecked !== null || (question.reach !== null && question.reach.group !== group.key)) {
    return null;
  }
  // A box has room for one name behind it.
  if (rows.some(row => row.leadsTo.length > 1)) {
    return null;
  }
  const [only] = rows;
  const then = question.earlier?.then ?? null;
  // Only a program or a container stands where the drawing puts it. Of an image, words say it.
  const fits = rows.length === 1 && only?.port && then !== null && (then.kind === 'process' || then.kind === 'container');
  const doubts = rows.flatMap(row => row.aboutTargets).filter((one, i, all) => !hasText(all.slice(0, i), one));
  return { from: part.title, isLong: asText(part.title).length > longest, rows, doubts, then: fits ? then : null };
};
