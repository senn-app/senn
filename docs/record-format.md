# The record format

One record is one finding, as a JSON file. You need this page only if you write a program that reads them.

The format id is `senn.record/v0`, and it is in every record. v0 means that this will change.

A record is a Detection Finding of the [Open Cybersecurity Schema Framework](https://schema.ocsf.io) (OCSF) 1.10, with the names OCSF uses. What OCSF has no place for sits under `unmapped.senn`. Its Vulnerability Finding is for one hole. We write one record for a container, with counts, because what you do about it is one thing: move to a newer image. Every field, with its type and the values it can have, is in [`schema/record.v0.schema.json`](../schema/record.v0.schema.json) (JSON Schema 2020-12). Below is what the schema does not tell you.

## Fields

| Field | What it says |
|---|---|
| `time` | When this state was written |
| `status_id` | 1 new, 2 still there, 3 you answered and the answer holds, 4 gone |
| `status_detail` | Only when we did not check: `not checked this time: <why>`, or `not checked, because it is off (plugin <name>)`. A plugin that is on and did not run has its reason there |
| `finding_info.uid` | The id: the first 16 hex characters of SHA-256 over rule id, a zero byte, and subject. The same rule and subject give the same id |
| `finding_info.title`, `.desc` | One sentence with what was seen, and one with what it means |
| `finding_info.analytic.uid` | The rule that made the finding |
| `resources[]` | What it is about. `namespace` is there for things in a cluster |
| `remediation.desc` | What to do about it |

When you black out a name before you share a note, black out its id too. The id is made from the name, so somebody can guess the name and check it against the id.

## Under `unmapped.senn`

| Field | What it holds |
|---|---|
| `kind` | One of nine: `secrets_in_wrong_place`, `too_much_privilege`, `too_much_reachable`, `silent_expiry`, `quiet_failure`, `out_of_date`, `no_way_back`, `housekeeping`, `could_not_see` |
| `proposal` | What we would do: an `action` from a fixed list, its `target`, and the `effect`. `null` when there is nothing for us to do |
| `undo` | Whether that can be undone, and how |
| `decision` | Who decides, `you` or `crew`, and whether a yes is needed first. In this version it always is |
| `became` | Only when the finding is gone and a port of it is still open: the ids of the findings that have its ports now. The note does not list such a port as gone |
| `closed_ports` | Only beside `became`, when other ports of the finding are closed: which ones, like `6379 (tcp)`. The note lists these as gone |
| `evidence` | One entry per probe we know the finding from: which probe, how well it saw, when, and the facts |
| `reach_unread_then` | Only when the reach below is from an earlier visit: what no visit that saw the way could read, for each probe that showed it. `*` is everything. When a visit reads all the rest and does not see the way, it is closed. A name that lost something like a secret counts as read then. What came after the first of those visits, like a new file, is not in the list, so it has to be read too |
| `reach_kept` | Ways in that an earlier visit saw beside the reach below, that are as wide as it, and that no visit saw closed since. While the container does not run, no visit sees a way closed. One that Docker calls `restarting` does not run, one that is `paused` does, and a project runs while one of its containers does. A way that we see now is here too, when we cannot read something now that we read on an earlier visit that saw it. For each way its `facts`, with the names below, and its `unread_then`, as in `reach_unread_then` |
| `answer` | Only when you answered, see below |

Facts are text, scrubbed of anything that looks like a secret, at most 200 characters each. A list that counts for an answer and is longer goes on in the next fact: `host_ports`, `host_ports_2`, `host_ports_3`. The ports of a program do the same: `port`, `port_2`. So nothing is missing from such a list, and no number in it is cut.

A finding about a port, a container or an app also has the reach of that thing, as in [the reach map](reach-map.md). It stands with the first entry of `evidence`:

| Fact | What it says |
|---|---|
| `reach_from` | From where we saw a way in: `anywhere`, `private_network`, `containers_only`, `this_server` or `unknown` |
| `reach_rests_on` | From what we know that, as a sentence. It can name an address of this server, a site of the web server or another container |
| `reach_unless` | Who may pass it on to more than we saw. It can name another container, an app or a program. Only there when somebody may |
| `reach_seen_by` | The probes that saw the way |
| `reach_as_of` | The day it was so. Only there when nobody could look this time |

None of them counts for an answer.

Eight facts of a port need a word:

| Fact | What it says |
|---|---|
| `held_by_kernel` | We found no program that holds the port, and take it for the kernel's. That is a conclusion: [a program can hide](what-it-cannot-see.md#a-program-that-hides). Only there when [we have a reason to think of the kernel](what-it-cannot-see.md#when-we-think-of-the-kernel). The name of its network device, `nfs` for its file server, `perhaps wg0` when it may be that device, or `yes` when nothing tells us more |
| `name_not_read` | `yes`: a program holds the port, and we could not read its name. `process` then says `a program with a name that we cannot read` in the place of the name, or beside another one. No program has that name: Linux cuts them at 15 bytes. An answer for a program with a name does not count for it |
| `no_program` | `yes`: we could look into every program, and none holds the port. An answer is held against it |
| `socket_uid` | The number of the account that opened the port, or all ports of the finding. The kernel tells it to everybody, also of a program whose name we do not see. `0` is root. A program can work as another account since, and the number stays. Two accounts can share a port, or have one number, one on IPv4 and one on IPv6. Then it lists both, as `998, 1001`. Not there when we could not read one of them, or when ports with several numbers are of several accounts. An answer is held against it |
| `devices` | The network devices that the sentence about a port without a program names, as `wg0`. An answer is held against it |
| `devices_up` | All WireGuard and vxlan devices of the server that are up. Empty: there is none. Not there when we could not read them |
| `number_from` | `system`: the number is one that the system hands out to whoever asks for none, so it can change. Only from 32768 on, and never a number that is known for something, like 41641 for Tailscale |
| `image_name` | Of a port that Docker publishes: the image without its version. Not there when Docker names only an id. An answer is held against it |

`port` has several numbers when one program has several that the system picked. The subject then names who holds them, and the account that opened them: `udp/0.0.0.0/of 1000/player`. When we could not read the account it is `udp/0.0.0.0/by/player`, and for the kernel `udp/0.0.0.0/by/the kernel, perhaps wg0`. A finding keeps its subject when a later visit knows more. So one more program of the same name and account can be `udp/0.0.0.0/of 1000 #2/player`. The name of a program that looks like a secret does not stand there. Such a port goes by its number.

Seven more facts say what an earlier visit saw and this one did not. An answer is held against them, but not against the day:

| Fact | What it says |
|---|---|
| `process_last_seen` | The last program we saw on this port. Only there when we could not see one this time |
| `process_gone` | The program that was on this port, when another account has opened the port since. So something else has it. Only there when we could not see what |
| `socket_uid_last_seen` | What `socket_uid` said when we last could read it |
| `devices_up_last_seen` | What `devices_up` said when we last could read it |
| `no_program_last_seen` | `yes`: a visit that could look into every program found none on this port, and this one could not look into every one |
| `last_seen_on` | The day of the visit that saw the program, or that there was none, as `2026-12-29`. Not there in records from before Senn kept it |
| `open_port_before` | `yes`: there was a way in from anywhere to this container with known holes, and this time we saw none |

### `answer`

This is a copy: [the answer itself](answers.md) is in `answers/`.

| Field | What it says |
|---|---|
| `value` | `intended` or `wrong` |
| `at` | When you said it |
| `why` | Your reason, if you gave one |
| `holds` | Whether it still counts |
| `changed_how` | Why not: `severity_rose`, `case_changed`, `facts_changed` (something that counts is not what it was) or `level_rose` (a number reached a worse step) |
| `changed_facts` | The names of the facts that count and changed. What they were is in `seen` in the answer's own file, what they are is in `evidence` |
| `changed_at` | The visit that saw it first |
| `image_name` | Only when the answer's own file has no name of an image, because Docker named only an id then: the first one that a visit saw after it. The answer is held against that one |

Records from before there were answers have no such field and are read as before. A program from before there were answers does not know `status_id` 3: it counts those records as damaged and writes their findings again as new. The date of first sight is lost then. The answers stay.

## From one visit to the next

| What happened | What the record says |
|---|---|
| Found again | `status_id` 2, `first_seen_time` stays |
| Not found, and the probe saw | `status_id` 4 |
| Not found, and nobody looked | The record stays open, `last_seen_time` stays, and `status_detail` says why it was not checked. That goes also for a program with a picked port that is not there, when this visit does not see every program and a port without a name is open on the same address: the program may have that one now |
| The same for more than 50 secret-like files in one place, such as one home | The visit lists the first 50, and says how many more there are. The record of each other one stays as it is |
| Answered, and the answer holds | `status_id` 3 instead of 1 or 2. A finding that is gone gets 4 all the same |
| Found after it was gone | It counts as new, and an earlier answer does not count for it |

A damaged record, or one whose file name is not its own id, is counted in the note and never ends a visit. When its finding is still there, it is written again as new.

A record with a format id that this version does not know is not read, not written over and not deleted. The note says how many there are. Their findings count as new on every visit, and an answer to one is kept but does not count. This happens when an older Senn runs after a newer one. Use the newer one again.

## How well a probe saw

`observations.json` of a visit says it for each probe: `seen`, `not_allowed`, `tool_missing`, `not_present`, `stale`, `failed`, or `off` for a [plugin](plugins.md) that did not run.

A probe that saw only a part is `seen` with a list of gaps. Each gap has `what`, `why`, `rules`, `subjects` (a `*` stands for any text, `null` for all), `except` and `unlock`, and `lines` when it is a number of lines of `ss`. A finding counts as not looked at when its probe could not see at all, or when its rule and subject sit under a gap.

When something is not there, Docker for example, the probe counts as failed for one visit, unless it is the first visit or the one before found the same. When we cannot read our own record of the last visit, that is no reason: then only what still has an open finding counts as failed. In that one visit, `own_sight` holds what the probe itself said. Only after two such visits in a row are its findings gone.

The same goes for a part that not every server has: Flux in a cluster. `away` lists such parts when the cluster does not know them, each with `what` and `why`. When there still are findings about one, it is among the gaps too, for one visit.

## Where records are

Under the data folder (`--data`, else `$XDG_STATE_HOME/senn`, else `~/.local/state/senn`), readable by their owner only:

```
records/<uid>.json                 the latest state of each finding
answers/<uid>.json                 your answers, see answers.md
weekly/<time>.md  weekly/last.json the weekly notes, see weekly.md
visits/<UTC time>/observations.json  findings.json  reach.json  visit.json  note.md  trail.jsonl
plugins.doubt                      empty; there when we could not write down that a plugin is off, or may be
plugins.json                       which plugins you turned on or off. "*" among what is off: see plugins.md
hello.json                         when the plugin hello told you about itself, when it last asked, and the newest version it knows
tmp/                               where a program we start gets a folder of its own; empty after that
plugin-try.jsonl                   what a plugin started when you last turned it on or tried it
judge-try.jsonl                    what the last "judge try" started
judge.json  visits/<UTC time>/judgement.json  judge/   only with a second opinion, see second-opinion.md
```

`visit.json` holds what the note of a visit rests on and no other file says, such as the name of the server and what "new" is counted from. With it Senn can read a visit again. It is for Senn alone and can change with every version. Visits of an older Senn do not have it.

A second opinion never changes a record.
