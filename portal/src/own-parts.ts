// What the page for somebody's own server has and the example has not. Page.svelte gets it from own.ts, so that the code and the
// words of it are in one of the two built files only. No data file can bring it into the other.
import type { Component } from 'svelte';
import type { Part, Says, View } from './read.ts';

export interface Own {
  // The line to type for an answer. Without one there is no button.
  lineOf: (part: Part, says: Says) => string | null;
  // Shows it, with a button that copies it.
  Line: Component<{ line: string }>;
  // Where the findings stand that no tile names.
  Others: Component<{ view: View; onrow: (index: number) => void }>;
  // What both pages say at the same place, in other words.
  says: { typeIt: string; tapped: string; noLine: string; leaves: string; countsLater: string };
}
