// How data gets into a built page. test/block.json is also read by the tests of Senn, whose C# has to write the same. npm test
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { blockOf, place, putData } from '../block.ts';
import { file, names, text } from './files.ts';

interface Case { what: string; data: unknown; block: string }
const cases = JSON.parse(text('test/block.json')) as Case[];

test('the block of each case is the one in the shared file, sign for sign', () => {
  for (const { what, data, block } of cases) {
    assert.equal(blockOf(data), block, what);
    assert.deepEqual(JSON.parse(block), data, what);
  }
});

test('the shared file has everything that two languages could write in two ways', () => {
  const all = cases.map(({ data }) => blockOf(data)).join('\n');
  for (const sign of ['\\u003c/script\\u003e', '\\u003c!--', '\\u0026', '\\u2028', '\\u2029', '+', "'", '\\u00fc', '\\ud83d\\ude00', '~', '\\u007f', '\\u00a0', '\\ue000', '\\uffff', '\\u001f']) {
    assert.ok(all.includes(sign), JSON.stringify(sign));
  }
  // It is plain ASCII, so that no editor changes a sign that nobody sees.
  assert.match(text('test/block.json'), /^[\n -~]+$/);
});

test('no data can end the block, and what comes out is what went in', () => {
  for (const name of names) {
    const block = blockOf(file(name));
    // Plain ASCII, so that no program between Senn and the browser can read it in another way.
    assert.match(block, /^[ -~]+$/);
    assert.doesNotMatch(block, /[<>&]/);
    assert.deepEqual(JSON.parse(block), file(name));
  }
});

test('the data goes to its one place, and a page without it or with two is refused', () => {
  const page = `<p>before</p>${place}<p>after</p>`;
  // "$&" and the like mean something to String.replace.
  assert.equal(putData(page, ['$&', "$'", place]), `<p>before</p><script type="application/json" id="files">["$\\u0026","$'","\\u003cscript type=\\"application/json\\" id=\\"files\\"\\u003e\\u003c/script\\u003e"]</script><p>after</p>`);
  for (const wrong of ['', page + place, putData(page, null)]) {
    assert.throws(() => putData(wrong, null), /once/);
  }
});
