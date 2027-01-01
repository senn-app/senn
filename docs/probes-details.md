# Probe details

Exact paths, rare cases and rules for [what Senn looks at](probes.md).

## Limits

What a probe could not see is in the note, with the reason. When it saw the rest, we call that a gap. A line that we cannot read is one too. Output that was cut off is never read in part. The probe `failed`, or, when it has other sources, that part is a gap. A finding that nobody could check is never taken for gone. [The words for this](record-format.md#how-well-a-probe-saw) are in the record format.

`trail.jsonl` in each visit has one line per command that was started: id, arguments, exit code, duration, size of the output and time. An exit code of -1 means that it was stopped, by its own limit or by that of its probe. Questions to the Docker socket and to certificate ports are not commands, so they are only listed here.

## `host.listeners`

- Runs `ss -Htlnp`, `ss -Hulnp`
- Reads `/proc/sys/net/ipv4/ip_local_port_range`, and of each network device in `/sys/class/net` the line in `uevent` that says what kind it is, and `flags`, which says whether it is up
- Reads `/proc/net/tcp`, `/proc/net/tcp6`, `/proc/net/udp` and `/proc/net/udp6`. Of these files we use only the address, the port and the number of the account, and only for ports that wait for somebody
- Reads `/etc/passwd`, for the name of the account that opened a port. As root it reads the one that the first process of the server sees, `/proc/1/root/etc/passwd`: in a container the usual one can be another list
- Reads where the links `/proc/self/ns/pid`, `/proc/self/ns/user` and `/proc/1/ns/pid` point, and the line `CapEff` in `/proc/self/status`
- Keeps protocol, address, port, interface, and the program with its process id when the system shows it. When `ss` does not name the interface, we look it up in this server's own list of interfaces. Of an interface that a program is bound to, of `cni0` and `flannel.` with a number, and of a VPN (`wg…`, `tailscale…`), we keep the addresses too. Of all of them together we keep whether one has a public IPv4 address.
- Keeps the range of ports that the system hands out, the names of the vxlan and WireGuard devices that are up, and whether a program can hide from us. Of each port, the number of the account that opened it, and its name when it is not root. A range that starts below 1024 is no range we believe.

Root on the server itself sees the program behind almost every port. Root in a container sees fewer. So we say that we found no program only when we are among the processes of the server, may look into other programs (`CAP_SYS_PTRACE`, and the right to read every folder), and the first process of the server lets us. In every other case it is a program we could not see, as for a user without root. [When we think of the kernel](what-it-cannot-see.md#when-we-think-of-the-kernel) has the reasons for which we call a port the kernel's. We go by the kind of a device and by the usual number, and do not read which port the device really has. A port we take for the kernel's raises the same question as any other.

The kernel tells everybody which account opened a port, also where it keeps the name of the program from us: when it belongs to another account, when it has a right of its own (`setcap`, or `AmbientCapabilities=` of a unit), or when we look from a container. So we know whether a port without a name can still belong to the program of before. It is the account that opened the port. A program that root starts and that works as another account later, as nginx does, counts as root's. In a container with its own numbers for accounts, as rootless Docker makes one, we do not read them: the same account has another number there. Two accounts can share a port. Then we keep both.

Four numbers are plumbing of the network itself: 68 and 546 (udp) for DHCP, 41641 (udp) for Tailscale and 51820 (udp) for WireGuard. They raise no question when the program is one that does this job, or when we see none. Another program on such a number is judged like on any other. As root, a port of DHCP or Tailscale without a program is a question too.

- Only a line of `ss` that begins with `LISTEN` or `UNCONN` and fits from there on is a port. Every other one is a line that we could not read, and the note counts them.
- The names of programs count only when all of `users:(("name",pid=1,fd=2))` fits, to the end of the line, and each name has 1 to 15 bytes and no quote sign. Linux allows no longer name. Else it is [a program with a name that we cannot read](what-it-cannot-see.md#a-program-that-hides), and we keep no process id of it either. The same goes for a name in which there is nothing to see.
- When `ss` ends well and names nothing, we do not take that for "nothing listens": the note says that we could not tell. A server where truly nothing listens gets the same sentence. When only its list for `udp` is empty, that is an answer.

## `host.updates`

- Runs `pro api u.pro.packages.updates.v1`, `pro api u.pro.security.status.reboot_required.v1`, `pro api u.unattended_upgrades.status.v1`. When `pro` is missing or gives no answer: `apt -o Dir::Cache::pkgcache= -o Dir::Cache::srcpkgcache= list -a --upgradable`
- Without `pro` we go by the archive that `apt` names: an update is a security fix when a version that is newer than the installed one is in an archive whose name ends in `-security`. So a fix counts too when a newer ordinary version holds it. When you pinned a package to a version, `apt` lists it only while that version is newer than the installed one. Then a fix that is newer still counts too, also when your pin keeps it out. Once your version is installed, `apt` does not list the package any more, and we do not count it. Whether automatic updates are on, only `pro` tells us
- Reads the names of the files in `/var/lib/apt/lists` and its change time, whose archive a list is from (the lines `Origin:` and `Suite:` in the file beside it that ends in `Release`), the name of the system in `/etc/os-release`, the names of the files in `/etc/apt/preferences.d` and whether `/etc/apt/preferences` exists, when `pro` is there and gives no answer, the change time of `/var/lib/apt/periodic/update-success-stamp`, and whether `/var/run/reboot-required` exists
- Keeps counts, with the security updates from Ubuntu's extended support on their own, whether a restart is needed, whether automatic updates are on and when they last ran, and the age of the package lists. Over 7 days the answer is `stale`. When there are no lists of the system's own archive, or we may not read the folder, nobody can tell which updates wait: that is a gap, and a finding about updates stays open. A list of another archive, Docker's for example, says nothing about the updates of the system.
- `pro` lists every version that is newer than the installed one. A package for which only ordinary updates wait counts once. Security updates and those from the extended support count as `pro` counts them
- When an update comes from another archive than the system's own, Docker's for example, the note names up to three such packages and says that we cannot tell whether it closes a known hole. No finding rests on that. With `pro` we go by the address of the archive, and with `apt` by the name it gives itself. When the system's own archive has the same address or name, we say nothing. The same goes for an archive that has a part whose name ends in `-security`, because that one does say it. So on Ubuntu without `pro` the note does not name Docker's packages: Docker's archive goes by the name of Ubuntu's own there

## `host.basics`

- When somebody is in the group `lxd`, looks whether LXD is there, by the names `/snap/bin/lxd`, `/var/lib/snapd/snap/bin/lxd`, `/usr/bin/lxd`, `/usr/sbin/lxd`, `/usr/local/bin/lxd` and `/var/lib/lxd/unix.socket`, or whether Ubuntu brings it on demand, by `/usr/share/lxd-installer/lxd-installer-service` and `/run/lxd-installer.socket`. None of them is opened or started. The file of a socket can stay when its program is gone, so the two sockets count only while somebody listens. When one of the two files is there, we read that from `/proc/net/unix`: of each line whether the socket listens, and its path. Only these two paths count, and `/run/systemd/private`: when systemd listens there, we take the list for that of this server. A container that runs systemd has such a line too. When we cannot read the list, it is longer than 4 MB, or it may be that of a container, we cannot tell. None of the paths is kept. Without LXD the group opens nothing, so there is no finding. When we cannot tell, the note says so.
- Keeps disk sizes, names of failed services, tunnel programs and web servers that start with the server, and members of `sudo`, `docker`, `lxd` and `root`, for whom of them it is the main group, and whether LXD is there. The account that LXD makes for itself, `lxd` or `_lxd`, is left out when the group `lxd` is its main group and it cannot sign in. For each file its path, owner, group, mode and change time, and whether its group or everyone can really read it.

| The walk | |
|---|---|
| Where | `/home`, `/srv`, `/opt`, `/etc` and `/var/www` |
| Names | `.env`, `.env.*`, `*.pem`, `*.key`, `*.pfx`, `id_rsa`, `id_ed25519`, `id_ecdsa`, `*kubeconfig*`, `credentials*`, `.netrc`, `.pgpass` |
| How deep | Eight folders in `/home` and five elsewhere, the start being the first |
| Stops after | 20,000 files and folders, or 30 seconds. What it did not get to is a gap |
| Keeps | The first 50 files that others can read, the first 50 that only their owner can read, and the first 50 whose owner the system would not say. This is for each folder directly under `/home`, `/srv`, `/opt` and `/var/www`, and for `/etc`. Where others can make folders in `/srv`, `/opt` or `/var/www`, it counts as one place. How many more there are of the first two is a gap |
| Links | Not followed. A link to a folder, to a file with such a name, or to something we may not look at is a gap. It is none when it ends in one of the folders above, where we look anyway |
| Odd names | A folder whose name is not valid UTF-8 is a gap, and so is a file with such a name that ends like one of ours |
| Leaves out | Names that are public by nature (`.env.example`, source code, and certificates such as `fullchain.pem`, also with a number as in `fullchain3.pem`), folders that hold only public keys and certificates (`/etc/apt`, `/etc/ssl/certs`, `/etc/pki/tls/certs`, `/etc/pki/fwupd`, `/etc/pki/fwupd-metadata`, `/etc/pollinate`), and folders called `node_modules`, `.git`, `proc` or `sys` |

On its way it passes the folders in which systemd keeps a link for each service that starts with the server (`*.wants`). From these it keeps only the names of [tunnel programs](what-it-cannot-see.md#tunnels) and [web servers](what-it-cannot-see.md#other-web-servers) we know. No service file is opened.

## `docker`

Asks the Docker socket, and there is no other kind of request in the code:

- `GET /containers/json?all=1`
- `GET /containers/{id}/json`. Only the answer 404 means that a container is gone
- `GET /images/{id}/json`, only for a container that sets no user. We read the user and nothing else
- `GET /system/df?type=image&type=build-cache`
- `GET /volumes?filters={"dangling":["true"]}`

Keeps, per container: name, image, state, Compose project, user (or the one its image sets), privileges, network mode, the names of its networks and its addresses there, published ports, mounts, whether there is a health check, restarts, and the names of environment variables, never their values. Sizes and counts for images, build cache and unused volumes.

Never kept: commands, arguments, other labels, health check commands, error texts.

## `kube`

Keeps:

- workloads with their containers: image, user, privileges, ports and folders of the server, health checks and whether one is only for the start, whether it runs or did its job and ended, restarts, and the names of environment variables and of the secrets they refer to
- of a pod's labels only those that a service selects by
- services (and whether one has an address outside the cluster), ingresses, scheduled jobs, and how many network policies a namespace has
- whether Flux is ready, with the one word it gives as reason and since when. While Flux is busy with a part, also what it does there, and how long it may wait (`spec.timeout`)

When the cluster does not know a kind that every cluster has, the question failed: that is a gap. Only the two kinds of Flux may be unknown. If there still are findings about them, the note says so for one visit. If the next one can read the cluster, it takes them as gone.

Flux looks at each of its parts again every few minutes. For a moment that part is not ready then, and nothing is wrong. The parts that depend on it wait meanwhile. So while Flux is busy with a part, that is no finding.

- **Busy** means: the condition `Ready` is not `True`, and its reason is `Progressing` (Flux is at work on it) or `DependencyNotReady` (it waits for another part). Every other reason is a finding at once.
- **Too long** is 15 minutes. For a part that Flux is at work on it is `spec.timeout` when that is longer, but never more than one day. A part that waits for another one always has the 15 minutes, because its `spec.timeout` is not for waiting. So when the other part may take longer than that, the one that waits becomes a finding too. A finding says since when. The time is the `lastTransitionTime` of `Ready`.
- **When the round before failed**, Flux only tries again. That is a finding at once. A kustomization says it in `status.history`. A helmrelease counts it in `status.failures`, and mostly keeps that count when the next try goes well. So the count does not matter when the last version went well: the first entry of `status.history` is `deployed`, the condition `Released` is `True`, Helm did not go back to an older version (no condition `Remediated`), and no test failed or still runs (`TestSuccess`).
- **When the last good round of a kustomization is too old**, that is a finding at once too. Some rounds fail so early that Flux does not write them down, for example when it cannot load the source. Too old is more than twice `spec.interval` and 15 minutes, from the end of the last good round to the start of this one. If there was no round yet, we count from when the part was made.
- A kustomize-controller before 1.7.0 writes no rounds down. There we only wait for a part that was just made. Any other one that is not ready is a finding, also when Flux is only at work on it.
- After the server was off for a while, or a part was paused, the last good round is old. A visit in the first minutes after that can say "is not ready" about a part that is fine. The next visit takes it back.
- Without a time that we can read, or with one more than 5 minutes ahead of our clock, it is a finding at once. A time has to say its zone.
- In its first minute a new part can give another reason, such as `ArtifactFailed` or `SourceNotReady`, or none. A visit in that minute says that it is not ready.

A finding from before stays while Flux is busy with that part, because only the end of the round tells. If it took too long before, it now says "took too long before, and is not ready now", because it may have been ready in between. It is gone

- when Flux says that the part is ready,
- when a round ended well since the trouble began. For a helmrelease: when its last version went well, and Helm began it after that (`lastDeployed`),
- when the part was paused, and now Flux is busy with it again,
- when the part is no longer there.

Two settings that the note names:

- `runAsNonRoot` is a line in the setup of an app. With it the cluster refuses to start a container of that app as root.
- A network policy says which apps in the cluster may talk to which. Without one, every app can talk to every other.

### Which kubeconfig we refuse

`kubectl` signs in by itself with what is in the kubeconfig. We look through the file before the first call, and refuse

- one that names `exec` or `auth-provider`, because `kubectl` would start a program that is not in our list. We have no YAML reader, so the word counts in a comment too
- one that holds a backslash, an exclamation mark or signs that are not text, because then we cannot be sure
- one that somebody else could change before `kubectl` opens it. The file, and every folder above it up to `/`, must belong to root or to the account we run as, and nobody else may be able to write there. Folders that links lead through count the same. So does a folder that everybody may write in, like `/tmp`. A group with nobody else in it does not count
- a list of several files in `$KUBECONFIG`

We go by owner, group and mode. As root we also refuse one with an [access list](what-it-cannot-see.md).

## `web`

- Reads the nginx files, starting at `/etc/nginx/nginx.conf`. Not `nginx -T`, which needs root and prints everything the files hold. A file whose name looks like a secret, such as `credentials.conf`, or a link to one, stays shut, and the note says that sites may be missing.
- Runs `ss -Htlnp` once more, to find the ports to ask.
- Connects by TLS to each port nginx serves with a certificate, and to local ports 443, 6443 and 8443, reads the certificate and hangs up. It asks only addresses of this server: when the files name another, the note says that we did not ask there. To know its addresses, we read the list of its network cards. .NET also reads `/etc/resolv.conf` and the routes for that. It sends no request, and does not fetch a missing issuer from the address in the certificate. All of it together may take 60 seconds. This needs OpenSSL (`libssl`). Without one that works no port is asked, and the full note names the ports that we did not ask.
- Keeps server names, listen lines, the worker user, files it could not read, and where requests go: host and port only. A target that is not plainly that is counted and dropped. For each certificate the names and the end date.
