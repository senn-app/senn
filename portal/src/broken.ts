// Why there is nothing to show: the file is not right, or there is none with that name.
import type { Problem } from './read.ts';
import { limits } from './read.ts';
import { phrase, words } from './words.ts';
import type { Phrase } from './words.ts';

export type Broken = Problem | { why: 'missing' } | { why: 'empty' } | { why: 'before' } | { why: 'mistake' };

export const brokenWhy = (broken: Broken): Phrase => {
  switch (broken.why) {
    case 'missing':
      return phrase(words.brokenWhy.missing, {});
    case 'empty':
      return phrase(words.brokenWhy.empty, {});
    case 'before':
      return phrase(words.brokenWhy.before, {});
    case 'format':
      return phrase(words.brokenWhy.format, { format: broken.format });
    case 'field':
      return phrase(words.brokenWhy.field, { field: broken.field });
    case 'size':
      return phrase(words.brokenWhy.size, { characters: limits.characters.toLocaleString('en'), values: limits.values.toLocaleString('en') });
    case 'mistake':
      return phrase(words.brokenWhy.mistake, {});
  }
};
