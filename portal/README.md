# The portal page

`senn view --html` makes a page of your server: the questions that wait for you, a few numbers, and a map of what can reach what. This folder is where that page is built. How to get yours is in [docs/page.md](../docs/page.md).

![Sketch: your server with a wall around it. From anywhere, a line goes to port 9100 in the wall and on to nc. From the private network, a line goes to port 8443. Inside, away from the wall, stands shop. Only this server and its containers reach it.](sketches/map.svg)

## Try the example

It has made-up data. You need Node 26. In this folder:

```
npm ci
npm run build
```

Open `dist/portal.html` in your browser. The links at the end of the page show other servers, such as one with many open ports, or a quiet week.

## Find your way around

The page is TypeScript and Svelte 5. `build.ts` puts the code, the style, the fonts and the data into one HTML file.

Start with `src/Page.svelte`. The page's own words are in `src/words.ts`, and the look is in `style.css`.

`npm run build:own` makes the page for real servers, `built/own-server.html`, with no data in it. Senn carries that file and fills in what it saw. Build it again after each change, or a test fails.

## When you change something

- The page shows what Senn writes, and does not judge anything itself.
- When the data from Senn does not fit, the page refuses all of it and names the field. Half a page could look as if there were nothing to find. `src/format.ts` describes the data, and `src/read.ts` checks it. The format is a draft and will change.
- Whoever may start a program on a server chooses its name. So nothing from the data is ever put in as HTML. A name in a sentence gets a frame, and invisible characters are shown as their code, such as `U+202E`.
- The page fetches nothing. On the page for real servers, a tap on an answer only shows the line to type there.
- Turquoise means that Senn asks you something.

## Test it

```
npx playwright install chromium firefox webkit
npm run check
npm test
npm run test:browser
```

The last one taps through the page in all three browsers. The tests also read files from Senn's own tests, so they need the whole repository.

We have not tested the page with a real screen reader, or with the high contrast mode of Windows.

## Not there yet

- There is no dark version.
- On an iPhone the file opens only as a preview, and there you see one sentence instead of the page.
- Long names are cut in some places, so two can look the same until you open them.

## Fonts

The page uses Atkinson Hyperlegible Next, and its Mono for ids. The sketch uses Excalifont. All three are under the SIL Open Font License 1.1, and its text is in `fonts/` and `sketches/`. The files are unchanged copies from npm:

| File | From | SHA-256 |
|---|---|---|
| `atkinson-next.woff2` | `@fontsource-variable/atkinson-hyperlegible-next` 6.0.0 | `0a86f2809c02d36f64c82fb06bab8feb83f7148d6debfcc1d173617d8f537c5d` |
| `atkinson-mono.woff2` | `@fontsource-variable/atkinson-hyperlegible-mono` 6.0.0 | `98129880b10eb55dd36fc7520ecfe42e19c7926a2eade465c2c96b2dd4d062fe` |
| Excalifont, inside `sketches/map.svg` | `@excalidraw/excalidraw` 0.18.0 | `e4423b318e11432aff2e6e865e300b7ca270f92321a3f56632268fede01c1b48` |

The Excalidraw package has no licence file for its font. Its makers name the licence on [their page](https://plus.excalidraw.com/excalifont).
