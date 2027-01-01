// A sentence of Senn as the page works with it. One without a name from the machine is a text. One with names is in pieces, and
// each piece that is not Senn's own words says so, so that Text.svelte can set it apart.
export type Sentence = string | readonly Piece[];
export type Piece = string | Marked;
export interface Marked {
  // "name", or "unsplit" for a whole sentence in which Senn could not tell the names from its words. Another kind is as foreign.
  kind: string;
  text: string;
}

export const piecesOf = (sentence: Sentence): readonly Piece[] => typeof sentence === 'string' ? [sentence] : sentence;

// The signs at the start of a text that belong to the name before it, such as a full stop. They stay on its line. The
// quotation mark is written as a code, because a pattern goes into the page as it is, and the page is plain ASCII.
export const signsBehind = (text: Sentence | Piece | undefined): string => typeof text === 'string' ? /^[.,;:!?)\]\u201d]+/.exec(text)?.[0] ?? '' : '';

// And those at the end of a text that belong to the name behind it.
export const signsBefore = (text: Sentence | Piece | undefined): string => typeof text === 'string' ? /[([\u201c]+$/.exec(text)?.[0] ?? '' : '';

// The same signs in one text. Only to measure it: on the page the names would stand bare.
export const asText = (sentence: Sentence): string => piecesOf(sentence).map(piece => typeof piece === 'string' ? piece : piece.text).join('');

// Two sentences are the same when their names stand in the same places too.
export const isSameText = (one: Sentence | null, other: Sentence | null): boolean => JSON.stringify(one) === JSON.stringify(other);
export const hasText = (all: readonly Sentence[], one: Sentence): boolean => all.some(other => isSameText(one, other));
