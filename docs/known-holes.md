# Known holes in your images

An image grows old, and holes in the programs inside it become known. The plugin `known-holes` looks for them. It is off until you turn it on.

![Sketch: everything is on your server. Senn asks trivy about one image. trivy reads a copy of the image, which is removed again, and its lists, which you load. Senn keeps counts, ids, packages and versions of what it found.](sketches/known-holes.png)

The scanner is [Trivy](https://github.com/aquasecurity/trivy). You put it there and you load its lists, about 200 MB to begin with. Senn downloads nothing. From then on every visit takes about 10 seconds longer for each image.

## What the note says

One finding for each container whose image has holes with a fix. "With a fix" means that a fixed version of the package exists. Whether an image with it exists, we cannot see. [How an image is rated, ways in and skipped containers](known-holes-details.md#what-the-note-says).

## What you need

| | On disk | To load |
|---|---|---|
| Docker, and an account that may use its socket | | |
| The program `trivy`, 0.77.0 or newer | 170 MB | 51 MB |
| Its list of known holes | 2.0 GB | 157 MB |
| Only for Java archives: a second list | 1.6 GB | 1.0 GB |
| Room for a copy of an image, while it is read. Each visit writes it anew | its size and 1 GB | |

In March 2026 somebody got a bad release of Trivy (0.69.4) out through the project's own build. So check the file before you start it for the first time, and take a version that has been out for some weeks. We watched 0.77.0 at work, which has been out since 1 December 2026.

### Get Trivy

Run this on the server, as the user who runs Senn, all in one login.

If you run Senn as root or with `sudo`, do every step on this server as root, down to "Turn it on". `sudo -i` gives you a login as root, and `exit` ends it. In that login `~` is root's home folder. As root, Senn uses only what is root's and nobody else can change: the program, the lists, and every folder above them.

Which file your server needs depends on its processor. This tells you which one it has:

```
uname -m
```

| It says | The file |
|---|---|
| `x86_64` | `trivy_0.77.0_Linux-64bit.tar.gz` |
| `aarch64` | `trivy_0.77.0_Linux-ARM64.tar.gz` |

First load the file and the list of checksums. If your server says `aarch64`, put the other name behind `F=`:

```
mkdir -p ~/bin ~/trivy-lists ~/dl
cd ~/dl
B=https://github.com/aquasecurity/trivy/releases/download/v0.77.0
F=trivy_0.77.0_Linux-64bit.tar.gz
curl -fsSLO $B/$F
curl -fsSLO $B/trivy_0.77.0_checksums.txt
```

Then compare the checksum of the file that you loaded:

```
grep "  $F\$" trivy_0.77.0_checksums.txt | sha256sum --check
```

It has to say `trivy_0.77.0_Linux-64bit.tar.gz: OK`, or `trivy_0.77.0_Linux-ARM64.tar.gz: OK`. If it says anything else, or nothing at all, stop here: delete what is in `~/dl` from this try, and start again with loading. If you also want to know who built it, [check that](#if-you-want-to-know-who-built-it) before you unpack it. Only after an `OK`, unpack it:

```
tar xzf $F --no-same-owner trivy
mv trivy ~/bin/
cd
```

For another version, change `0.77.0` everywhere. [If the check or unpack looks odd](known-holes-details.md#get-trivy).

### Load the lists

Load the lists into a folder that only you can write in:

```
~/bin/trivy image --download-db-only --cache-dir ~/trivy-lists
~/bin/trivy image --download-java-db-only --cache-dir ~/trivy-lists
```

The first switch loads the main list, the second one the list for Java. One call takes only one of the two.

A new main list comes every day. When yours is 8 days old, the note says so. To load both anew, run the same lines again: by hand, or every night with cron, as the same user (`crontab -e`):

```
30 4 * * * ~/bin/trivy image --download-db-only --cache-dir ~/trivy-lists && ~/bin/trivy image --download-java-db-only --cache-dir ~/trivy-lists
```

Leave out the part after the second `&&` if you do not use `--java`. We install neither. Do not load a list during a visit: we would not notice. [More on loading lists](known-holes-details.md#load-the-lists).

## Turn it on

```
senn plugin show known-holes
senn plugin on known-holes --program ~/bin/trivy --list ~/trivy-lists
senn plugin try known-holes
```

- `on` asks trivy for its version, and remembers which file it is. A file that changed is not started, also when that happens during a visit: turn the plugin on again after an update.
- `--java` looks into Java archives too. It needs the second list.
- `--limit SECONDS` is the longest time for one image: 120, or from 30 to 480. All images together get 8 minutes.
- `try` says which version and how old the lists are. It reads no image.
- Trivy asks the usual Docker socket, also when you name another one with `--docker-socket`. Then we cannot look into the images there.

[Running with `sudo` and scan timing](known-holes-details.md#turn-it-on).

It stays on until you turn it off. What it found stays open then, and the note says that we did not check it again:

```
senn plugin off known-holes
```

## Remove it

This deletes the program, its lists and what you loaded. Run it as the user who put them there. Leave out what you also use without Senn. If Senn itself is already gone, leave out the first line:

```
senn plugin off known-holes
rm ~/bin/trivy
rm -r ~/trivy-lists
rm ~/dl/trivy_0.77.0_Linux-64bit.tar.gz
rm ~/dl/trivy_0.77.0_checksums.txt
rmdir ~/dl
```

On `aarch64` the first file in `~/dl` is `trivy_0.77.0_Linux-ARM64.tar.gz`. If you took another version, change `0.77.0` here too. The last line takes the folder away only when it is empty.

If you made a cron line for the lists, delete it too, in `crontab -e`.

## What we cannot keep it from

- **It looks for secrets.** Trivy also runs its rules for secrets over the settings stored in an image: its variables, its start command and how it was built. This version has no switch against that. It does not search the files in an image. Senn reads only the part about known holes, and keeps nothing else.
- **No network is its promise.** We start it with every switch it has for that. We watched 0.77.0 at work: it spoke to Docker only. A newer version is started too, and `on` and `try` say that it is not the one we watched. We build no wall around it.

[Memory, killed runs, scripts and Docker's own files](known-holes-details.md#what-we-cannot-keep-it-from).

The images of a [cluster](what-it-cannot-see.md) are not looked into. Only root can read them, and we do not read them yet when we run as root either.

## If you want to know who built it

The checksum comes from the same place as the file. So it shows that the file arrived whole, and not who built it. Two more checks show that. They need `cosign`, and `gh` signed in to GitHub. Do them on a computer that has both, it need not be the server. Behind `F=` goes the same name as before:

```
B=https://github.com/aquasecurity/trivy/releases/download/v0.77.0
F=trivy_0.77.0_Linux-64bit.tar.gz
curl -fsSLO $B/$F
curl -fsSLO $B/$F.sigstore.json
```

The signature. It has to say `Verified OK`:

```
cosign verify-blob $F --bundle $F.sigstore.json --certificate-identity "https://github.com/aquasecurity/trivy/.github/workflows/reusable-release.yaml@refs/tags/v0.77.0" --certificate-oidc-issuer https://token.actions.githubusercontent.com
```

The identity names the version. For another one, change the `v0.77.0` at its end too, and nothing else in it.

That GitHub built it from the project's code. It is right when the command ends without an error:

```
gh attestation verify $F --repo aquasecurity/trivy
```

Then run `sha256sum $F` there, and `sha256sum ~/dl/trivy_*.tar.gz` on the server. When both print the same, you checked the file that is on the server.

A signature shows who built a release, not whether the release is good.
