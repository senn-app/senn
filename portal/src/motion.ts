// Things move only as an answer to a tap, and not at all for somebody who asked the system for less motion.
const still = (): boolean => matchMedia('(prefers-reduced-motion: reduce)').matches;

export const quick = (): { duration: number } => ({ duration: still() ? 0 : 160 });

export const goTo = (id: string): void => {
  const node = document.getElementById(id);
  node?.focus({ preventScroll: true });
  node?.scrollIntoView({ block: 'nearest', behavior: still() ? 'auto' : 'smooth' });
};
