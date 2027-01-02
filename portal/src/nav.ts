// What the line on top and the bar at the bottom know about the page.
import { writable } from 'svelte/store';
import type { Day } from './read.ts';

export const parts = ['question', 'worth', 'map', 'numbers'] as const;
export type Part = typeof parts[number];

export interface NavState {
  server: string;
  at: Day;
  part: Part;
  open: number;
  worth: number;
  go: (part: Part) => void;
}

export const pageNav = writable<NavState | null>(null);
