# Details on what Senn cannot see

Exact rules and rare cases for [what Senn cannot see](what-it-cannot-see.md).

## A program that hides

`ss` finds the program behind a port by looking through the open files of every process under `/proc`. We know three ways in which a program holds a port and `ss` does not find it, not even as root on the server itself:

- A thread of the program has a list of open files of its own, and the port is only in that one. `ss` looks at the list of the first thread.
- The program has sent the port to another one over a socket and closed its own copy, and the other one has not taken it yet. Until then no process has it.
- Something is mounted over the folder of the process under `/proc`. This is what an intruder does.

Such a port looks like one of the kernel's. So the note never says that a port is the kernel's. It says "probably", and only with a reason. Everywhere else it says that we found no program, and that one that hides looks the same. When the port is open beyond this server, it is a question like every other port, and it is rated no lower.

The account helps. The kernel tells everybody which account opened a port, whatever the program does to hide. What the kernel opens for itself belongs to root. The port of a WireGuard or vxlan device belongs to whoever brought the device up: root, or `systemd-network` when systemd does it. When any other account opened a port on which we found no program, we do not call it the kernel's, and the note names the account.

What the account does not tell:

- A program of root that hides still looks like the kernel. So does one that opened its port as root and works as another account since.
- When something else brings a device up, under an account that is neither of the two, its port is the kernel's all the same. The note then says that we found no program, and names that account.
- When we cannot read the account, we go by the other reasons alone. The same is true when two accounts share the port and one of them is root.
- In a container an account has a number alone, because the list of names there can be another one. So the note there still says that a port is perhaps that of a device, whichever account opened it.

A name can hide a program too. A program chooses its name, and `ss` before version 7.4 writes it as it is, also with a quote sign or a line break in it. A name counts only when all of it fits, to the end of the line. When it does not, the note says that there is a program with a name that we cannot read. It never says that there is none. A line that such a name puts into the answer of `ss` is no port. It counts as a line that we could not read. We cannot tell whether a name that we can read is true: every program can call itself `sshd`.

### When we think of the kernel

As root on the server itself, when no program holds the port, and root opened it or we cannot read who did. For a device it can also be `systemd-network`:

- It is 2049, the kernel's file server (NFS).
- There is a device of a network that we know, and it is the usual port of that network: 8472 (udp) for flannel and Cilium, 4789 (udp) for Calico, 51820 (udp) for flannel and Calico over WireGuard. Such a device is no reason for any other port.
- There is another WireGuard or vxlan device, and it is a UDP port on every address. Only as long as there are no more such ports than devices.
- It is 4789 (udp), and `dockerd` holds 2377 or 7946. Then it is the network between the servers of a swarm. Docker keeps the device in a network of its own, where we do not see it.
- Nobody chose the number: it is one that the system hands out, from 32768 on, and it is not known for a program. Not when the port may be that of a device, and there are too many to tell.

A port below 32768 that fits none of these is one where programs usually are, such as 5432, 6443, 8080 or 10250. There a program that hides is likelier than the kernel.

Any other account sees only its own programs, and root in a container only those of the container. Then we cannot tell a program from the kernel. Of a port without a name the note says that we cannot see what holds it. It never says "probably" there. When this server has a device whose usual port it is, it says what usually has that port on a server with such a device.

One device has one port. A device that is down has none. When there are more ports without a program than devices, one sentence names all of them, and none is called the port of the device, whatever its number is. 111 and 2049 are left out: rpcbind and NFS have these. When we could not read `/sys/class/net`, we know nothing of devices. That is not the same as none: no answer is asked again for it. A check-up as root on the server itself tells more. Leave out `--data` for it: each account keeps its own records, and what root writes into your folder is shut for you.

## Other web servers

A web server that we do not read can pass on to a port that listens on this server only, to one in your private network, or to a container without a port. When somebody from outside gets to it, and it gets to such a row, the note says so in the heading: "Only from this server, unless Caddy passes it on". One that runs in a container or in an app of the cluster is named with it: "unless Apache in container shop-admin passes it on".

What counts:

