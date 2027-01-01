// Things move only as an answer to a tap, and not at all for somebody who asked the system for less motion.
const still = (): boolean => matchMedia('(prefers-reduced-motion: reduce)').matches;

export const quick = (): { duration: number } => ({ duration: still() ? 0 : 160 });

const drawn = (selector: string): DOMRect | null => {
  const box = document.querySelector(selector)?.getBoundingClientRect();
  return box && (box.width > 0 || box.height > 0) ? box : null;
};

// Whether the bar stays at the bottom of the window. In a low window it scrolls with the page and covers nothing.
export const barFixed = (): boolean => {
  if (!drawn('.bottom-bar')) {
    return false;
  }
  const bound = document.querySelector('.bar-bound');
  return !!bound && getComputedStyle(bound).position === 'fixed';
};

// Whether the line stays on top. In a low phone window, or with headroom against large letters, it scrolls away and covers nothing.
export const lineFixed = (): boolean => {
  if (!drawn('.line-top')) {
    return false;
  }
  const stage = getComputedStyle(document.querySelector('.line-top')!);
  return stage.position !== 'static' && parseFloat(stage.top) > -1000;
};

// The part of the window that is free between the parts that stay in place: the line on top and the bar at the bottom.
const freeWindow = (): { top: number; bottom: number } => {
  const line = lineFixed() ? drawn('.line-top') : null;
  const bar = barFixed() ? drawn('.bottom-bar') : null;
  return {
    top: line ? Math.max(0, line.bottom) : 0,
    bottom: bar ? Math.min(window.innerHeight, bar.top) : window.innerHeight,
  };
};

// For a question that opens where somebody has tapped: all of it, and its beginning when it is higher than the screen.
export const wholeIntoSight = (node: Element): void => {
  const { top, bottom } = node.getBoundingClientRect();
  const clock = Number.parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop) || 0;
  const free = freeWindow();
  const above = top - 12 - clock - free.top;
  scrollBy({ top: Math.min(Math.max(bottom + 12 - free.bottom, 0), above), behavior: 'instant' });
};

export const goTo = (id: string): void => {
  const node = document.getElementById(id);
  if (!node) {
    return;
  }
  node.focus({ preventScroll: true });
  const free = freeWindow();
  const top = free.top + (free.top > 0 ? 12 : 0);
  const bottom = free.bottom - (free.bottom < window.innerHeight ? 12 : 0);
  const box = node.getBoundingClientRect();
  if (box.top >= top && box.bottom <= bottom) {
    return;
  }
  const room = bottom - top;
  const delta = box.height <= room
    ? box.top < top ? box.top - top : box.bottom - bottom
    : box.top - top;
  window.scrollBy({ top: delta, behavior: still() ? 'auto' : 'smooth' });
};

export const goToStart = (node: Element | null): void => {
  if (!node) {
    return;
  }
  const free = freeWindow();
  const top = Math.max(0, window.scrollY + node.getBoundingClientRect().top - free.top - (free.top > 0 ? 12 : 0));
  window.scrollTo({ top, behavior: still() ? 'auto' : 'smooth' });
};

// A row of the map and what it opens: together in the window, the row in its upper third, unless both are already there.
export const goToRow = (node: HTMLElement, opened: Element | null): void => {
  node.focus({ preventScroll: true });
  const free = freeWindow();
  const top = free.top + (free.top > 0 ? 12 : 0);
  const bottom = free.bottom - (free.bottom < window.innerHeight ? 12 : 0);
  const inside = (one: Element | null): boolean => {
    const box = one?.getBoundingClientRect();
    return !!box && box.top >= top && box.left >= 0 && box.bottom <= bottom && box.right <= window.innerWidth;
  };
  if (inside(node) && inside(opened)) {
    return;
  }
  const box = node.getBoundingClientRect();
  const end = opened?.getBoundingClientRect().bottom ?? box.bottom;
  const span = end - box.top;
  const height = bottom - top;
  const place = Math.max(0, Math.min(height / 4, height - span));
  window.scrollTo({ top: Math.max(0, window.scrollY + box.top - top - place), behavior: still() ? 'auto' : 'smooth' });
};
