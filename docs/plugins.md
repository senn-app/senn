# Plugins

A plugin is a part of Senn with a label. It is built in: nothing is downloaded, and nothing is loaded from a folder.

![Sketch: a plugin with its label. The label says what it needs, what it starts, what it may say and where it sends. Senn stands between the plugin and your server. It starts what is on the label, and refuses other starts and findings.](sketches/label.png)

Senn starts only what is on the label, and takes only findings that are on it. A plugin may ask only the hosts on it. Senn does not hold what a plugin reads, its words, or what a program does once it runs.

Two are always there:

- `terminal` shows the note on the terminal
- `file` writes the note to the file you name with `--out`

One is off until you turn it on:

- `known-holes` looks for known holes in the images of your containers. [Its own page](known-holes.md).

One is on until you turn it off:

- `hello` asks once a week whether a newer version is out. [More below](#the-weekly-hello).

It is the only one that sends something away from this server by itself. The [second opinion](second-opinion.md) is not a plugin yet.

## The commands

```
senn plugins
senn plugin show file
senn plugin on NAME
senn plugin off NAME
senn plugin try NAME
```

- `plugins` lists them, and says which are on.
- `show` prints the label of one.
- `on` turns one on, from the next visit on.
- `off` turns it off. What it found stays open. Where such a finding has a paragraph of its own in the full note, it says "not checked, because it is off".
- `try` lets it look at what you named, and says what it found. It changes no setting.

## On and off

A plugin is one of these. `senn plugins` shows which.

- **Always there.** You cannot turn it off.
- **Off until you turn it on.**
- **On unless you turn it off.** That is only `hello`. The list says that it is on because nobody turned it off.

When you turn a plugin off, we write that down in `plugins.json` in the data folder and keep it until you turn the plugin on, also for one that was not on. So it stays off with a newer Senn too. We write this file before anything else in a new data folder, also when you turned nothing off. If it is gone later and anything else of ours is still there, we cannot tell whether an off was in it, so a plugin of the third kind is off until you turn it on. If somebody removes everything in the folder, we cannot tell it from a new one, and the plugin is on again. In another data folder it is on again.

An off also reaches a visit that is running, up to the moment that the plugin starts its check. A visit that is running may still finish its check. An on counts from the next visit on.

Another account has another data folder. If you turn a plugin off as yourself, it is not off for root.

A plugin of the third kind is also off:

- where we could not remember that you turned it off. We find that out by trying: when we cannot read `plugins.json`, cannot write in the data folder, for example because the disk is full, or others can change it. While there is no data folder yet, we do not make one to find out: then we only look whether we could make it, and whether there is room.
- after that, until you turn it on. We could not tell whether you had turned it off, so we write `"*"` among what is off. A visit does the same when it closes a data folder that was open to others, when `plugins.json` is gone and something else of ours is there, and when it finds the disk full. Nothing can be written then, so there is an empty file `plugins.doubt` instead, and the visit goes on.
- when something on its label turns it off by itself, a variable in the environment for example

`senn plugins` says which of these it is.

When we cannot write down an off, `senn plugin off` says so, and says whether the plugin is off now and later. On a disk that takes nothing at all, not even an empty file, a plugin of the third kind may be on again when the disk is fine. One that you turned on is still on. If the label says what turns it off by itself, that way needs no writing.

Two more things about the data folder:

- On a disk without locks, some network drives for example, you cannot turn a plugin on or off: both end with exit code 1. A plugin of the third kind is off there.
- In a folder that others can change, `senn plugin off` writes the off down, says that we cannot use the folder, and ends with exit code 2. Every plugin that can be off is off there.

You can change `plugins.json` by hand. If it has a field that we do not know, we use nothing in it, and every plugin that can be off is off. If it turns off a name that we do not know, the list says so. In both cases that may be a slip.

## The weekly hello

Once a week `hello` asks getsenn.dev whether a newer version is out. It sends its version and a number from 1 to 4 for how long it has been since it first told you about this: up to 4 weeks, up to 12, up to 52, or longer. It sends no id. `senn plugin show hello` prints the exact request, and sends nothing.

- **The first note only tells you.** If you have Senn already, that is the first note after the update. Nothing is sent before the week after it. Weeks start on Monday, 00:00 UTC.
- **Only during a visit,** and at most once a week. It is one try of 3 seconds. When another program holds the data folder at that moment, it does not wait and does not ask this time.
- **The note says what was sent.** If we could not reach getsenn.dev, or OpenSSL is missing here, it says so. A server without a way out gets that line once a week, until you turn the hello off.
- **Every note names a newer version** until you run it. When it fixes a security bug, that stands right under the opening of the note. Everything else from `hello` stands at the end.
- **From the answer we take three numbers and a yes or no.** We ignore what else is in it, and no text from it gets into the note.
- **It changes nothing else** in a note, and never the exit code.

To turn it off: `senn plugin off hello`. That holds with a newer Senn too. It counts for this account and this data folder, and two data folders on one server ask twice. For a folder that you named with `--data`, name it here too. The note prints the whole command where the name of the folder can be printed, and the answer names the folder.

It is also off:

- with `SENN_HELLO=off` in the environment, or anything else but `on`, and with `DO_NOT_TRACK=1`, or anything else but `0` or `false`. A variable counts only where Senn runs: a timer or cron does not see what you set in your shell. `senn plugin off hello` always holds, for the account that you typed it in.
- on a build server: when `CI`, `TF_BUILD`, `JENKINS_URL` or `TEAMCITY_VERSION` is set, to whatever it is.
- in a build that is not a release, such as one you made yourself. Its version is 0.0.0, or has something after the three numbers.
- where we could not remember that you turned it off, see above.

It keeps three things in `hello.json` in the data folder: the day it told you, the day it last asked, and what we took from the last answer. If that file is gone or damaged, it starts again with the notice. If a day in it is still to come, a clock was wrong, and we send nothing before the week after that day.

What happens with the request on the other side is in [PRIVACY.md](../PRIVACY.md).

## Requests to the outside

Every request that leaves this server goes through one place in the code, [`Door.cs`](../src/Checkup/Outside/Door.cs). Whoever asks needs a door of its own, and it leads only where it was made to lead. There are two kinds:

- one for a plugin, to the hosts on its label. They are compiled in, and no setting adds one.
- one for an address that you named, to exactly that one. Today that is only the [second opinion](second-opinion.md).

Each request is one try, over `https`. `http` works only for an address you named on this machine. There is a limit on the time and on how much of the answer we read. We follow no redirect and use no proxy, also not one that is named in the environment.

To find a host, this server asks its name server, as every program does. So whoever runs that sees the name of the host.

Checks do not go through that place. They ask this server only: its own ports, and the Docker socket. A program that we start makes its own connections.

## What Senn holds

- **What a plugin starts.** Only the commands on its label.
- **What it finds.** Only under the checks and rules on its label.
- **Whom it asks outside.** Only the hosts on its label. The line `Sends:` names them, and what goes there.
- **On and off.** While it is off, it does not look.
- **What you name for it.** We check the file or folder at every visit. If others could change it, the plugin does not run, and we say so.

Our tests name every plugin that may send something away, and where to. They also name every check, rule, command, type and file that is on no label and is not Senn's own.

## What Senn does not hold

- **What it reads and writes.** A plugin is our own code. It may read what Senn may read, and nothing keeps it from writing a file.
- **Its words.** We take out what looks like a secret. The rest stands as the plugin wrote it.
- **What a program does** once it runs. The label says so for each one.

So we read every plugin before it gets in.

## How to add one

Open a pull request with these:

1. A folder under `src/Checkup/Plugins/` with your code.
2. Your label, and one line with it in `PluginList`.
3. What the label names, in the lists that everybody uses:
   - your checks in `ProbeList`, and the type of what they saw in `ProbeData`
   - your rules in `RuleTable`
   - your commands in `CommandTable`, or in `ScanTable` for a scanner. `JudgeTable` is for models.
   - your files in the data folder in `RecordStore.KnownNames`
4. Your sentences in `Wording.en.txt`: those of the label under `plugin.` and your name, those of your rules under `rule.`.
5. What we keep by hand:
   - your rules in `docs/answers.md`, and cases for them in `RuleTests` and `ChangesTests`
   - the place of your check in `ProbeOrderTests` and `TestProbes`
   - whom it asks outside in `MaySend` in `LabelTests`
   - your program in `RunnerTests`, among those that only read
   - your files in `docs/record-format.md`
   - your plugin in `docs/plugins.md` and `tests/built/plugins.txt`

Then run `dotnet test`. It names what is missing.
