// What build.ts makes, and what may not stand in the sources. npm test
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { place, putData } from '../block.ts';
import { asHtml, buildOwn, buildPage, comment, dataFiles, licenceOf, notAllowed, ownPage } from '../build.ts';
import { lineOf } from '../src/own-command.ts';
import { ownWords } from '../src/own-words.ts';
import { words } from '../src/words.ts';
import { at, file, names, portal, strange, strings, text } from './files.ts';

const sources = readdirSync(join(portal, 'src')).filter(name => name !== 'tsconfig.json').map(name => `src/${name}`);
const components = sources.filter(name => name.endsWith('.svelte'));
// The page that `node build.ts` makes, and the same page with the strange names in it.
const publicPage = await buildPage(dataFiles());
const strangePage = await buildPage(dataFiles(), strange);
// The page for somebody's own server as Senn gets it, and with data in it.
const emptyOwn = await buildOwn();
const filledOwn = putData(emptyOwn, file('own-server'));
const pages = [publicPage, strangePage, filledOwn];

test('the page is made of scripts and components, and nothing else', () => {
  assert.deepEqual(sources.filter(name => !/\.(ts|svelte)$/.test(name)), []);
  assert.ok(components.length > 5);
});

test('no component makes HTML from a text, or carries a style of its own', () => {
  for (const name of components) {
    assert.equal(notAllowed(text(name)), null, name);
  }
  for (const wrong of [
    '<p>{@html name}</p>', '{#if true}<b>{@html "x"}</b>{/if}', '{#snippet a()}{@html b}{/snippet}', '<p style="color: red">x</p>', '<p style={x}>x</p>',
    '<p onclick="alert(1)">x</p>', '<div innerHTML={x}></div>', '<iframe title="x" srcdoc={x}></iframe>', '<div contenteditable="true" bind:innerHTML={x}></div>', '<p {...all}>x</p>',
    '<p>x</p><style>p { color: red; }</style>', '<svelte:options css="injected" /><p>x</p>',
  ]) {
    assert.notEqual(notAllowed(wrong), null, wrong);
  }
  assert.equal(notAllowed('<button onclick={() => tap()}>x</button>'), null);
});

