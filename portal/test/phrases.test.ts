// What a person wrote, in the sentences of the page. npm test
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { saidBefore, saidHere, saidThen } from '../src/phrases.ts';
import { asText } from '../src/sentence.ts';
import { pieces } from '../src/words.ts';
import type { Phrase } from '../src/words.ts';

const shown = (phrase: Phrase): string => pieces(phrase).map(piece => asText(piece.text)).join('');
const at = { year: 2030, month: 3, day: 5, time: null };

test('after own words that end a sentence themselves, no second full stop comes, and the words stay as they are', () => {
  for (const [why, end] of [
    ['only for my own monitoring', '.'], ['It is only for my own monitoring.', ''], ['Why not?', ''], ['Leave it!', ''], ['I do not know...', ''],
    // The end of the words counts, and not a sign in the middle or a blank at the end.
    ['see docs.example.org', '.'], ['Yes. It is mine', '.'], ['It is mine. ', ''], ['(it is mine.)', '.'],
  ] as const) {
    const then = { says: 'not_intended', why, at, covers: null, until: null } as const;
    assert.equal(shown(saidHere({ says: 'not_intended', why })), `You said just now: not intended, “${why}”${end}`);
    assert.equal(shown(saidThen(then)), `You said on 5 March 2030: not intended, “${why}”${end}`);
    for (const kind of ['image', 'container']) {
      const before = shown(saidBefore({ ...then, changed: 'It changed.', then: { name: 'shop', appKind: null, kind } }));
      assert.ok(before.endsWith(`: “${why}”${end}`), before);
    }
  }
  // Without own words the sentence is the page's, and ends as always.
  assert.equal(shown(saidThen({ says: 'intended', why: null, at, covers: null, until: null })), 'You said on 5 March 2030: intended.');
});
