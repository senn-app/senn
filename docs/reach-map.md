# The reach map

`reach.json` in each visit says what can reach what, and as whom. It is built from the same observations as the findings, without another look at the server.

Every field, with the values it can have, is in [`schema/reach.v0.schema.json`](../schema/reach.v0.schema.json). `format` says `senn.reach/v0`. A file without it is from an earlier version: Senn still reads it, and it has no reasons.

It says only what was seen from inside the server. Two things are always missing in this version, and the map says so itself: we cannot read the firewall, and we do not test from the internet.

## Nodes

`{ "id", "kind", "name", "zone" }`, and where it applies `seen`, `at_most`, `rests_on`, `iface`, `seen_by`, `doors`, `sockets` and `app`

| Kind | What it is |
|---|---|
| `listener` | An address and port. From `ss`, from ports Docker publishes, from ports the cluster opens on the server, and from targets in the web server's files. `seen_by` names the probes that saw it: with `web` alone, only the web server's files name it. `iface` is the network interface, when the system told us. |
| `site` | A name the web server or a cluster ingress serves. When it is served in more than one place, the widest counts. `doors` are the addresses and ports we know its zone from. `sockets` are the socket files it passes on to where no other site answers: which program does, we do not see |
| `container` | A Docker container. `app` is its Compose project, or itself |
| `workload` | What runs in the cluster, by namespace, kind and name |
| `service` | A service of the cluster that we found no pods for, when it has an address outside the cluster or a site of the web server leads to it. A cluster ingress that leads to it makes no node |
| `process` | A program that holds a listener |
| `account`, `group` | Who can do something. The account `everyone` stands for every account on the server |
| `credential_file` | A file whose name says it holds a secret. It was not opened |

## Zones

