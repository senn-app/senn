// The page's own sentences with something filled in.
import { noName } from './ids.ts';
import type { Answer, Day, EarlierAnswer, KnownHoles, Later } from './read.ts';
import type { Given } from './state.ts';
import { phrase, say, words } from './words.ts';
import type { Phrase } from './words.ts';

export const when = ({ year, month, day, time }: Day): string => {
  const date = { year, month: words.months[month - 1] ?? month, day };
  return time ? say(words.whenTime, { ...date, time }) : say(words.when, date);
};

// A person's own words stand in quotation marks, as they are. When they end a sentence themselves, no second full stop comes after.
const withWhy = (said: Phrase, why: string): Phrase => /[.?!]\s*$/.test(why) ? { ...said, text: said.text.replace(/\.$/, '') } : said;

export const saidThen = ({ says, why, at }: Answer): Phrase => {
  const slots = { when: when(at), answer: words.answerInText[says] };
  return why ? withWhy(phrase(words.youSaid, { ...slots, why }), why) : phrase(words.youSaidOnly, slots);
};
export const tookBack = ({ at }: Later): Phrase => phrase(words.tookBack, { when: when(at) });
export const saidHere = ({ says, why }: Given): Phrase => withWhy(phrase(words.youSaidHere, { answer: words.answerInText[says], why }), why);
export const saidBefore = (earlier: EarlierAnswer): Phrase => {
  const { says, why, at, then } = earlier;
  if (then === null) {
    return saidThen(earlier);
  }
  const slots = { name: then.name, when: when(at), answer: words.answerInText[says] };
  const [full, only] = then.kind === 'image' ? [words.imageSaid, words.imageSaidOnly] as const : [words.beforeSaid, words.beforeSaidOnly] as const;
  const said = why ? withWhy(phrase(full, { ...slots, why }), why) : phrase(only, slots);
  // Senn's words for a name that it could not read are part of the sentence.
  if (then.appKind === noName) {
    return { ...said, text: said.text.replace('{name}', then.name) };
  }
  // The kind of an app is no part of its name.
  return then.appKind === null ? said : { ...said, text: said.text.replace('{name}', `{name} (${then.appKind})`) };
};

// The two numbers stay two, and one that is 0 is left out. null means: we looked, and both are 0.
export const holeCounts = ({ critical, high }: KnownHoles): string | null => {
  const counts = [
    critical > 0 && say(words.holeCounts.critical, { count: critical }),
    high > 0 && say(words.holeCounts.high, { count: high }),
  ].filter(one => one !== false);
  return counts.length > 0 ? counts.join(', ') : null;
};

// Words of the page that stand where a name can stand too. A name with one of them in it is marked as a name, and so is every
// name with a blank in it: it could be a sentence.
const plain = (text: string): string => text.normalize('NFKC').toLowerCase().replace(/[^\p{L}]+/gu, ' ').trim();
const ours = [...Object.values(words.missing), words.asksYou, words.holesNotChecked, words.holesNotAllChecked, words.knownHoles, words.notKnown, words.maybeMore, ...Object.values(words.answerInText)].map(plain);
export const isMarked = (name: string): boolean => {
  if (name.includes(' ')) {
    return true;
  }
  const said = plain(name);
  return ours.some(word => said.includes(word));
};
// For the title of the tab, which holds nothing but text.
export const nameAsText = (name: string): string => isMarked(name) ? `“${name}”` : name;
