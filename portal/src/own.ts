// Starts the page for somebody's own server. Nothing here sends anything.
import { mount } from 'svelte';
import { lineOf } from './own-command.ts';
import { ownWords } from './own-words.ts';
import OwnLine from './OwnLine.svelte';
import OwnOthers from './OwnOthers.svelte';
import OwnTop from './OwnTop.svelte';
import { broken, byId, open } from './start.ts';

// Senn puts the one data file into the page. Before that there is nothing in it.
const data = byId('files').textContent;
// A line before the page, such as one that the server prints at a login, ends the head before it has begun. Then the <meta> with the
// rules stands in the body, and there a browser does not heed it. Nothing of the server is drawn without them.
if (!document.head.querySelector('meta[http-equiv="Content-Security-Policy"]')) {
  broken({ why: 'before' });
} else if (data === '') {
  mount(OwnTop, { target: byId('about') });
  broken({ why: 'empty' });
} else {
  mount(OwnTop, { target: byId('about') });
  open(() => JSON.parse(data), { lineOf: ({ id }, says) => lineOf(id, says), Line: OwnLine, Others: OwnOthers, says: ownWords });
}
