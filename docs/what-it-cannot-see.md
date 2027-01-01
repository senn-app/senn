# What it cannot see

The note says what one visit could not see. This page is about what this version never looks at, on any server: logs, the firewall, whether a backup works, and more. Rare cases and exact rules are in [what-it-cannot-see-details.md](what-it-cannot-see-details.md).

| Not looked at | Why |
|---|---|
| Known holes in the images of Docker containers, unless you turn that on | It needs [a scanner and its lists](known-holes.md) |
| Known holes in the images of the cluster | Only root can read them, and we do not read them yet when we run as root either |
| Known holes in Java archives, unless you turn that on too | It needs a second list |
| Whether your system itself still gets security updates | We do not know when its support ends. After that no update waits any more, and that is no good sign |
| All known holes in an image whose system gets no more updates | Nobody writes them down any more. The note names such images |
| Whether an update from another archive than the system's own closes a known hole | Docker's archive, for example, does not say it. When we can tell whose archive it is, the note names the packages |
| Whether the lists of every archive still load | We go by the newest of them. When one archive stops loading and the others go on, all lists look fresh to us, and what waits in that one is missing |
| Programs that still run in their old version after an update | The old one goes on, with its hole, until somebody restarts it. That is so for the Docker of Ubuntu and Debian (`docker.io`), and on Debian and Ubuntu 22.04 for SSH, nginx and databases after an update of a library that they use. We only read whether the system asks for a restart, and Debian does not do that by itself |
| Programs that did not come from the packages of the system | We do not see what you installed with `npm` or `pip` or by hand, and whether it is old |
| Whether somebody already uses a known hole for attacks | The scanner does not say it |
| The content of files, also of files that look like secrets | We never open them |
| Logs | They can hold secrets, and we have not built a way to read them |
| Kubernetes secrets and config maps | We never ask for them |
| The firewall | Reading it needs root, and we do not read it yet when we run as root either. The reach map says so every time |
| How people can sign in over SSH: with a password or only with a key, and whether as root | We show port 22, and do not read the settings of SSH yet |
| What lies in the folders that a container gets from the server | We do not look into them. We name one only when it gives the container power over the server: `docker.sock`, and `/`, `/etc`, `/run` or `/var/run` when the container may write there. There can be a key in any other one. On a server with Coolify, Coolify's own container holds a key that signs in as root on that server |
| Other ways in which a container gets power over the server | We name `privileged` and the folders above. We do not say yet when it has a right such as `SYS_ADMIN`, or when it sees the processes of the server |
| Containers of rootless Docker and of Podman | We ask Docker at `/var/run/docker.sock` only, or at the socket you name |
| Whether a container is healthy | We see that it has a health check, and not what the check says. The note says nothing when Docker calls the container unhealthy |
| A service that the system starts again and again | We ask for the services that have failed. One that waits for its next start is not among them |
| The health of a disk or a RAID | We only look at how full a disk is |
| Ports of UDP-Lite and SCTP | We look at TCP and UDP only |
| The view from the internet | We only look from inside the server |
| Where a proxy that is itself a container leads to | We read the files of an nginx on the server. A proxy in a container has its own, or asks Docker. The containers behind it stand under "Only from this server and its containers". When we know its image, [the heading names it](#other-web-servers) |
| What kind of network a container is in | Docker names the network and not its kind. Some kinds give a container an address of its own outside this server |
| Which ports belong to a container on the server's own network, or on the network of another container | Docker does not say it. Such a container stands under "Not known" |
| Which ports a tunnel passes on | We [recognise some tunnel programs](#tunnels) and say so in the note. We do not read yet what they pass on |
| Whether a backup exists or can be restored | We only see scheduled jobs in the cluster whose name sounds like a backup. A job that is switched off or never ended well counts as one too, and a backup made another way looks like none |
| What a pod does before it starts (an init container), once that has ended | Such a step counts while it runs, or while it fails and starts again. Then it is over, and we leave it out |
| Volumes of plain Docker containers | The rule about data without a backup covers the cluster only |
| Which user a program really runs as | We read the setup. When neither a Docker container nor its image sets a user, it starts as the container's root, but some switch to another user by themselves. The cluster does not tell us what an image sets, so there we say "does not declare" |
| What a kubeconfig that runs a program to sign in would show | We refuse it, because `kubectl` would start a program that is not in our list |
| Whether a web server is running, when we cannot see what listens | Then the reach map goes by the files alone |
| Where a name leads that nginx passes on to | We look up no names. The note says it |
| Whether a site passes on only one path, or asks for a login first | We read where a site leads, and not under which conditions |
| Which ports a Docker Swarm opens, and the addresses of a LoadBalancer in the cluster | Docker does not say it of a container. What such a service leads to stands under "Not known" |
| Web servers other than nginx, and ingress types other than the standard one | Not read yet. Their ports are still seen, and [the note names those we know](#other-web-servers). Of their certificates we see only the one that comes when nobody names a site. Behind Traefik that is often one that Traefik made for itself. So we do not say when the certificate of a site behind them ends |
| The certificates with which `kubectl` and the parts of k3s sign in | They end after a year, and k3s renews them only when it starts. We do not look at them yet |
| Certificates that no program on this server serves | We read a certificate from the port that serves it: the ports nginx names, and 443, 6443 and 8443 |
| Whether a certificate is still there, when only the list of ports led us to it and its program is down | Nothing answers on the port then, and no file names it. A finding about it counts as gone |
| Whether Docker was removed or has only stopped, when it is away for two visits in a row | On the first of them the note says that it was there the last time, and keeps its findings. From the second one on they count as gone |
| Programs that hold a port, when they belong to somebody else | The system tells that only to root. The reach map counts them |
| A program that hides the port it holds, also from root | We ask `ss`, and `ss` does not find it either. [Three ways to hide](#a-program-that-hides) |
| Which port a WireGuard or vxlan device of the kernel has | We read what kind of device it is and whether it is up, and not its number. [When we name it](#when-we-think-of-the-kernel) |
| Files outside `/home`, `/srv`, `/opt`, `/etc` and `/var/www`, or deep inside them | To keep a visit short. [The limits](probes.md#hostbasics) are eight folders in `/home` and five elsewhere. The note says when something was cut short |
| Files in folders called `node_modules`, `.git`, `proc` or `sys` | The search for files that look like secrets skips these folders, and the note does not list them as a gap |
| Who can change the files that a kubeconfig names | It can name a file with a token, a key or a certificate (`tokenFile`, `client-key`, `certificate-authority`), and `kubectl` reads them, as root too. We look only at who can change the kubeconfig itself |
| Whose a file really is, in a container with accounts of its own | The files of all accounts outside show the same owner there. So we name that one, and print no command: it could not work |
| Who is on an access list of a file (`setfacl`) | We read owner, group and mode. As root, Senn refuses a data folder, a kubeconfig, a program and a list when they or a folder above them carry such a list. As another user it does not, and does not say so |
| Other ways to let an account change a file | A mount can name another owner than the one there is, a network drive can keep access lists of its own kind (NFS), and a directory service can put accounts into a group. Senn goes by what the system says and by `/etc/passwd` and `/etc/group` |

Most visits take seconds. In the worst case, when each of the six probes runs into its limit of three minutes, a visit takes about 18 minutes. With thousands of open ports it takes longer, because the work after the probes has no limit of its own. With [`known-holes`](known-holes.md) turned on it can be 10 more. [A second opinion](second-opinion.md) comes on top, if you turned one on.

## A program that hides

`ss` finds the program behind a port by looking through the open files of every process under `/proc`. We know three ways in which a program holds a port and `ss` does not find it, not even as root on the server itself. Such a port looks like one of the kernel's, so the note never says that a port is the kernel's: it says "probably", and only with a reason. Everywhere else it says that we found no program, and that one that hides looks the same. [Three ways to hide, how the account helps, and program names](what-it-cannot-see-details.md#a-program-that-hides).

### When we think of the kernel

Only as root on the server itself, when no program holds the port, and root (or `systemd-network` for a device) opened it or we cannot read who did. Any other account sees only its own programs, and root in a container only those of the container; of a port without a name the note never says "probably" there. [The five cases, device counts and limits](what-it-cannot-see-details.md#when-we-think-of-the-kernel).

## Other web servers

A web server that we do not read can pass on to a port that listens on this server only, to one in your private network, or to a container without a port. When somebody from outside gets to it, and it gets to such a row, the note says so in the heading: "Only from this server, unless Caddy passes it on". On port 80 and 443 every program counts as a web server, on other ports only those we know by name, such as Caddy and Traefik. [All of them, leftover nginx files, and unread clusters](what-it-cannot-see-details.md#other-web-servers).

## Your router or provider

A server at home has only a private IPv4 address, and so have many at a provider. The router or the provider can lead a public address to it, and we cannot see that from inside. So when no network interface has a public IPv4 address, or when we could not read the interfaces, a port on a private one stands under "From the private network, unless your router or provider passes it on". [Which addresses count as public](what-it-cannot-see-details.md#your-router-or-provider).

## Tunnels

A tunnel can make a port that listens on this server only reachable from somewhere else. We recognise Cloudflare Tunnel (`cloudflared`), ngrok, Tailscale, frp (`frpc`), bore, zrok, rathole and chisel, and do not read what they pass on. When we recognise none, "Only from this server" is about the addresses and ports we saw, and no promise that there is no tunnel. [How we recognise tunnels, what we miss, and outbound UDP ports](what-it-cannot-see-details.md#tunnels).