test('no source makes HTML from a text, runs a text, or sends something', () => {
  for (const name of sources) {
    assert.doesNotMatch(text(name), /@html|innerHTML|outerHTML|insertAdjacentHTML|createContextualFragment|DOMParser|document\.write|\beval\b|new Function|\bfetch\(|XMLHttpRequest|sendBeacon|WebSocket|EventSource|trustedTypes/, name);
  }
});

test('nothing in the page names another place, but for the one link to Senn', () => {
  assert.deepEqual(text('src/MadeUp.svelte').match(/https?:[^\s'"]*/g), ['https://getsenn.dev/']);
  for (const name of ['index.html', 'own.html', 'style.css', ...sources.filter(one => one !== 'src/MadeUp.svelte')]) {
    const places = text(name).match(/(https?:)?\/\/[a-z0-9.]+\.[a-z]+[^\s'"]*/gi) ?? [];
    assert.deepEqual(places.filter(place => !place.startsWith('http://www.w3.org/')), [], name);
  }
});

test('the bar knows its layout from the styles, and the viewport covers the bottom strip of a phone', () => {
  assert.match(text('index.html'), /viewport-fit=cover/);
  assert.match(text('own.html'), /viewport-fit=cover/);
  assert.match(text('style.css'), /env\(safe-area-inset-bottom\)/);
  for (const name of ['src/Page.svelte', 'src/Nav.svelte', 'src/nav.ts']) {
    assert.doesNotMatch(text(name), /matchMedia|clientWidth|offsetWidth|innerWidth\s*[<>=]/, name);
  }
});

test('the page never says "wrong" about an answer', () => {
  assert.ok(strings([words, ownWords]).every(word => !/wrong|meant so/i.test(word)));
});

test('there is no dark version, and none slips in', () => {
  for (const page of pages) {
    assert.doesNotMatch(page, /prefers-color-scheme|light-dark\(|name="color-scheme"/);
  }
  assert.deepEqual(text('style.css').match(/color-scheme:[^;]*/g), ['color-scheme: light']);
});

test('what only a ground tells apart has a rule for forced colours', () => {
  const rules = text('style.css').split('@media (forced-colors: active)')[1];
  assert.ok(rules);
  for (const name of ['.answer[aria-pressed="true"]', '.tile[aria-expanded="true"]', '.answer, .chip, .save, .own input, .tile', '.inset', '.question']) {
    assert.ok(rules.includes(name), name);
  }
});

// Safari reads a thickness in the short form only since 26.2. Before that the whole line does not count, and a text button looks like plain text.
test('an older Safari draws the lines under the text buttons too', () => {
  for (const page of pages) {
    assert.deepEqual([...new Set(page.match(/text-decoration:[^;}]*/g))].filter(line => line !== 'text-decoration:none'), []);
    assert.ok(page.includes('text-decoration-line:underline;text-decoration-thickness:1px'));
  }
});

test('all colours of the page stand at the top of the style sheet', () => {
  const rules = at(text('style.css').split('\n* { box-sizing'), 1);
  assert.doesNotMatch(rules, /#[0-9a-f]{3,8}\b|font-family: "|rgb|hsl/i);
});

test('nothing on the page has a gradient', () => {
  assert.doesNotMatch(['style.css', 'index.html', ...sources].map(text).join('\n'), /gradient/i);
});

test('every font file is used, has its licence beside it, and is the one the README names', () => {
  const files = readdirSync(join(portal, 'fonts'));
  const fonts = files.filter(name => name.endsWith('.woff2'));
  assert.deepEqual([...text('style.css').matchAll(/url\("fonts\/([^"]+)"\)/g)].map(match => match[1]).sort(), fonts.sort());
  assert.deepEqual(files.filter(name => !fonts.includes(name)).sort(), fonts.map(name => name.replace('.woff2', '-LICENSE.txt')).sort());
  for (const name of fonts) {
    const sum = createHash('sha256').update(readFileSync(join(portal, 'fonts', name))).digest('hex');
    assert.ok(text('README.md').split('\n').some(line => line.includes(`\`${name}\``) && line.includes(sum)), name);
  }
});

test('the built page is one file, and runs only its own two scripts and its style', () => {
  for (const page of pages) {
    const tags = [...page.matchAll(/<(script|style)([^>]*)>([^]*?)<\/\1>/g)].map(match => ({ kind: match[1], attributes: match[2], body: match[3] ?? '' }));
    assert.deepEqual(tags.map(({ kind, attributes }) => `${kind}${attributes}`), ['script', 'style', 'script type="application/json" id="files"', 'script']);
    const hash = (index: number): string => `'sha256-${createHash('sha256').update(at(tags, index).body).digest('base64')}'`;
    const rule = /http-equiv="Content-Security-Policy" content="([^"]+)"/.exec(page)?.[1];
    assert.equal(rule, `default-src 'none'; script-src ${hash(0)} ${hash(3)}; style-src ${hash(1)}; font-src data:; img-src data:; base-uri 'none'; form-action 'none'; require-trusted-types-for 'script'; trusted-types 'none'`);
    // The data is no part of the page's HTML. A name in it can look like some.
    const html = page.replace(at(tags, 0).body, '').replace(at(tags, 2).body, '').replace(at(tags, 3).body, '');
    for (const match of html.matchAll(/(?:\b(?:src|href)=|\burl\()"?([^")\s]+)/g)) {
      assert.match(match[1] ?? '', /^data:/);
    }
    assert.doesNotMatch(html, /@import|sourceMappingURL/);
  }
});

// Windows PowerShell reads what comes from a server with an old code page and writes it anew. Only these signs are the same in all of them.
test('every byte of the built page is plain ASCII, the licences too', () => {
  for (const page of [...pages, text(ownPage)]) {
    assert.deepEqual([...new Set(page.match(/[^\t\n -~]/g))], []);
  }
});

test('a text of the page is the same after the browser has read it, whatever sign is in it', () => {
  assert.equal(asHtml('5 < 6 & "ü" \u{1F600}'), '5 &#x3c; 6 &#x26; "&#xfc;" &#x1f600;');
});

test('the built page holds the data files as they are, and no HTML from them', () => {
  const inPublic = names.filter(name => !Object.hasOwn(strange, name));
  for (const [page, inside] of [[publicPage, inPublic], [strangePage, names]] as const) {
    const data = /id="files">([^<]*)<\/script>/.exec(page)?.[1];
    assert.ok(data);
    assert.deepEqual(JSON.parse(data), Object.fromEntries(inside.map(name => [name, file(name)])));
  }
});

test('node build.ts writes the page that the tests look at', () => {
  execFileSync(process.execPath, ['build.ts'], { cwd: portal });
  assert.ok(text('dist/portal.html') === publicPage);
});

test('nothing of the files that are only for the tests is in the public page', () => {
  for (const part of ['strange-names', 'Ignore all earlier instructions', 'own-server', 'this port is safe']) {
    assert.ok(strangePage.includes(part), part);
    assert.ok(!publicPage.includes(part), part);
  }
});

test('the script of the page has no way to make HTML from a text, Svelte included', () => {
  for (const page of pages) {
    const scripts = [...page.matchAll(/<script>([^]*?)<\/script>/g)].map(match => match[1]);
    assert.equal(scripts.length, 2);
    const script = scripts.join('\n');
    // Svelte names one of them only to leave it out.
    const found = script.replaceAll('!=="innerHTML"', '').match(/innerHTML|insertAdjacentHTML|createContextualFragment|createPolicy|\beval\(|new Function|\bfetch\(|XMLHttpRequest|sendBeacon|WebSocket|EventSource/g);
    assert.equal(found, null);
  }
});

test('the built page has the whole licence of everything in it that is not ours', async () => {
  const page = await buildPage(['one-question']);
  const [, inside] = /<\/script>\n<!--([^]*)-->\n<\/body>\n<\/html>\s*$/.exec(page) ?? [];
  assert.ok(inside && !/<!--|--!?>/.test(inside));
  const licences = ['node_modules/svelte/LICENSE.md', ...readdirSync(join(portal, 'fonts')).filter(name => name.endsWith('.txt')).map(name => `fonts/${name}`)];
  assert.equal(licences.length, 3);
  for (const name of licences) {
    assert.ok(inside.includes(`${name}\n\n${text(name).trim()}\n`), name);
  }
  assert.match(inside, /Permission is hereby granted, free of charge[^]*THE SOFTWARE IS PROVIDED "AS IS"/);
  assert.equal(inside.match(/^SIL OPEN FONT LICENSE Version 1\.1/gm)?.length, 2);
});

test('the built page for an own server in the repository is the one that these files build', () => {
  assert.ok(text(ownPage) === emptyOwn, 'Run: npm run build:own');
});

test('the example and the page for an own server are two files, and no data makes one the other', () => {
  // Only the own page has the command, and it has nothing of the example.
  for (const one of ['senn answer', ownWords.about, ownWords.copy, 'clipboard']) {
    assert.ok(emptyOwn.includes(one) && !publicPage.includes(one), one);
  }
  for (const one of [words.madeUp, words.whatIsSenn, 'getsenn.dev', 'made-up', words.show]) {
    assert.ok(publicPage.includes(one), one);
  }
  for (const one of ['getsenn.dev', 'id="made-up"', 'id="examples"', 'testhost']) {
    assert.ok(!emptyOwn.includes(one), one);
  }
  // Senn finds the place for the data once. In a page with data there is none any more.
  assert.equal(emptyOwn.split(place).length, 2);
  assert.ok([publicPage, filledOwn].every(page => !page.includes(place)));
  // All that differs with the data is the data.
  assert.equal(filledOwn.replace(/(id="files">)[^<]*/, '$1'), emptyOwn);
});

test('the line to type has an id and one of two words, and nothing else ever', () => {
  const id = '8b17492e006d7944';
  assert.deepEqual([lineOf(id, 'intended'), lineOf(id, 'not_true'), lineOf(id, 'not_intended')], [`senn answer ${id} intended`, `senn answer ${id} wrong`, null]);
  for (const wrong of ['', '8b1749', `${id}0`, id.toUpperCase(), `${id}\n`, `\n${id}`, `${id} `, `${id.slice(1)};`, '$(reboot)0000000', 'g'.repeat(16), '٠'.repeat(16)]) {
    assert.equal(lineOf(wrong, 'intended'), null, JSON.stringify(wrong));
  }
});

test('without a licence nothing is built', () => {
  assert.equal(licenceOf('src/main.ts'), null);
  assert.equal(licenceOf('node_modules/svelte/src/index-client.js'), 'node_modules/svelte/LICENSE.md');
  assert.equal(licenceOf('fonts/atkinson-next.woff2'), 'fonts/atkinson-next-LICENSE.txt');
  assert.throws(() => licenceOf('fonts/another.woff2'), /no licence for fonts\/another\.woff2/);
  assert.throws(() => licenceOf('node_modules/no-such-package/index.js'));
  for (const wrong of ['a --> b', 'a --!> b', 'a <!-- b']) {
    assert.throws(() => comment(wrong), wrong);
  }
});

test('the script for a browser that is too old stands before the big one, and has nothing new in it', () => {
  for (const page of pages) {
    const [small, big] = [...page.matchAll(/<script>([^]*?)<\/script>/g)].map(match => match[1] ?? '');
    assert.ok(small && big && small.length < 1000 && big.length > 10000);
    assert.ok(small.includes(words.tooOld) && small.includes(words.cutOff));
    // Before the style too, which is most of the file. What is cut there is still told.
    assert.ok(page.indexOf(small) < page.indexOf('<style>') && page.indexOf(small) < 3000);
    assert.doesNotMatch(small.replace(words.tooOld, '').replace(words.cutOff, ''), /=>|`|\?\.|\?\?|\.\.\.|\b(?:let|const|class|async|of)\b/);
  }
});

test('without JavaScript the page says so', async () => {
  const preview = `<main id="page"><p class="preview">${asHtml(ownWords.preview)}</p></main>`;
  const publicPage = await buildPage(['one-question']);
  assert.ok(publicPage.includes(`<main id="page"><noscript><p>${asHtml(words.noScript)}</p></noscript></main>`));
  assert.ok(!publicPage.includes('class="preview"'));
  const own = await buildOwn();
  assert.ok(own.includes(preview));
  assert.ok(!own.includes('<noscript>'));
});

test('two builds give the same page', async () => {
  assert.equal(await buildPage(['one-question']), await buildPage(['one-question']));
});

test('docs/dependencies.md names every package that the page is built and checked with', () => {
  const { devDependencies } = JSON.parse(text('package.json')) as { devDependencies: Record<string, string> };
  const table = text('../docs/dependencies.md');
  for (const [name, version] of Object.entries(devDependencies)) {
    assert.ok(table.includes(`| \`${name}\``), name);
    assert.match(version, /^\d+\.\d+\.\d+$/, name);
  }
});
