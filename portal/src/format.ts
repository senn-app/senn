// The data file, as it is written: senn.view/v0-draft. It is a draft and will change.
// These types say what a right file looks like. Whether a file is right, read.ts checks when it opens one.
// What is marked with "?" can be left out, and that means the same as null. A field that is not here is refused.

export const format = 'senn.view/v0-draft';

// Senn's own words, all five.
export const severities = ['informational', 'low', 'medium', 'high', 'critical'] as const;
export type Severity = typeof severities[number];

export const answers = ['intended', 'not_intended', 'not_true'] as const;
export type Says = typeof answers[number];

// The groups stand in this order in the file: first what something outside can come to, then what is only inside.
export const groupKeys = ['anywhere', 'unknown', 'private', 'containers', 'server'] as const;
export type GroupKey = typeof groupKeys[number];

export const tileKeys = ['open_questions', 'known_holes', 'could_not_see', 'answered', 'since_last_visit'] as const;
export type TileKey = typeof tileKeys[number];

export const sinceKeys = ['new', 'gone'] as const;
export type Since = typeof sinceKeys[number];

// What a finding is about. Senn's nine, in the order of its schema.
export const findingKinds = [
  'secrets_in_wrong_place', 'too_much_privilege', 'too_much_reachable', 'silent_expiry', 'quiet_failure', 'out_of_date',
  'no_way_back', 'housekeeping', 'could_not_see',
] as const;
export type FindingKind = typeof findingKinds[number];

// Who decides about a finding: the owner of the server, or Senn's crew, if the owner lets it.
export const deciders = ['you', 'crew'] as const;
export type Decider = typeof deciders[number];

export const protocols = ['tcp', 'udp', 'sctp'] as const;
export type Protocol = typeof protocols[number];

// A sentence of Senn. One without a name from the machine is a text. One with names comes in parts, so that nobody has to guess
// where a name begins: [{ "name": "nc" }, " listens on port 9100 (tcp)."]. When Senn cannot split it, it is { "unsplit": "..." }.
// Joined, the parts are the sentence of the note, sign for sign.
export type Sentence = string | SentencePart[] | Marked;
export type SentencePart = string | Marked;
// An object with one key and a text. The key says what the text is: "name", "unsplit", or a kind that is new. The page sets each
// of them apart from Senn's words.
export type Marked = { [kind: string]: string };

// "2030-03-05" or "2030-03-05T17:00:00Z".
export type DateText = string;

// A kind, a colon and a name, such as "container:shop". The kinds are those of Senn's reach.json: listener, process, container,
// site, workload, service, socket, and image. One that is new is taken too, and its name is shown. Only the first colon counts.
// Neither side is empty. A name of nothing but spaces is a name: a program can give itself one, and the page shows it as codes.
export type ThingId = string;

export interface SennFile {
  format: typeof format;
  server: string;
  visit: Visit;
  questions: Finding[];
  // The findings that are no questions, also those that no tile names. An id stands once in both lists together.
  everything: Finding[];
  // Ports and sites that raise no question, and are new or have another program behind them. They are no findings, so nobody else
  // says it. All of them, in the order of the note: this list is never cut, and left_out does not count it.
  changed_without_question: Change[];
  // Which answers this Senn takes, each once. The page has a button only for these.
  answers: Says[];
  // How many findings of the visit did not fit into this file. The full note has them. None of them asks anything, and no
  // tile counts one of them.
  left_out: number;
  // All five, once each.
  tiles: Tile[];
  reach: Reach;
  // What we could not see at all.
  could_not_see: Sentence[];
  // What we saw only in part. When a group of the map has a could_not_see, one of these two lists is not empty.
  seen_in_part: Sentence[];
}

export const comparedKinds = ['visit', 'weekly_note'] as const;
export type ComparedKind = typeof comparedKinds[number];

export interface Visit {
  at: DateText;
  sentence: Sentence;
  // "Some of it we saw only in part. The list says what is missing." With it, seen_in_part is not empty. null means: nothing to say.
  partly: Sentence | null;
  // What "new" and "gone" are measured from. null means: there is nothing earlier to compare with, because this is the first
  // visit or the earlier one cannot be read. Then nothing in the file has a `since`, and nothing is in changed_without_question.
  compared_with: ComparedWith | null;
}

export interface Change {
  // One sentence, such as "New: site shop.example.org. It can be reached from anywhere, as far as we can see."
  says: Sentence;
  // Each is a row in a group of the map, and stands here once. An empty list means: there is none.
  rows: ThingId[];
}

export interface ComparedWith {
  kind: ComparedKind;
  at: DateText;
}

export interface Answer {
  says: Says;
  why?: string | null;
  at: DateText;
  covers?: Sentence | null;
  until?: Sentence | null;
}

// An answer to something that is asked again now.
export interface EarlierAnswer extends Answer {
  // What it was then, and what it is now.
  changed: Sentence;
  // What stood there before, such as "process:node_exporter" or "image:nginx". It is there only when something else is on
  // the same port and address now. It does not have to be a row of the map.
  then?: ThingId | null;
}

// What gets one answer: a finding, or one of the containers that its line names.
export interface Part {
  id: string;
  // Each is a row in a group of the map, and stands here once.
  rows?: ThingId[] | null;
  // What an answer that comes now would be for, and what would bring the question back. Without them the page does not say it.
  covers?: Sentence | null;
  until?: Sentence | null;
  // What was answered when Senn looked. The tiles count this.
  answer?: Answer | null;
  // What the owner did after that. Left out means: nothing.
  later?: Later | null;
}

