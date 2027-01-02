// A sign that nobody sees, or that turns the others around, is shown as its code, such as U+202E.
// Otherwise one name could look like another.
const code = (sign: string): string => `U+${(sign.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}`;

// Everything but the plain space: control signs, marks for the direction, other spaces, and what has no width.
const unseen = /(?! )[\p{C}\p{Z}\p{Default_Ignorable_Code_Point}\u2800]/gu;

// Marks that combine with a letter, such as an accent, can stand on it by the hundred and cover the lines above. So of those in a row
// only as many stay as a word can need. We counted them in words of 17 scripts:
// - of marks that belong to no script, such as accents: 3, in old Greek and in Arabic with all its vowels
// - of the marks of a script itself: 3, and 4 leaves room for Hebrew as it is sung. In Burmese 6, in a word of every day
// - in Thai 2, a vowel sign and a tone (Lao can need 3, so it keeps 4)
// - the same mark twice in a row: never
// A few signs of Tibetan prayers have up to 8. Those are not names of programs, and they show codes.
const inARow = /\p{M}{2,}/gu;
const ofNoScript = /\p{Script=Inherited}/u;
const ofBurmese = /\p{Script=Myanmar}/u;
const ofThai = /\p{Script=Thai}/u;
const unpiled = (row: string): string => {
  let accents = 0;
  let before = '';
  return Array.from(row, (mark, i) => {
    const isAccent = ofNoScript.test(mark);
    accents += isAccent ? 1 : 0;
    const limit = ofThai.test(mark) ? 2 : ofBurmese.test(mark) ? 6 : 4;
    const isTooMuch = mark === before || accents > 3 || i >= limit;
    before = mark;
    return isTooMuch ? code(mark) : mark;
  }).join('');
};
export const visible = (text: string): string => text.replace(unseen, sign => code(sign)).replace(inARow, unpiled);

// A browser does not show a space at the end of a name, or a second one in a row.
export const visibleName = (name: string): string => visible(name).replace(/^ | $|(?<= ) /g, sign => code(sign));

// As long as Senn lets a name be in its sentences, with the sign for what is left out.
const longestName = 80;
const graphemes = new Intl.Segmenter('en', { granularity: 'grapheme' });
// A name that can be shown, cut when it is too long. It counts signs as a person sees them, and cuts neither one of them nor the
// code of a hidden one in half.
export const cutName = (name: string): string => {
  const shown = visibleName(name);
  if (shown.length <= longestName) {
    return shown;
  }
  let kept = '';
  // How long `kept` is, and what of it still fits before the "…".
  let count = 0;
  let fitting = '';
  // Every second piece is a code.
  for (const [i, piece] of shown.split(/(U\+[0-9A-F]{4,6})/).entries()) {
    for (const sign of i % 2 === 1 ? [piece] : Array.from(graphemes.segment(piece), one => one.segment)) {
      kept += sign;
      count += i % 2 === 1 ? sign.length : 1;
      if (count < longestName) {
        fitting = kept;
      } else if (count > longestName) {
        return `${fitting}…`;
      }
    }
  }
  return shown;
};

// What a person wrote stays as it was typed: line breaks, the joiners between letters or emoji, the signs that pick
// how the letter before them looks, and the letters inside a flag such as the one of Scotland. The rest is shown as its code.
const asTyped = /(\r?\n|[\u200c\u200d\ufe00-\ufe0f\u{e0100}-\u{e01ef}]|(?<=\u{1f3f4}[\u{e0020}-\u{e007f}]*)[\u{e0020}-\u{e007f}])/u;
// Every second piece is one of these signs.
export const ownWords = (text: string): string => text.split(asTyped).map((piece, i) => i % 2 === 1 ? piece : visible(piece)).join('');

// Something from a file that was refused can be of any length.
export const short = (text: string, most = 60): string => {
  const signs = [...visible(text)];
  return signs.length > most ? `${signs.slice(0, most).join('')}…` : signs.join('');
};
