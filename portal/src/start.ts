// What both pages do with a data file: check it, and show it or say why not.
import { mount } from 'svelte';
import type { Broken } from './broken.ts';
import BrokenFile from './BrokenFile.svelte';
import Nav from './Nav.svelte';
import type { Own } from './own-parts.ts';
import Page from './Page.svelte';
import { read, Unreadable } from './read.ts';

export const byId = (id: string): HTMLElement => {
  const node = document.getElementById(id);
  if (!node) {
    throw new Error(`Nothing on the page has the id ${id}`);
  }
  return node;
};
const page = byId('page');
// The sentence for a browser without scripts is not for this one.
page.replaceChildren();

export const broken = (why: Broken): void => {
  // What was drawn before a mistake goes.
  page.replaceChildren();
  mount(BrokenFile, { target: page, props: { broken: why } });
};

export const open = (file: () => unknown, own: Own | null): void => {
  try {
    const view = read(file());
    const navTarget = document.getElementById('nav');
    if (navTarget) {
      navTarget.replaceChildren();
      mount(Nav, { target: navTarget });
    }
    mount(Page, { target: page, props: { view, own } });
  } catch (error) {
    if (error instanceof Unreadable) {
      broken(error.problem);
    } else {
      broken({ why: 'mistake' });
      // Only for the console of the browser.
      reportError(error);
    }
  }
};
