// Puts the page into a single HTML file that opens without a server:
//   node build.ts                the page with every data file, in dist/portal.html
//   node build.ts one-question   the page with only this data file, in dist/one-question.html
//   node build.ts --own          the page for somebody's own server, in built/own-server.html. It has no data yet: Senn puts it in
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { build, transform } from 'esbuild';
import type { Plugin } from 'esbuild';
import { compile, parse } from 'svelte/compiler';
import { place, putData } from './block.ts';
import { ownWords } from './src/own-words.ts';
import { words } from './src/words.ts';

const portal = import.meta.dirname;

export const dataFiles = (): string[] =>
  readdirSync(join(portal, 'data')).filter(file => file.endsWith('.json')).map(file => file.slice(0, -'.json'.length)).sort();

// Svelte can make HTML from a text, and an element can carry a style of its own. The page does neither, so a component with
// one of them is not built. The rule in index.html would stop both too, but only in the browser of the reader.
export const notAllowed = (source: string): string | null => {
  const look = (node: unknown): string | null => {
    if (typeof node !== 'object' || node === null) {
      return null;
    }
    const { type, name } = node as { type?: unknown; name?: unknown };
    if (type === 'HtmlTag') {
      return '{@html} makes HTML from a text';
    }
    if (type === 'Attribute' && typeof name === 'string' && /^(style|srcdoc|(inner|outer)HTML|on.*)$/i.test(name) && !isHandler(node)) {
      return `the attribute ${name} is not allowed`;
    }
    if (type === 'BindDirective' && typeof name === 'string' && /HTML$/.test(name)) {
      return `bind:${name} makes HTML from a text`;
    }
    if (type === 'SpreadAttribute') {
      return 'attributes have to stand there by name';
    }
    return Object.values(node).reduce((found: string | null, inner) => found ?? look(inner), null);
  };
  const { fragment, css, options } = parse(source, { modern: true });
  if (css !== null || options?.css !== undefined) {
    return 'a component has no style of its own: it stands in style.css';
  }
  return look(fragment);
};
// onclick={...} is a function for Svelte. onclick="..." would be a script in a text.
const isHandler = (node: object): boolean => {
  const { name, value } = node as { name: string; value?: { type?: string } };
  return /^on/.test(name) && value?.type === 'ExpressionTag';
};

const svelte: Plugin = {
  name: 'svelte',
  setup: ({ onLoad, onResolve }) => {
    // Svelte asks this package whether it is being developed with. As constants, esbuild can leave out what is only for that.
    onResolve({ filter: /^esm-env$/ }, () => ({ path: 'esm-env', namespace: 'constants' }));
    onLoad({ filter: /.*/, namespace: 'constants' }, () => ({ contents: 'export const BROWSER = true; export const DEV = false; export const NODE = false;' }));
    onLoad({ filter: /\.svelte$/ }, ({ path }) => {
      const source = readFileSync(path, 'utf8');
      const refused = notAllowed(source);
      if (refused !== null) {
        return { errors: [{ text: refused, location: { file: path } }] };
      }
      // "tree" makes the elements one by one. The other way makes them from a text, and needs an exception to the page's rule.
      const { js, warnings } = compile(source, { filename: path, generate: 'client', fragments: 'tree', css: 'external' });
      return {
        contents: js.code,
        errors: warnings.map(({ message, start }) => ({ text: message, location: { file: path, line: start?.line ?? 1, column: start?.column ?? 0 } })),
      };
    });
  },
};

// The licence of a file that is not ours and is in the page: of a package it stands in the package, and of a font beside it.
// Without one the page is not built. null means: the file is ours.
export const licenceOf = (file: string): string | null => {
  const inPackage = /^(?:.*\/)?node_modules\/(?:@[^/]+\/)?[^/]+/.exec(file)?.[0];
  const [licence] = inPackage !== undefined
    ? readdirSync(join(portal, inPackage)).filter(name => /^licen[cs]e(\.\w+)?$/i.test(name)).map(name => `${inPackage}/${name}`)
    : file.endsWith('.woff2') ? [file.replace(/\.woff2$/, '-LICENSE.txt')].filter(name => existsSync(join(portal, name))) : [null];
  if (licence === undefined || (licence !== null && readFileSync(join(portal, licence), 'utf8').trim() === '')) {
    throw new Error(`There is no licence for ${file}`);
  }
  return licence;
};

// A text between two tags. Each sign that HTML reads in another way, or that is not in ASCII, is its number.
export const asHtml = (text: string): string => text.replace(/[<>&]|[^\n -~]/gu, sign => `&#x${(sign.codePointAt(0) ?? 0).toString(16)};`);

// What stands in the page as a comment ends where a browser says so, and these texts must not end it early.
export const comment = (text: string): string => {
  if (/<!--|--!?>/.test(text)) {
    throw new Error('This text cannot stand in a comment');
  }
  return `<!--\n${text}\n-->`;
};

