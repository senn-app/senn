# Senn

**A free checkup for your Linux server**

Senn is a small program for the server your apps run on. You run it, and it tells you which system updates are waiting, which ports are open and what it couldn't check. It only looks, it doesn't fix anything yet.

![Sketch: Senn looks at your server with the apps on it, the herd. It tells you what it saw, and you give it your answers. A dashed arrow back to the server says: later, fixes what you allowed.](docs/sketches/looks-after.png)

The dashed arrow doesn't exist yet.

About the name: in Swiss German, a Senn spends the summer on the alp looking after other people's cows. Here, your apps are the "herd".

## What it says

This is what a note looks like. It's shortened, and the server is made up.

> **Yours to decide**
>
> To answer one, type this on the server: `senn answer 93780e intended`, or `wrong` in place of `intended`. Each finding has its id beside it.
>
> 1. `93780e` postgres listens on port 5432 (tcp) on every network of this server. Databases and admin tools use this port. We cannot see whether a firewall or a login stops strangers.
>
>    Rated high.
>
>    What to do: If it should not be open to everybody, let the program listen on 127.0.0.1 or on the private network only.
>
> **What we would do, if you let us**
>
> - 12 security updates wait to be installed. They close holes that are publicly known.
>
>   What to do: If you have no reason to hold them back, install them. A service may restart on the way.
>
> **What we could not see**
>
> - Docker containers, published ports, images and volumes: this account may not use the Docker socket. To see them, run the check-up as root, and then always as root: each account keeps its own records.
>
> **Everything we saw**
>
> - `93780e1568b77837` postgres listens on port 5432 (tcp) on every network of this server

## Try it

Senn runs on Ubuntu 20.04 or newer and Debian 11 or newer. [Where we tried it](docs/dependencies.md).

First pick the account that will run it: root, or your own. Stay with that one, because each account keeps its own records. Root sees more. For root, sign in as root now, or type `sudo -i`.

```
curl -fsSL https://getsenn.dev/install.sh | sh
```

It downloads the file for your server from our release on GitHub, compares it with the checksum there, and puts it in `/usr/local/bin/senn` for root, or in `~/.local/bin/senn` for your own account. It never calls `sudo`, and it doesn't start Senn. You can [read it first](https://getsenn.dev/install.sh), or [do it by hand](#by-hand).

If it says that `curl` isn't found, install that first: `sudo apt update && sudo apt install curl`. As root, leave out `sudo`.

At the end it says what to type next. With your own account that is:

```
~/.local/bin/senn checkup
```

From the next time you sign in, `senn checkup` is enough. If it is not found, keep writing `~/.local/bin/senn`.

As root:

```
senn checkup
```

If Claude Code, Codex or Cursor already works on your server, paste this. The tool sends the note to the company behind it, and the names from your server are in there.

```
Load https://getsenn.dev/agents.md with curl and read all of it. Then run "senn checkup" and go through the note with me, one finding at a time. Do not answer a finding for me.
```

### By hand

First ask your server which file it needs, with `uname -m`. For `x86_64` it is `senn-linux-x64`. For `aarch64` it is `senn-linux-arm64`, and you change the first line of the steps to that. There is no file for other processors yet.

As root, this puts Senn in `/usr/local/bin/senn`, and with your own account in `~/.local/bin/senn`:

```
FILE=senn-linux-x64
FROM=https://github.com/senn-app/senn/releases/latest/download
TO=~/.local/bin/senn
[ "$(id -u)" = 0 ] && TO=/usr/local/bin/senn
cd "$(mktemp -d)"
curl -fsSLO "$FROM/$FILE"
curl -fsSLO "$FROM/SHA256SUMS"
grep "  $FILE\$" SHA256SUMS | sha256sum --check &&
  install -D -m 755 "$FILE" "$TO"
```

It has to say `senn-linux-x64: OK`, or `senn-linux-arm64: OK`. If it says anything else, nothing was installed. Start again from the first line.

If it says `cannot execute binary file: Exec format error`, your server needs the other file. Change the first line and start again.