- Whatever holds port 80 or 443. It does not matter whether we know the program, and whether we see which one it is.
- An app in the cluster behind a service that is open to outside, when 80 or 443 is among the ports of that service: a load balancer, a node port or an external IP.
- On any other port, the ones we know by name: Caddy, Apache, HAProxy, Traefik, Envoy, lighttpd, OpenResty, Angie, LiteSpeed, Varnish, Squid, Kong, H2O, Pound, Hitch, stunnel, socat and rinetd. We recognise one by the program that holds a port, by its image, or by its service when the system does not name the programs. Then we do not know whether somebody from outside gets to it, and it counts all the same.
- nginx, for a port that no file we read under `/etc/nginx` names, and when it runs in a container.

ServiceLB, which opens the ports of k3s, does not count. It passes on only to its own service, and we read that one.

The files of nginx can stay when somebody moves to another web server. When we know every program that holds the port of such a site, and each is one of those above and not nginx, OpenResty or Angie, we do not count the site as open. Without root the system does not name the program. Then we take the port for nginx's, also when nginx was removed and another web server has it now. A check-up as root sees who has it.

A web server with another name, on another port, we do not recognise. When an nginx runs from other files than those under `/etc/nginx`, and these name the same ports, we take it for the one whose files we read.

When Docker, or a cluster on this server, did not let us in, a proxy can be among what we did not see. The headings say that too. A cluster also opens ports that the system does not list as listening, so rows can be missing. The note says it, and why we think that a cluster runs here. When the cluster let us list its apps, and not its services or its ingresses, the note says that a part is missing. Its apps do not get to a port that listens on this server only, unless one of them uses the server's own network.

## Your router or provider

A server at home has only a private IPv4 address, and so have many at a provider. The router or the provider can lead a public address to it, and we cannot see that from inside. So when no network interface has a public IPv4 address, or when we could not read the interfaces, a port on a private one stands under "From the private network, unless your router or provider passes it on". A port on a VPN interface, on loopback or on an address of IPv6 does not.

An address on a network between containers does not count as a public one of this server. Nor do 192.0.0.0/24, which a server with only IPv6 gives itself, and 198.18.0.0/15, a range for tests that some VPNs use.

When one interface has a public address, we do not say it. A provider could lead a second one to a private address there too. No finding comes or goes by this.

## Tunnels

A tunnel can make a port that listens on this server only reachable from somewhere else.

We know these by name: Cloudflare Tunnel (`cloudflared`), ngrok and Tailscale, and by name only: frp (`frpc`), bore, zrok, rathole and chisel. We recognise one by

- the image of a container that runs or is being restarted, in Docker or in the cluster,
- its service, when it is set to start with the server and has not failed,
- a port it listens on, when the system tells us which program holds it,
- for Tailscale, its own network interface.

We go by the name alone: another program that is also called `bore` or `chisel` is taken for the tunnel. We do not start it, ask it or read its files. So "Tailscale" in the note does not mean that anything is public. It can pass a port on to your private network (Serve) or to the internet (Funnel), and we do not read which. So in the table a port can be open to anywhere at most.

A tunnel in a container with a network of its own does not get to a port that listens on this server only.

What we do not recognise:

- a tunnel program that is not in this list, or that has another name here
- one that does not start with the server, for example because somebody started it by hand, when it listens on no port of its own or runs under another account. The system tells only root which program of another account holds a port. So a line under "Only from this server" says that a tunnel could pass on what is listed there. As root the line is about a tunnel that holds no port. Root does not see that one either. When we name a tunnel, the line speaks of another one
- SSH used as a tunnel, and a tunnel that starts on another machine and points here

`cloudflared` and `ngrok` only call out. A UDP port with a number that the system picked is their own connection and no way in. When we see the name of the program, there is no question about such a port. It is in the lists of the note and in the map, with its number and the name, because another program can have the same name. When we do not see the name, it is a question like every other port.

A number below 32768 stays a question also for these two, and so does every port of the other tunnel programs: they can wait for others.

When we recognise none, the note says "Only from this server and its containers" and "Only from this server". That is about the addresses and ports we saw, and no promise that there is no tunnel.
