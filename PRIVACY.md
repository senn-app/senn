# What leaves your server

Once a week Senn asks getsenn.dev whether a newer version is out. This is the whole request, for example:

```
GET https://getsenn.dev/hello?v=0.3.0&age=1
User-Agent: senn/0.3.0
```

- `v` is the version of Senn.
- `age` is a number from 1 to 4 for how long it has been since Senn first told you about this here: up to 4 weeks, up to 12, up to 52, or longer. It starts again at 1 if the file with that date is lost.

There is no id in it. The first note tells you about it, and nothing is sent before the week after. Weeks start on Monday at 00:00 UTC, so that can be a few hours later.

## What is kept

- **Our table knows only the week.** It holds week, version, age and a count, and no address. The storage keeps its own earlier states for 30 days.
- **Cloudflare, which hosts getsenn.dev, keeps requests with their addresses for up to 31 days, and we can see them. We found no switch for that.** We looked into our account on 29 December 2026. A request there shows, among other things, its address with country and network, the time, the path and the user agent. The 31 days are what Cloudflare's documentation says.

The numbers are public: https://getsenn.dev/hello/weeks.json. Anybody can send such a request, so a number can be too high.

## How to turn it off

`senn plugin off hello`. It stays off with a newer Senn too.

That counts for this account and this data folder, and two data folders on one server ask twice. For a folder that you named with `--data`, name it here too. The note prints the whole command, unless the name of the folder can't be printed.

`SENN_HELLO=off` and `DO_NOT_TRACK=1` turn it off as well, but only where Senn sees them. A timer or cron does not see what you set in your shell. [More about it](docs/plugins.md#the-weekly-hello).

## What else can leave it

Senn itself sends nothing else, unless you turn something on: [a second opinion](docs/second-opinion.md) sends the findings to the model you choose.

Programs that Senn starts make their own connections. `kubectl` asks the cluster in the kubeconfig you name. On Ubuntu, `pro` may ask Canonical's servers. We watched the three calls that Senn makes, in containers without a subscription, and saw no connection.

To find getsenn.dev, your server asks its name server, as for any address.
