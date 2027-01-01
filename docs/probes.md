# What it looks at

Senn looks with six probes, one after the other, and with a seventh when you turn it on.

| Probe | What it looks at |
|---|---|
| [`host.listeners`](#hostlisteners) | Which ports are open, and which program holds them |
| [`host.updates`](#hostupdates) | Which updates wait, and whether the server needs a restart |
| [`host.basics`](#hostbasics) | Disks, failed services, accounts as powerful as root, and files whose name says they hold a secret |
| [`docker`](#docker) | How your containers are set up, and what Docker keeps on the disk |
| [`kube`](#kube) | The same for a cluster, with its services, scheduled jobs and Flux |
| [`docker.holes`](#dockerholes) | Known holes in the images of your containers, only with the plugin [`known-holes`](known-holes.md) |
| [`web`](#web) | The nginx files, and the certificates that this server shows |

The search for files that look like a secret never opens one. Values of environment variables are never kept. `senn probes` prints the list too. Exact paths and rare cases are in [probes-details.md](probes-details.md).

## Limits

| | |
|---|---|
| A command | 20 seconds and 16 MB of output. The scanner of `docker.holes` has [limits of its own](known-holes.md#turn-it-on) for its time, and 64 MB. It runs without a shell, and sees only `LC_ALL=C` and a fixed `PATH`. `pro` also gets a folder for its log, see [below](#what-the-started-programs-write) |
| A probe | Three minutes, and ten for `docker.holes`. After that we leave it behind and say so |
| A file | Only regular files: no pipes, no devices |

What a probe could not see is in the note, with the reason. Output that was cut off is never read in part. A finding that nobody could check is never taken for gone. [Gaps and `trail.jsonl`](probes-details.md#limits).

## What the started programs write

Senn itself writes only its own files. Some programs that it starts or asks write to files of their own. Docker, the cluster, and whatever answers on a port whose certificate we read may note our question in a log of their own. We cannot see or stop that.

| Program | When we run as root | When we run as another user |
|---|---|---|
| `apt` | Nothing. We switch its cache off for this call | Nothing |
| `pro` | Some lines in `/var/log/ubuntu-advantage.log` on each visit, three calls of `pro`. We cannot move them. What it notes for itself, when that is missing or old: `/run/ubuntu-advantage/candidate-version` and `/var/lib/ubuntu-advantage/apt-esm/`. The cache of apt, when it is missing or older than the package lists: `/var/cache/apt/pkgcache.bin` and `srcpkgcache.bin` | Its log goes to a folder in `tmp/` of our data folder, and we remove it after the call. When Senn is killed outright, the folder stays until a visit more than an hour later |
| `kubectl` | Nothing. We switch its cache off. But when `kubectl` is a link to `k3s`, and k3s never ran on this server, it unpacks itself to `/var/lib/rancher/k3s/data` | Nothing. When `k3s` is not unpacked yet, the call fails |
| `trivy`, only with the plugin [`known-holes`](known-holes.md) | What it writes itself goes to a folder in `tmp/` of our data folder, and we remove it after the call. When Senn is killed outright, the folder stays until a scan more than an hour later. Docker makes a copy of each image for it. Where Docker keeps its images in containerd, containerd writes to two files of its own then: `/var/lib/containerd/io.containerd.metadata.v1.bolt/meta.db` and `/run/containerd/io.containerd.mount-manager.v1.bolt/mounts.db`. We did not try a Docker that keeps its images without containerd | The same |

[A second opinion](second-opinion.md) starts one more program. Its page says what that leaves.

## `host.listeners`

Runs `ss -Htlnp` and `ss -Hulnp`, and keeps protocol, address, port, interface, and the program with its process id when the system shows it. Root on the server itself sees the program behind almost every port; root in a container and other accounts see fewer. [Files read, account lookup and parsing rules](probes-details.md#hostlisteners).

## `host.updates`

Runs `pro api u.pro.packages.updates.v1`, `pro api u.pro.security.status.reboot_required.v1`, `pro api u.unattended_upgrades.status.v1`, or `apt -o Dir::Cache::pkgcache= -o Dir::Cache::srcpkgcache= list -a --upgradable` when `pro` is missing or gives no answer. Keeps counts, with the security updates from Ubuntu's extended support on their own, whether a restart is needed, whether automatic updates are on and when they last ran, and the age of the package lists (over 7 days is `stale`). Whether automatic updates are on, only `pro` tells us. [Files read, `apt` archive rules and third-party archives](probes-details.md#hostupdates).

## `host.basics`

Runs `df -PT -x tmpfs -x devtmpfs -x overlay` and `systemctl list-units --failed --no-legend --plain --no-pager`, reads `/etc/group` and `/etc/passwd`, and walks `/home`, `/srv`, `/opt`, `/etc` and `/var/www` for files whose name says they hold a secret. The files are never opened. The walk goes eight folders deep in `/home` and five elsewhere, and stops after 20,000 files and folders or 30 seconds. [LXD checks, secret file names and walk limits](probes-details.md#hostbasics).

## `docker`

Asks the Docker socket with `GET` requests only, and there is no other kind of request in the code. Keeps, per container: name, image, state, Compose project, user (or the one its image sets), privileges, network mode, the names of its networks and its addresses there, published ports, mounts, whether there is a health check, restarts, and the names of environment variables, never their values. Also sizes and counts for images, build cache and unused volumes.

Never kept: commands, arguments, other labels, health check commands, error texts. [Exact requests](probes-details.md#docker).

## `kube`

Runs `kubectl --kubeconfig <file> --cache-dir=/dev/null --request-timeout=15s get <kind> -A -o json` for `pods`, `services`, `ingresses`, `networkpolicies`, `cronjobs`, `persistentvolumeclaims`, and Flux's `kustomizations` and `helmreleases`.

Never asked for: secrets, config maps, logs. Never kept: values of environment variables, commands, arguments, annotations, and the messages of Flux and of containers that do not start.

We refuse a kubeconfig that names `exec` or `auth-provider`, or that somebody else could change before `kubectl` opens it. [How to make a kubeconfig that can only read this](kubeconfig.md). [What `kube` keeps, Flux rules and refused kubeconfigs](probes-details.md#kube).

## `docker.holes`

- Runs `trivy version`, and `trivy image` once for each image that a running container uses. All arguments are in [`TrivyRow.cs`](../src/Checkup/Plugins/KnownHoles/TrivyRow.cs). The image is named by its id, never by its name.
- Keeps, per container: how many critical and high holes there are, with and without a fix, and how many others. For the three worst their id, package, version and the version with the fix. Also the version of the scanner and the age of its lists. From 8 days on the answer is `stale`.

Never kept: the settings of the image, titles, texts and links of a hole, and what the scanner writes to its error output.

## `web`

Reads the nginx files, starting at `/etc/nginx/nginx.conf`. A file whose name looks like a secret, such as `credentials.conf`, or a link to one, stays shut, and the note says that sites may be missing. Runs `ss -Htlnp` once more, connects by TLS to each port nginx serves with a certificate and to local ports 443, 6443 and 8443, reads the certificate and hangs up. It asks only addresses of this server.

Keeps server names, listen lines, the worker user, files it could not read, where requests go (host and port only), and each certificate's names and end date. [TLS limits and OpenSSL requirements](probes-details.md#web).