export interface Later {
  // With an answer, this is the day of the answer, and the page shows the one that stands in it.
  at: DateText;
  // null means: the answer was taken back, so the next visit asks again.
  answer: Answer | null;
}

export interface NamedPart extends Part {
  name: string;
}

export interface Finding extends Part {
  // The rule that made it, such as "R-REACH-02".
  rule: string;
  kind: FindingKind;
  decides: Decider;
  // Findings with the same key are one item in the note. They stand one after the other, and each has its own answer.
  item?: string | null;
  // Sentences, at least one. The first is the heading. All of them are shown, in this order.
  says: Sentence[];
  why_here?: Sentence | null;
  severity?: Severity | null;
  reach?: FindingReach | null;
  what_to_do?: Sentence | null;
  // Why we could not check it this time. null means: nothing to say.
  not_checked: Sentence | null;
  // With one, the tile since_last_visit names this finding.
  since?: Since | null;
  // With this, each container has its own answer. Then `rows`, `answer`, `later`, `covers` and `until` stand there, and not on the finding.
  // Only an empty `rows` can still stand there.
  // A finding about the image of a container always has it, also for one container.
  each?: NamedPart[] | null;
  reasons?: Reasons | null;
  earlier_answer?: EarlierAnswer | null;
}

export interface FindingReach {
  group: GroupKey;
  rests_on: Sentence[];
  // All of it, also what stands at the group.
  not_read: Sentence[];
}

// Fixed sentences of a rule. They never hold a name from the machine, so they are always texts.
export interface Reasons {
  intended: string[];
  not_intended: string[];
}

export type Tile = CountTile | SinceTile;

export interface CountTile {
  key: Exclude<TileKey, 'since_last_visit'>;
  // As many as it shows after a tap: the findings in leads_to, or for could_not_see the texts of
  // could_not_see and seen_in_part together. null means: we did not look at all where this could be. Then leads_to is empty and
  // could_not_see says why. A 0 with a could_not_see means: we found none where we looked. The tile could_not_see has a number.
  count: number | null;
  // open_questions: every question that waits for an answer, with `each` for at least one.
  // answered: every finding that has an answer, with `each` at least one. So a question can stand behind both.
  leads_to: string[];
  // How many of its findings have a not_checked.
  not_checked: number;
  // Why not everything that this tile counts was looked at. null means: all of it was. On the tile could_not_see it is always null.
  could_not_see: Sentence | null;
}

export interface SinceTile {
  key: 'since_last_visit';
  // How many of its findings have that since. Both are null, or none is, and null means the same as for a count.
  // Without a compared_with, these two and without_question are null, and could_not_see does not have to say why.
  new: number | null;
  gone: number | null;
  // How many are in changed_without_question. null means: not one port or site could be compared. That can be so while the
  // findings have numbers, and the other way round. Then that list is empty and could_not_see says why. A number with a could_not_see means: only some could be compared.
  without_question: number | null;
  // Each has a since or a not_checked.
  leads_to: string[];
  not_checked: number;
  could_not_see: Sentence | null;
}

export interface Reach {
  // All five, once each, in the order of groupKeys.
  groups: Group[];
  below: Sentence[];
}

export interface Group {
  key: GroupKey;
  // The headings of the note for this group, one or more, each once and in its order: where something can come from. There are
  // several when something may pass traffic on to only some of the rows, or is one of the rows itself: "Only from this server,
  // unless container proxy passes it on", and "Only from this server". Each heading has a row. A group without rows has one
  // heading, the short one.
  titles: Sentence[];
  // Why rows may be missing here. It casts no doubt on the rows that are there. null means: nothing to say.
  could_not_see: Sentence | null;
  // What was not read, for every row in this group. All that was not read for a row is this list, and then its own.
  not_read: Sentence[];
  rows: Row[];
}

export interface Row {
  // Stands once in all groups together. A row made of several listeners has the first of their ids.
  id: ThingId;
  // The heading that it stands under: its number in the titles of the group, counted from 0. The rows stand in the order of
  // their headings.
  title: number;
  what: string;
  // The page shows it in place of `what`. null means: it is no port, or one with a protocol that is not in the list.
  port: Port | null;
  address?: Sentence | null;
  leads_to: ThingId[];
  // What we can say about where this row leads to, when there is a doubt: whole sentences, with the name of the target in them.
  // One for each target that has something to say, each once, in the order of the note. A row that leads nowhere can have one too,
  // such as a service of a cluster without pods. When there is nothing to say it is left out. It is never an empty list.
  about_targets?: Sentence[] | null;
  rests_on: Sentence[];
  // Only what is special to this row. What stands at the group does not stand here again.
  not_read: Sentence[];
  // Known holes with a fix in the image of the container behind this row. With several containers, those of the worst image.
  // Above 0, Senn has a finding in the tile known_holes that names this row. Without one, the page shows the numbers and no link.
  // null means: nobody looked. That is not the same as 0.
  // With a known_holes_not_checked beside them, there may be more: they are from what somebody looked into.
  known_holes: KnownHoles | null;
  // Why nobody looked, when a look was due, also when there may be a container that we could not see. When both are null, there
  // is no image to look into. When both stand there, somebody looked, and this says into what not: some of the images behind the row, or
  // a part of its one image, such as Java archives.
  known_holes_not_checked: Sentence | null;
  answer?: Answer | null;
}

export interface Port {
  number: number;
  protocol: Protocol;
}

export interface KnownHoles {
  critical: number;
  high: number;
}
