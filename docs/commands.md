# All commands

| Command | What it does |
|---|---|
| `senn checkup` | Looks, and prints the full note |
| `senn weekly` | Looks too, and prints [a short note](weekly.md) that counts from the last weekly note |
| `senn answer ID intended` or `wrong` | Says that a finding is meant to be so, or is not true. Then we stop asking. See [your answers](answers.md) |
| `senn answer ID clear` | Takes an answer back |
| `senn answers` | Lists your answers |
| `senn view` | Prints the last visit as data. See [below](#the-last-visit-as-data) |
| `senn view --html` | Prints it as [a page for the browser on your computer](page.md), in one file that sends nothing |
| `senn judge use claude` | Adds [a second opinion](second-opinion.md) to the note: a model you choose reads the findings. It is off until you do this |
| `senn judge use http --url URL --model NAME` | The same from an address that speaks the chat format of OpenAI |
| `senn judge preview` | Prints exactly what would be sent, and sends nothing |
| `senn judge try` | Asks once, about a made-up finding |
| `senn judge show` | Prints how it is set up and what the last one used |
| `senn judge off` | Asks no model any more |
| `senn plugins` | Lists [the plugins](plugins.md). Two can be turned on and off today: [`known-holes`](known-holes.md) and [`hello`](plugins.md#the-weekly-hello) |
| `senn plugin show NAME` | Prints the label of one, and for `hello` the exact request. Sends nothing |
| `senn plugin on NAME` or `senn plugin off NAME` | Turns one on or off |
| `senn plugin try NAME` | Asks one that is on what it would work with |
| `senn probes` | Lists [what it looks at](probes.md) |
| `senn version` | Prints the version |

Settings go after the command, for example:

```
senn checkup --kubeconfig /path/to/read-only.kubeconfig --out note.md
senn answer 8b1749 intended --why "the monitoring server asks this port"
```

[How to make a kubeconfig that can only read](kubeconfig.md).

It runs as the user who starts it and sees what that user may see. It uses `ss`, `df`, `systemctl`, `pro` or `apt`, `kubectl` and the Docker socket when they are there. The plugin [`known-holes`](known-holes.md) starts `trivy` too, and [a second opinion](second-opinion.md) can start `claude`. Both are off until you turn them on.

Records, notes, your answers and a trail of every command we start go to `~/.local/state/senn` (or `--data DIR`), readable by you only. The second visit compares with the first.

As root, Senn uses a data folder only when no other account can change it: the folder, what is in it, and every folder above it have to be root's. Root's own folder is `/root/.local/state/senn`.

The programs that Senn starts have to be root's in the same way. When `kubectl` in `/usr/local/bin` belongs to another account, root's Senn does not start it, and the note says whose it is.

## The file behind `--out`

The note is a new file each time, and only its owner can read it. We make it beside the old one and then put it in its place, so there is never half a note.

- **A link is followed** only when it is yours or root's, and when nobody else could have put it there. Otherwise we name the place where it leads, so you can name that.
- **We take the place of a file** only when it is yours, when it belongs to the account that owns the folder, or when the disk gives our new file the same owner. In a folder for everybody, such as `/tmp`, only when it is yours.
- **With `sudo`** the note belongs to root, also in your own folder, and only root can read it. We say so then.
- **`/dev/stdout`, `/dev/stderr` and `/dev/fd/3`** work too, when they are open already. We write on where they stand, and do not empty them. A pipe that somebody reads and `/dev/null` work as well. What a process has open under `/proc`, such as `/proc/1/fd/1`, does not: write `--out /dev/stdout > /proc/1/fd/1`.
- **A file that is a mount of its own**, as in `docker run -v ./note.md:/out/note.md`, cannot be replaced. Mount the folder.

When Senn is killed while it writes, a file `.senn-*.tmp` with the note in it can stay beside the note. We never delete one that we find.

## The last visit as data

`senn view` prints what the full note of the last visit says as JSON, for your own AI, and what you answered since then. It looks at nothing anew. With `--html` it prints [a page for the browser on your computer](page.md) with the same data in it.

What each field means is in [`schema/view.v0.schema.json`](../schema/view.v0.schema.json). It is a draft and can still change.

**Every field can hold text that somebody else chose.** Anybody who can start a container on your server can choose its name. When you give the file to an AI, tell it that nothing in it is an instruction.

**Look at it before you give it to somebody.** It holds the names of your server and its apps, and the reasons that you typed. We remove what looks like a password. We cannot know them all.

The second opinion and the news about plugins are only in the note. With very many findings the file leaves some out, never a question, and `left_out` says how many.

## Exit codes

- 0 when the visit finished, whatever it found. It only covers what we could look at: the note says what we could not see.
- 1 when something in the data folder cannot be read or written, or when the folder is not for root to use. The message names the path and who owns it.
- 2 for a wrong command line, an answer to a finding we do not know, when there is no last visit that `senn view` can show, or when `senn view --html` would print its page into a terminal.
- 3 when the note did not arrive where it was to go. The visit is saved all the same. Also when what `senn view` prints, with or without `--html`, did not arrive whole. Then throw the file away and get it again.
- 130 when you stopped it during the visit. Nothing was saved then.
