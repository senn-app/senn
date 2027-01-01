// The names in the ids of Senn's reach.json. An id is a kind, a colon and a name, and the name can hold more colons.
import { cutName, visibleName } from './signs.ts';

// The kinds of an app that Kubernetes itself has. Any other comes from a field that whoever may start a pod can fill with any
// text. So only these seven are words of Senn, and stand outside of the name.
const appKinds = ['Deployment', 'StatefulSet', 'DaemonSet', 'ReplicaSet', 'Job', 'CronJob', 'Pod'] as const;
export type AppKind = typeof appKinds[number];
const appKindOf = (text: string): AppKind | null => appKinds.find(kind => kind === text) ?? null;

// This one id stands for a program whose name Senn could not read. What it says are Senn's words and no name. No program can be called
// that, because Linux keeps only 15 bytes of a name. Behind another kind the same words are a name.
const unread = 'process:a program with a name that we cannot read';
export const noName = 'no name';

export interface Named {
  name: string;
  // Only of an app whose short name does not tell it apart: "(StatefulSet)" stands behind the name then. Or that it is no name.
  appKind: AppKind | typeof noName | null;
}

export const nameInId = (id: string): string => id.slice(id.indexOf(':') + 1);

// Senn writes no name with more than 400 signs. Of a longer one it keeps the first 365, and "…" and a hash in four groups stand for the
// rest. Where two would be the same then, a number stands behind it.
// The "…" stands as its code: the built page is plain ASCII, and nothing changes the signs of a regular expression on the way there.
const shortened = /^.{365}\u2026[0-9a-f]{8}(?:-[0-9a-f]{8}){3}(?: \(\d+\))?$/su;
// In the id of an app each of its three parts is a name.
export const hasShortened = (id: string): boolean => {
  const parts = nameInId(id).split('/');
  return (id.startsWith('workload:') && parts.length > 2 ? [parts[0], parts.slice(1, -1).join('/'), parts.at(-1)] : [nameInId(id)]).some(part => shortened.test(part ?? ''));
};

// An app of a cluster is named by its namespace, its kind and its name, such as "web/Deployment/shop". The note calls it "web/shop".
const appIn = (id: string): { short: string; kind: string } | null => {
  const parts = nameInId(id).split('/');
  return id.startsWith('workload:') && parts.length > 2 ? { short: `${parts[0]}/${parts.at(-1)}`, kind: parts.slice(1, -1).join('/') } : null;
};
// What listens is named by its protocol, its address and its port, such as "tcp/127.0.0.1/3001". Senn's sentences have "127.0.0.1:3001",
// and an address with colons in brackets. The page says the same, and names the protocol when it is another one.
const nameOfId = (id: string): string => {
  const [, protocol, address = '', port] = /^listener:(tcp|udp|sctp)\/([^/]+)\/(\d{1,5})$(?!\n)/.exec(id) ?? [];
  return protocol === undefined ? nameInId(id) : `${address.includes(':') ? `[${address}]` : address}:${port}${protocol === 'tcp' ? '' : ` ${protocol}`}`;
};
const shortIn = (id: string): string => appIn(id)?.short ?? nameOfId(id);

// How the page calls the things of a file. It needs all ids of the file, because two apps can have the same short name.
export const namesFor = (ids: Iterable<string>): (id: string) => Named => {
  const withShort = new Map<string, Set<string>>();
  for (const id of ids) {
    const short = shortIn(id);
    withShort.set(short, (withShort.get(short) ?? new Set()).add(nameInId(id)));
  }
  return id => {
    if (id === unread) {
      return { name: nameInId(id), appKind: noName };
    }
    const app = appIn(id);
    if (!app || (withShort.get(app.short)?.size ?? 0) < 2) {
      return { name: cutName(shortIn(id)), appKind: null };
    }
    const appKind = appKindOf(app.kind);
    return appKind ? { name: cutName(app.short), appKind } : { name: cutName(`${app.short} (${app.kind})`), appKind: null };
  };
};

// Whether a text of the file is no more than the short name of what has this id.
export const isShortOf = (text: string, id: string): boolean => appIn(id) !== null && [visibleName(shortIn(id)), cutName(shortIn(id))].includes(text);

// Senn writes "web/shop (StatefulSet)" as one text. It is a name and a kind only when one of the ids says exactly that.
// Somebody can call a container the same, and then all of it is the name.
export const namedIn = (text: string, ids: readonly string[]): Named => {
  for (const id of ids) {
    if (id === unread && text === nameInId(id)) {
      return { name: text, appKind: noName };
    }
    const app = appIn(id);
    const appKind = app && appKindOf(app.kind);
    const name = app && [visibleName(app.short), cutName(app.short)].find(one => text === `${one} (${appKind})`);
    if (appKind && name) {
      return { name, appKind };
    }
  }
  return { name: text, appKind: null };
};

// Those that are shown shorter than they are, in full.
export const wholeNames = (ids: readonly string[]): string[] =>
  ids.map(id => ({ whole: visibleName(nameOfId(id)), shown: cutName(shortIn(id)) })).filter(({ whole, shown }) => whole !== shown).map(({ whole }) => whole);
