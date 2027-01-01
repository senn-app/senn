# Claude Code as the second opinion

Senn starts Claude Code with the line below, under the sign-in it has, and gives the model no tool but the one that hands over its answer. At the start of each call it checks that this is so. If not, it stops the program and uses nothing it said.

This is how Claude Code 2.1.357 behaved in December 2026. Another version may do something else. What is asked is in [a second opinion](../second-opinion.md).

A sign-in in your home folder is enough. A key is not needed.

## The line

```
claude -p "Judge the findings given on standard input. Answer as the schema says."
  --restricted --tools "" --strict-mcp-config --disallowedTools "mcp__*" --disable-slash-commands
  --no-session-persistence --output-format stream-json --verbose
  --system-prompt <policy> --json-schema <schema>
```

When you named a model, `--model NAME` comes at the end. Without one, Claude Code picks the model.

It runs in an empty folder. The environment is only `HOME`, `PATH`, `LC_ALL=C`, `DISABLE_AUTOUPDATER=1`, `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1`, `CLAUDE_CODE_SKIP_PROMPT_HISTORY=1` and `SENN_CALL=<name of the folder>`, and your key if you named one.

## The check

The first line that comes back is the start-up event (`type` `system`, `subtype` `init`). It says what the model was given:

- `tools` must be exactly `["StructuredOutput"]`. The model hands its answer over through this one, and `--json-schema` adds it.
- `mcp_servers`, the connected servers, must be empty.

The answer itself is in the last line (`type` `result`), as `structured_output`.

## What the check cannot do

1. It cannot keep the question at home. The event comes before the answer, but nothing waits for us to read it, so the question may already be on its way.
2. The list is what the program says about itself. We have no other way to see it.
3. Settings of an administrator in `/etc/claude-code` still count. Whoever can write there can change what the program does.
4. The list does not show that one built-in plugin writes a small file at every call, in `~/.claude/plugins/store/`.
5. The program opens its `settings.json` in the home folder although `--restricted` is set. We did not see that anything in it had an effect.
6. The program can start others by itself, without the model asking for it: `ps` through a shell, for example.

## What Senn ends

When a call is done, takes too long, or Senn is stopped itself (Ctrl-C, a stopped timer, a closed connection), Senn ends the program it started and that program's children, and nothing else.

It knows the children by the tag alone: `SENN_CALL` with the name of this one call, in the environment of the process. Name, place, parent and session of a process do not count.

Some things can stay:

- A child that shows no tag lives on, also when it still hung below the program. It may have cleared its environment, or we cannot read it. A child that is just starting another program shows none for a moment, so Senn looks a second time a few milliseconds later.
- Senn goes on ending children for about 2 seconds, and when it is stopped it waits at most 5 seconds for all the clearing up. Children that are left then live on, and the folder can stay.
- On Linux before 5.3 the children live on, because the system has no safe way to end them by the tag. The program itself is ended.
- When Senn is killed outright (`kill -9`), the system ends the program. Its children and the empty folder stay.

A folder that stayed is removed by a later call that finds it more than one hour old.