A listener, a site, a container, a workload and a service have a zone: what the thing says about itself. By itself a container has the zone `containers_only`, also when a published port leads to it. What comes in through something else is in [the ways in](#ways-in).

| Zone | Meaning |
|---|---|
| `anywhere` | All addresses, or a public one, on whatever interface: not limited by the program itself |
| `private_network` | A VPN interface or a private address |
| `this_server` | Loopback. A [tunnel](what-it-cannot-see.md#tunnels) can still pass such a port on |
| `containers_only` | A network between containers, or a container or an app by itself. This server gets there too |
| `unknown` | We could not tell. `rests_on` says why |

`rests_on` says why. For an address it is the step of our rule that decided. The first that fits counts:

| Step | `rests_on` | Zone |
|---|---|---|
| 1 | `loopback_interface`: a loopback address, or all addresses, on `lo` | `this_server` |
| 2 | `vpn_interface`: a private address, or all addresses, on an interface whose name begins with `tailscale` or `wg` | `private_network` |
| 3 | `container_interface`: the same on `docker0`, `docker_gwbridge`, `br-` and 12 hex digits, `cni0`, `flannel.` and a number, or a name that begins with `veth`. Only these names prove a network between containers | `containers_only` |
| 4 | `every_address` | `anywhere` |
| 5 | `not_an_address` | `unknown` |
| 6 | `loopback_address` | `this_server` |
| 7 | `private_address`, else `public_address` | `private_network`, else `anywhere` |

A program can be bound to one interface and to no address, such as `0.0.0.0%eth0`. Then it is as wide as the widest address of that interface. `rests_on` says `one_interface`, or one of the steps 1 to 3 when that one decided. When nobody told us the addresses, it says `interface_not_read`, and the zone is `unknown`.

What is not decided by an address:

| `rests_on` | Zone | Meaning |
|---|---|---|
| `socket_file` | `this_server` | A site on a socket file |
| `ingress` | `unknown` | A site the cluster serves. We do not see on which address |
| `nothing_listens` | `unknown` | The web server's files name it, and nothing listens there, or another web server does. Nobody comes in this way |
| `not_seen_here` | `unknown` | A target in the web server's files that we did not see on this server |
| `not_looked_up` | `unknown` | A target that is a name. We look up none. `localhost` is no name in that sense: it is this server, IPv4 and IPv6 |
| `listen_not_read` | `unknown` | A site whose listen line we did not understand, for example a range of ports |
| `no_open_port` | `containers_only` | A container or an app, by itself. The edges say which port or site leads to it, if any does |
| `no_network` | `containers_only` | Docker gives the container no network |
| `server_network` | `unknown` | It uses the server's own network, so we cannot tell which ports are its own |
| `other_containers_network` | `unknown` | It uses the network of another container, and the ports of that one lead to it too |
| `not_running` | `unknown` | We did not see it running. Docker shows no ports then, also not between two starts |
| `cluster_not_seen` | `unknown` | The cluster did not let us list its services or its ingresses |
| `outside_address` | `unknown` | A service of the type LoadBalancer, or one with external IPs, leads to it, and no port of this server that we saw |
| `no_pods` | `unknown` | A service of the cluster that a site leads to, and we found no pods for it |
| `swarm_network` | `unknown` | It is in the network called `ingress`, through which Docker Swarm opens ports |

In `senn view`, a row that leads to a target with `nothing_listens`, `not_seen_here`, `not_looked_up` or `no_pods` says so in `about_targets`, and so does one that leads to a socket file, because we do not see who answers there. Each is a sentence with the name of the target in it.

When two probes see the same port and say something else about it, the wider one counts. Two ways to write one address, such as `127.0.0.1` and `::ffff:127.0.0.1`, are one listener.

## Edges

`{ "from", "to", "kind", "probe", "seen_at" }`. Every edge names the probe that saw it and when.

| Kind | From → to |
|---|---|
| `held_by` | listener → process. When `ss` does not name the web server, its own files say where it listens, and the probe on the edge is `web` |
| `published_by` | listener → container or workload |
| `fronted_by` | site → listener it passes requests to |
| `serves` | listener → site that is served there, when another site passes on to that port |
| `routes_to` | site → workload it passes requests to, or container when the target is the container's own address, or another site over a socket file |
| `runs_as` | process → account |
| `member_of` | account → group |
| `can_read` | account or group → credential file, when the folders above let them in too |

## Ways in

From where something can be reached is the widest zone of everything that leads to it: a site leads to a port, a port to a container. The note goes by that. So a port that listens on 127.0.0.1 stands under "From anywhere" when a public site passes it on, and the line says both.

The order from wide to narrow is `anywhere`, `unknown`, `private_network`, `this_server`, `containers_only`. What we do not know may be open to anywhere, so only what we know to be open comes before it.

A site that passes on to another site of the same web server is followed to the end, over a port and over a socket file. Which of several sites on one port answers depends on the name that is asked for, so all of them count.

Each of these nodes has two answers:

- `seen` is that widest zone, by what we saw. It is the group in the note, with two exceptions. The note joins the ports of one program in one row, and that row stands where the widest of them is. And `containers_only` is the group "Only from this server and its containers". This server gets to what is in it too, so in the note it stands before "Only from this server". In that group is also what has the zone `this_server` when containers get to it as well: a port on loopback and on `docker0`, or one that a site on `docker0` passes on.
- `at_most` says how wide it can be at most, when something we did not read passes it on. It is the same as `seen` when nothing like that gets to it and to more. It is never narrower.

Where `seen` is `unknown`, `at_most` is `unknown` too. That means we could not tell where it is. A doubt about something we did see is another thing.

When `at_most` is wider than `seen`, the note says so in the heading: "Only from this server, unless Caddy passes it on". When that is true for only some rows of a group, the group has two headings. A row that a heading would name as the one who passes on has a heading of its own.

One doubt is only in the note and not in the map: that there is a tunnel we cannot see. A line under the heading "Only from this server" says so.

### What we did not read

`unread` lists what may pass on to something else. Only what somebody from outside gets to, or may get to, is in it.

| `what` | Meaning |
|---|---|
| `web_server`, `web_files` | The files of the web server, or some of them, by name |
| `web_targets` | Targets in them that are made of variables, or no plain address |
| `web_names` | Targets that are names |
| `web_listen` | Lines that say where it listens, and that we did not understand |
| `proxy` | [Another web server or proxy](what-it-cannot-see.md#other-web-servers) that we know by name. nginx is one too, when it holds a port that no file we read names. `by` says of each one in which container or app it runs. Without `in` it runs on the server itself |
| `web_port` | A program, a container or an app that holds port 80 or 443, or an app behind a service that is open to outside on one of them, and that we do not know by name |
| `proxy_port` | A port 80 or 443 whose program we could not see |
| `tunnel` | A [tunnel](what-it-cannot-see.md#tunnels). Which ports it passes on, we do not read |
| `listeners` | What listens on this server, or a part of it |
| `docker` | What runs in Docker, or a part of it |
| `cluster` | A cluster that we could not read. `names` says why we think that one runs here: a port that clusters use, a network interface of one, or `kubeconfig` when you gave us one. That `kubectl` is installed is no sign. When the cluster answered and did not let us list its services or its ingresses, `names` says which of the two. Then `reaches` is `not_loopback`, unless one of its apps uses the server's own network |
| `router` | Whether your router or provider passes ports on from outside. It is in the list when no network interface of this server has a public IPv4 address. When we could not read the interfaces it is there too, and `names` says `interfaces` |

`from` is the widest zone from where somebody gets to it. A proxy that only the private network reaches makes nothing wider than `private_network`. `unknown` counts as `anywhere`. A tunnel is always `anywhere`, also Tailscale: it can pass a port on to your private network only (Serve) or to anywhere (Funnel), and we do not read which.

`reaches` says to what it gets itself:

- `everything`: it runs on the server, or in a container that uses the server's own network, or we do not know.
- `not_loopback`: it runs in a container with a network of its own. From there it can get to other containers and to every address of the server, but not to loopback (127.0.0.0/8, `::1`, or a program bound to `lo`) and not to a socket file. A firewall can forbid that way, and we do not read the firewall.
- `private_addresses`: only what is in the private network by its IPv4 address. So it is with `router`. It does not get to a VPN interface, to loopback, or to an address of IPv6. A proxy on such an address is then open to `anywhere` at most, and so is what the proxy gets to.

When one interface has a public IPv4 address, we take it that people come in there, and `router` is not in the list. [What counts as one](what-it-cannot-see.md#your-router-or-provider) leaves out networks between containers and two ranges.

A proxy that starts with the server counts without a look at whether somebody from outside gets to it. Without root the system does not say which port is its own, so we cannot tell. `from` is `unknown` then.

The map does not know the way through a proxy that is itself a container, or through a tunnel. [What it cannot see](what-it-cannot-see.md) says more.

## Tunnels

`tunnels` lists the tunnel programs we recognised, by fixed names such as `cloudflared`. When there is one, a sentence in `caveats` says so too. It is no node and has no edges, because we cannot see yet which ports it passes on.

## Later

Not there yet: an export to BloodHound OpenGraph, the owners of more processes, and the firewall.
