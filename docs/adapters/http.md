# An address as the second opinion

**Nobody has tried this on a real endpoint yet.** It is built against a made-up server, from the public description of the chat format of OpenAI, which many hosted services and local model servers speak.

```
senn judge use http --url http://127.0.0.1:11434/v1 --model NAME
senn judge use http --url https://example.org/v1 --model NAME --key-env MY_KEY
```

What is in the question, and what we check in the answer, is the same as with a program: see [a second opinion](../second-opinion.md).

## Where it goes

`POST <url>/chat/completions`

- The address must be `https`. `http` is taken only for this machine (`localhost`, `127.0.0.0/8`, `::1`), because everybody on the way could read it otherwise.
- An address with a user name, a password or a `?` is refused.
- We follow no redirect and use no proxy, also not one that is named in the environment.
- `localhost` is always this machine, with `http` and with `https`. We ask nobody where it is.
- An `https` server must send its whole chain of certificates. We do not fetch a missing one.
- Each call is one try with a line of its own in the trail. When the connection breaks, .NET does not repeat it in silence.

## What is sent

`model`, two `messages` (`system`: the rules; `user`: the question), `stream: false`, and by `--mode`:

| Mode | `response_format` | When |
|---|---|---|
| `json_schema` | our schema, with `strict: true` and the name `judgements` | The usual one |
| `json_object` | `{"type": "json_object"}` | The server knows JSON, but no schema |
| `prompt` | nothing | The server knows neither. The schema is in the question in every mode |

We never send `tools`, and no `temperature`. Whether the server gives the model tools of its own, we cannot see.

We send the name of the model as you wrote it. Some services read more into a name than we can see: a part of it can turn on a search of the web, for example.

`senn judge preview` prints the address and the whole body of each question.

### An extra body

`--extra-body FILE` adds the fields of a JSON object of at most 4 KB. It is saved in `judge.json`: put no key in it.

| | |
|---|---|
| Taken, spelled like this | `chat_template_kwargs`, `reasoning_effort`, `reasoning`, `temperature`, `seed`, `max_tokens`, `max_completion_tokens`, `top_p` |
| Refused | Every other field, because services know many that give a model tools or ask another model |
| Refused inside these eight, at any depth | A name with `tool`, `function`, `mcp`, `plugin`, `search`, `browser` or `interpreter` in it |

## The key

`--key-env NAME` names the variable that holds it, as in [a second opinion](../second-opinion.md#a-key). We read it when we ask, send it as `Authorization: Bearer`, and write it nowhere. Without one the header says `Bearer none`, which local servers do not mind.

A key with a space, an end of line or a letter outside plain ASCII in it cannot be sent: then nothing is, and the note says that the key cannot be used.

## What is read

Only `choices[0].message.content`, and the two numbers of tokens under `usage`.

| What comes back | What the note says |
|---|---|
| A status other than 2xx, also a redirect | It answered with an error. The status is in the trail; what the server wrote about it is not kept |
| `finish_reason` is `length`, or more than 1 MB | The answer was cut off |
| No `content`, or an empty one | No answer came back |
| Nobody answers at the address | No answer came back |
| Nothing, because we do not trust the certificate, or a part of its chain is missing | Its certificate did not pass our check. It must be one that this server trusts and come with its whole chain |
| Nothing, because the address is `https` and there is no OpenSSL (`libssl`) here that works | An https address needs OpenSSL, and we found none here that works |
| Longer than `--limit` (300 seconds unless you say otherwise) | It took longer than the limit |

**When there is only thinking and no answer:** some models write what they think into a field of its own and leave `content` empty, or think until they are cut off. We do not read that field. Switch thinking off, if the server can do it: many local servers take `{"chat_template_kwargs": {"enable_thinking": false}}` as an extra body, others `{"reasoning_effort": "none"}`. Look it up for yours.

## What is kept

The trail of a visit (`judge/trail.jsonl`) has one line for each call: host and port, status, time, and the bytes sent and read. When nobody answers at the address, the certificate does not pass our check, the key cannot be used, or there is no OpenSSL that works, it says 0 bytes sent. Not the whole address, because a path can hold a code too.
