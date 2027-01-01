// The line that answers a finding on the server. The page only shows it, and sends nothing.
import type { Says } from './read.ts';

// What Senn's own command calls the answers. It knows no "not intended" yet, so there is no line for that.
const replies: Readonly<Partial<Record<Says, string>>> = { intended: 'intended', not_true: 'wrong' };

// null means: there is no line. An id that is not exactly what Senn makes could be anything, and somebody will put this line into
// a terminal. So nothing else from the file and nothing that a person typed ever stands in it.
export const lineOf = (id: string, says: Says): string | null => {
  const reply = replies[says];
  return reply !== undefined && /^[0-9a-f]{16}$/.test(id) ? `senn answer ${id} ${reply}` : null;
};