// A script or a style sheet with everything it imports, as one text, and the files that are in it.
const bundle = async (file: string): Promise<{ text: string; from: string[] }> => {
  const { outputFiles: [output], metafile } = await build({
    absWorkingDir: portal,
    entryPoints: [file],
    bundle: true,
    write: false,
    metafile: true,
    format: 'iife',
    target: 'es2024',
    charset: 'ascii',
    conditions: ['svelte', 'browser', 'production'],
    // Svelte would ask the browser for a way around the page's rule here. It has no use for it, so it does not ask.
    define: { 'globalThis.window.trustedTypes': 'undefined' },
    plugins: [svelte],
    minify: true,
    loader: { '.woff2': 'dataurl' },
    logLevel: 'warning',
  });
  if (!output) {
    throw new Error(`Nothing came out of ${file}`);
  }
  const from = Object.keys(metafile.inputs).sort();
  if (!file.endsWith('.ts')) {
    return { text: output.text, from };
  }
  // The constants above are in place now, and a second look finds what can never run.
  const { code } = await transform(output.text, { minify: true, target: 'es2024', charset: 'ascii' });
  return { text: code, from };
};

// The small script for when the big one does not run.
const tooOld = async (): Promise<string> => {
  const { code } = await transform(readFileSync(join(portal, 'src/too-old.ts'), 'utf8'), {
    loader: 'ts', format: 'iife', target: 'es5', minify: true, define: { tooOld: JSON.stringify(words.tooOld), cutOff: JSON.stringify(words.cutOff) },
  });
  return code;
};

const picture = (file: string): string => `data:image/svg+xml;base64,${readFileSync(join(portal, file), 'base64')}`;

// The rule of the page lets a script or a style run only when it has exactly this text.
const hash = (text: string): string => `'sha256-${createHash('sha256').update(text).digest('base64')}'`;

const inside = (tag: 'script' | 'style', text: string): string => {
  if (text.toLowerCase().includes(`</${tag}`)) {
    throw new Error(`</${tag} inside`);
  }
  return text;
};

// A page with everything in it but the data.
const emptyPage = async (html: string, start: string): Promise<string> => {
  const [scripts, styles] = [await bundle(start), await bundle('style.css')];
  const script = inside('script', `\n${scripts.text}`);
  const small = inside('script', `\n${await tooOld()}`);
  const style = inside('style', `\n${styles.text}`);
  const licences = [...new Set([...scripts.from, ...styles.from].flatMap(file => licenceOf(file) ?? []))];

  let page = readFileSync(join(portal, html), 'utf8');
  const put = (what: string, by: string): void => {
    if (page.split(what).length !== 2) {
      throw new Error(`${html} has to hold this once: ${what}`);
    }
    page = page.replace(what, () => by);
  };
  put('script-src {scripts}', `script-src ${hash(small)} ${hash(script)}`);
  put('style-src {style}', `style-src ${hash(style)}`);
  put('href="favicon.svg"', `href="${picture('favicon.svg')}"`);
  put('src="logo.svg"', `src="${picture('logo.svg')}"`);
  if (page.includes('{noscript}')) {
    put('{noscript}', asHtml(words.noScript));
  }
  if (page.includes('{preview}')) {
    put('{preview}', asHtml(ownWords.preview));
  }
  put('<link rel="stylesheet" href="style.css">', `<style>${style}</style>`);
  put('<!-- licences -->', comment(licences.map(name => `${name}\n\n${readFileSync(join(portal, name), 'utf8').trim()}`).join('\n\n\n')));
  put('<script src="too-old.ts"></script>', `<script>${small}</script>`);
  put('<script src="start.ts"></script>', `<script>${script}</script>`);
  if (page.split(place).length !== 2) {
    throw new Error(`${html} has to hold the place for the data once`);
  }
  // Windows PowerShell reads what a server sends in an old code page. One sign that changes on the way changes its script, and the rule
  // of the page then stops that script. The licences count too, because in a comment a sign cannot be written in another way.
  const [other] = page.match(/[^\t\n -~]/u) ?? [];
  if (other !== undefined) {
    throw new Error(`${html} would not be plain ASCII: ${JSON.stringify(other)} is in it`);
  }
  return page;
};

// The example. `more` is for the tests: data files that are not in data/, by name.
// The data goes in last, so that nothing in it is ever taken for a place to fill.
export const buildPage = async (names: string[], more: Record<string, unknown> = {}): Promise<string> =>
  putData(await emptyPage('index.html', 'src/main.ts'), { ...Object.fromEntries(names.map((name): [string, unknown] =>
    [name, JSON.parse(readFileSync(join(portal, 'data', `${name}.json`), 'utf8'))])), ...more });

// The page for somebody's own server, without data.
export const ownPage = 'built/own-server.html';
export const buildOwn = (): Promise<string> => emptyPage('own.html', 'src/own.ts');

const write = (file: string, page: string): void => {
  const out = join(portal, file);
  mkdirSync(dirname(out), { recursive: true });
  writeFileSync(out, page);
  console.log(out);
};

if (import.meta.main) {
  const [name] = process.argv.slice(2);
  const all = dataFiles();
  if (name === '--own') {
    write(ownPage, await buildOwn());
  } else if (name !== undefined && !all.includes(name)) {
    console.error(`node build.ts [--own | DATA], where DATA is one of: ${all.join(', ')}`);
    process.exit(2);
  } else {
    write(`dist/${name ?? 'portal'}.html`, await buildPage(name === undefined ? all : [name]));
  }
}
