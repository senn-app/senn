# If you want to change something

## Before you start

A small repair can come as a pull request right away. For something bigger, please open an issue first. Then we can say early whether it fits, and you don't build for nothing.

## Who merges

Everybody can open a pull request. Only people with write access to this repository can merge one, and only when its checks are green. The checks of a pull request from outside start after one of us has looked at it.

## Did an AI write it?

That's fine, but please say so. The form of the pull request asks which one it was and what it did. Read the change yourself before you send it, because our questions go to you and not to the AI.

## Build it and test it

How to build Senn is in the [README](README.md#build-it).

The tests start real commands of the machine they run on. So we build outside, and run them in a container without a network. At the end it has to say how many passed:

```
dotnet build &&
  docker run --rm --init --network none --user "$(id -u)" \
    -v "$(dirname "$(readlink -f "$(command -v dotnet)")"):/dotnet:ro" \
    -v /usr/share/zoneinfo:/usr/share/zoneinfo:ro \
    -v "$PWD:$PWD" -w "$PWD" \
    -e HOME=/tmp -e DOTNET_ROOT=/dotnet -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    ubuntu:24.04 /dotnet/dotnet test tests/Checkup.Tests/bin/Debug/net11.0/Checkup.Tests.dll \
    -- RunConfiguration.TreatNoTestsAsError=true
```

## What the tests touch

A few of the tests run read-only commands of the machine they run on: `ss`, `df`, `systemctl`, `apt` and `pro`. They also read its network cards. `pro` may ask Canonical's servers. We watched it in containers without a subscription, and saw no connection.

## How we write

Short, and one thought per sentence. [docs/style.md](docs/style.md) has the rest, also for sketches.

## How the code is laid out

The C# code is laid out with CSharpier, and every `if` has braces. Run `dotnet tool restore` once, and `dotnet csharpier format --no-cache .` before a commit. The build fails on a missing brace, and `dotnet format style --diagnostics IDE0011 --severity warn` adds them.
