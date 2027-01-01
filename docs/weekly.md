# The weekly note

```
senn weekly
```

It makes a visit like `checkup`, with the same settings, and prints a short note: at most 40 lines, so it fits in a chat. It describes your server, so send it only to people who may know that. The full note of that visit is saved too, and the weekly note says where.

## What is in it

| Part | What it holds |
|---|---|
| The counts | How much is new, gone, asked again and yours to decide |
| New since the last weekly note, and gone since then | What came and went in between is marked |
| Asked again | Findings whose [answer](answers.md) no longer holds, or that have the port of one you answered, with what you said and when |
| Changed or worse since the last weekly note | Findings without an answer that holds: something that [counts](answers.md#when-an-answer-stops-holding) changed, or they are more severe now |
| Still yours to decide | At most seven, without those you answered and those in a list above. When nothing here is rated medium or higher, one sentence says how many low ones are in the full note |
| What we could not see | At most five lines. What stays the same until you change something has its line once and is only counted after that |
| The end | How many of your answers still hold, where the full note is, a line from [a second opinion](second-opinion.md) when it is on, and how to give an answer. The last line is from [the weekly hello](plugins.md#the-weekly-hello), when it has something to say. A security release of Senn stands at the top instead |

The lines stand in the same order as in the full note, and what does not fit is counted. When nothing is new, gone, asked again or worse, one sentence says so. It only covers what we could look at.

## It counts from the last weekly note

When you run `checkup` by hand in between, what it finds is still new in the next weekly note.

The first one has nothing to count from, and says so. When we cannot read any more where the last one stood, the note says that too, and leaves out what changed.

## Where they are

```
weekly/<year-month-day>T<time>Z.md   every weekly note, by its time in UTC. Sorted by name, the newest is last
weekly/last.json                     where the last one stood, and which tunnel programs were explained. Only this file counts, not the names
```

They are in the data folder, readable by you only. We never delete one.

## Once a week

We install nothing that repeats. If you want the note every week, here are two ways to start it: a timer, or a line for cron. The paths are examples. As root, take [the timer for root](#the-timer-for-root), or the line for cron with `/usr/local/bin/senn` in place of `$HOME/.local/bin/senn`.

A timer of your own systemd, in `~/.config/systemd/user/`:

```
# senn-weekly.service
[Service]
Type=oneshot
ExecStart=%h/.local/bin/senn weekly --out %h/weekly-note.md

# senn-weekly.timer
[Timer]
OnCalendar=Mon 08:00
Persistent=true
[Install]
WantedBy=timers.target
```

Then `systemctl --user enable --now senn-weekly.timer`. It runs only while you are signed in, unless `loginctl enable-linger` is on for your account.

To take it out again, sign in as that user, not with `su` or `sudo`. This also deletes the last weekly note, and the file in which systemd remembers when the timer last ran:

```
systemctl --user disable --now senn-weekly.timer &&
  rm ~/.config/systemd/user/senn-weekly.service \
    ~/.config/systemd/user/senn-weekly.timer \
    ~/.local/share/systemd/timers/stamp-senn-weekly.timer \
    ~/weekly-note.md
```

If it cannot turn the timer off, it deletes nothing. If the timer never ran, there is no note yet, and `rm` says so.

If you turned `enable-linger` on only for this, `loginctl disable-linger` turns it off again.

Or a line in `crontab -e`:

```
0 8 * * 1 $HOME/.local/bin/senn weekly --out $HOME/weekly-note.md
```

To take that out again, delete the line in `crontab -e`. Then this deletes the last weekly note: `rm ~/weekly-note.md`.

Do not let two visits run at the same moment: they are not kept apart.

### The timer for root

Root's timer belongs to the systemd of the server, so it also runs when nobody is signed in. Put the two files into `/etc/systemd/system/`:

```
# senn-weekly.service
[Service]
Type=oneshot
ExecStart=/usr/local/bin/senn weekly --out /root/weekly-note.md

# senn-weekly.timer
[Timer]
OnCalendar=Mon 08:00
Persistent=true
[Install]
WantedBy=timers.target
```

Then `systemctl enable --now senn-weekly.timer`.

To take it out again, as root. This also deletes the last weekly note, and the file in which systemd remembers when the timer last ran:

```
systemctl disable --now senn-weekly.timer &&
  rm /etc/systemd/system/senn-weekly.service \
    /etc/systemd/system/senn-weekly.timer \
    /var/lib/systemd/timers/stamp-senn-weekly.timer \
    /root/weekly-note.md
```

If it cannot turn the timer off, it deletes nothing. If the timer never ran, there is no note yet, and `rm` says so.
