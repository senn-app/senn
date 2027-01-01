# The sketches

- `looks-after.excalidraw`, `dimmer.excalidraw`, `label.excalidraw` and `known-holes.excalidraw` are the sketches.
- The `.png` beside each one is its picture. The README shows the first two, and [the page about plugins](../plugins.md) the third, and [the page about known holes](../known-holes.md) the fourth.

## Change one

Open the `.excalidraw` file on [excalidraw.com](https://excalidraw.com), change it, and save it over the old one.

Then make the picture again, in one of two ways:

- In Excalidraw: export as PNG, with the background, at 2x. Save it under the old name.
- Without a browser, with Node, in this folder:

```
npm install --prefix . --no-save --ignore-scripts @excalidraw/utils@0.1.10 jsdom@31.3.0 @resvg/resvg-js@2.6.2
node draw.mjs
```

Look at the picture before you commit it.

## How they were made

A script wrote the four `.excalidraw` files. Nobody drew them by hand.

`draw.mjs` made the pictures. Excalidraw's own export draws the sketch as an SVG, in a made-up page. resvg turns that into a PNG at double size, with the font that comes with Excalidraw.

The script is not part of the build, and the checks on GitHub do not run it.