### Who built it

The checksum comes from the same place as the file, so it does not show who built it. To check that too, download the file on your own computer as well, with `gh` signed in to GitHub. This ends without an error when GitHub built it from our code. For ARM, write `senn-linux-arm64`:

```
gh attestation verify senn-linux-x64 --repo senn-app/senn
```

Then compare the `sha256sum` of that file with `sha256sum ~/.local/bin/senn` on the server, or as root with `sha256sum /usr/local/bin/senn`. Both have to print the same sum.

## What you can do with it

For the most important findings the note also says what you could do. [All commands](docs/commands.md).

If the postgres port above is meant to be open, tell Senn, and it stops asking until something about it changes:

    senn answer 93780e intended --why "only our own machines get through the firewall"

Senn runs only when you start it. If you want a note every week, make [a timer or a cron line](docs/weekly.md) for `senn weekly`.

Once a week, when it runs, Senn asks getsenn.dev whether a newer version is out. It sends its version and a number from 1 to 4 that says roughly how long you have had it. `senn plugin off hello` turns that off, and [PRIVACY.md](PRIVACY.md) says who keeps what.

## Update or remove it

To update, run the same line again, or the steps by hand, with the same account. What Senn knows about your server stays.

To remove Senn, delete the program. With your own account:

```
rm ~/.local/bin/senn
```

As root:

```
rm /usr/local/bin/senn
```

Your answers and the records of every visit are in a folder of their own. With the account that ran Senn, this deletes them for good:

```
rm -r ~/.local/state/senn
```

Some things are there only if you made them:

- If you named another folder with `--data`, delete that one too.
- If you also ran it with `sudo`, root has records of its own. Delete them as root: `rm -r /root/.local/state/senn`.
- If you made a timer or a cron line for it, [take that out too](docs/weekly.md).
- If you made a kubeconfig for it, [take that away too](docs/kubeconfig.md).
- If you installed Trivy, [remove it too](docs/known-holes.md).

The steps by hand leave the downloaded file in a folder in `/tmp`. You can delete it.

## What comes next

Later, Senn should also fix things, but only what you allow. You'll set that separately for updates, backups and cleanup.

![Sketch: updates, backups and cleanup each have a knob with four steps: looks, proposes and waits, does it and tells you, does it and tells you later. Today all three are at looks. Below them: more, once you trust it.](docs/sketches/dimmer.png)

Senn itself writes only its own files, and it restarts, deletes and pulls nothing. Some programs that it starts or asks write to files of their own, as they do whenever somebody uses them. There is a short list of [what it never does](docs/what-it-never-does.md).

## Read more

- [What it looks at](docs/probes.md), and [what it cannot see](docs/what-it-cannot-see.md)
- [Your answers](docs/answers.md) and [the weekly note](docs/weekly.md)
- [The page of your server](docs/page.md), for the browser on your computer
- [A kubeconfig that can only read](docs/kubeconfig.md), for looking into a Kubernetes cluster
- [Known holes in your Docker images](docs/known-holes.md), with the scanner Trivy
- [A second opinion](docs/second-opinion.md) from a model you choose, and [plugins](docs/plugins.md)
- For your own programs: [the record format](docs/record-format.md) and [the reach map](docs/reach-map.md)
- [For an agent that runs it for somebody](AGENTS.md)

## Build it

It needs the .NET 11 SDK, and gcc or clang for the last step.

```
dotnet publish src/Checkup -c Release -r linux-x64 -o bin
./bin/senn checkup
```

The result is one file, `bin/senn`, that runs without .NET. Every sentence of the note is in [`Wording.en.txt`](src/Checkup/Notes/Wording.en.txt).

It uses [no other packages](docs/dependencies.md) when it runs. How to run the tests is in [CONTRIBUTING.md](CONTRIBUTING.md).

Linux only. Waiting updates are read on Ubuntu and Debian.

Senn is free and open source (Apache-2.0), and it will stay that way. I built it because I think more and more people will get a server of their own, and they'll want to know how the internet can reach it.
