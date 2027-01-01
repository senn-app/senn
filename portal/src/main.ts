// Starts the example, the page with made-up data. The page for somebody's own server starts in own.ts.
import { mount } from 'svelte';
import Examples from './Examples.svelte';
import MadeUp from './MadeUp.svelte';
import { broken, byId, open } from './start.ts';

mount(MadeUp, { target: byId('made-up') });
// build.ts puts the data files into the page, by name. With only one there is nothing to choose.
const parsed: unknown = JSON.parse(byId('files').textContent);
const files = new Map<string, unknown>(Object.entries(parsed ?? {}));
const [only] = files.values();
if (files.size === 1) {
  open(() => only, null);
} else {
  const name = new URLSearchParams(location.search).get('data') ?? 'one-question';
  mount(Examples, { target: byId('examples'), props: { name } });
  if (!files.has(name)) {
    broken({ why: 'missing' });
  } else {
    open(() => files.get(name), null);
  }
}
