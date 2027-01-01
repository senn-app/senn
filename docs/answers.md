# Your answers

Some findings are fine the way they are. Others are not true. Say so, and we stop asking.

```
senn answer 8b1749 intended --why "the monitoring server asks this port"
senn answer 8b1749 wrong
senn answer 8b1749 clear
senn answers
```

- `intended`: it is true, and you want it so.
- `wrong`: it is not true. Such an answer points at a rule that said something false.
- `clear` takes an answer back, and the next visit asks again.

`senn answers` lists every answer that holds or is asked again. [Details](answers-details.md#listing-answers).

The id is the one at the start of each line under "Everything we saw" in the note. Its first six signs are enough when no other finding starts with them. `--data DIR` names the data folder, as for `checkup`.

From the next visit on, the finding is under "What you told us". It stays under "Everything we saw", in the record and in the reach map, and we keep looking at it.

## When an answer stops holding

An answer is given to a finding as it was. We ask again when

- it is more severe than it was when you answered, for example when a way in from anywhere leads to a container with known holes and your answer knew of none,
- it is another case of the same rule, for example when an app that opened one port on the server now uses the server's whole network,
- something changed that counts for its rule. [The table of all rules](answers-details.md#what-counts-for-each-rule) says what that is.

The answer holds again if the change goes away. Only a new way in to a container with known holes stays a question until you answer, also when a later visit does not see it. When you answer, the reply names what can still bring this finding back. An answer has no end date, but it stops counting when the finding is gone. [More on that](answers-details.md#when-an-answer-stops-holding).

## A port

Your answer is for one port on one address, and for the program that listens there. Some ports raise no question: 22, 80 and 443, those in the private network, and those that only this server gets to. [All port cases](answers-details.md#a-port).

## Where they are

```
answers/<uid>.json                 one answer, with what was true when you gave it. Other names in here are ignored
answers/past/<uid>.<time>.json     answers you took back or replaced, and those whose finding is gone. What you answered for a port that is still open is asked again from here
```

They are in the data folder, readable by you only. Only the `answer` command writes an answer.

A reason has at most 200 signs. Do not write a password in it: we remove what looks like one, but we cannot know them all. When we could not keep yours whole, the reply shows what we kept.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Saved |
| 1 | Something in the data folder cannot be read or written. The message names the path and who owns it |
| 2 | A wrong command line, an id we do not know or that fits several findings, a finding that is gone, or nothing to take back |

## What counts for each rule

Each rule has its own list of what counts. Of the ports of an app, for example, only a new one does. A new title, a new version of an image or a new date is no change, and neither is something we could not see this time. [The table of all rules](answers-details.md#what-counts-for-each-rule) has the exact limits.
