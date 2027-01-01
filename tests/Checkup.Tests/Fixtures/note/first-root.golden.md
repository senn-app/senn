# Check-up of testhost, 5 March 2030

We looked at 6 areas of this server. We only looked.
What we saw there: listeners: 8, running Docker containers: 2, apps in the cluster: 2 (namespaces: 1), scheduled jobs: 1, of these with a name like a backup: 1, sites: 3.
Senn only reads with the kubeconfig you gave it, even if it allows more.
Things that are yours to decide: 10.
We could look into every area, but into some only in part: 1. What is missing is listed below.

## Yours to decide

To answer one, type this on the server as root: `senn answer 154d99 intended --data /srv/senn`, or `wrong` in place of `intended`. Each finding has its id beside it. A line with several ids needs an answer for each.

1. `154d99` Docker publishes port 5432 of db on every network of this server. Docker sets its own firewall rules, so a firewall on the server may not stop it.
   Rated high.
   What to do: If it should not be open to everybody: publish the port on 127.0.0.1 if only this server needs it, or let the web server pass it on if it is a website.
2. 2 containers have rights that reach beyond the container: shop/db `50d014`, shop/web `595349`. Whoever takes one over has a short way to the whole server.
   It stands here because of shop/db. Rated high. We do not know from where it can be reached, so we count it as open to anywhere. We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
   What to do: If a container can work without the privilege or the mount, take it away or give it a narrower one. If it needs it, answer "intended" and say why.
3. `8b1749` node_exporter listens on port 9100 (tcp) on every network of this server. We cannot see whether a firewall or a login stops strangers. If nobody outside needs it, it should not be open.
   Rated medium.
   What to do: If nobody outside needs it, let the program listen on 127.0.0.1 or on the private network only.
4. `e31d7d` We found no program that holds port 51820 (udp, usually WireGuard) on every network of this server. A program that hides from us looks the same. We cannot see whether a firewall or a login stops strangers. If nobody outside needs it, it should not be open.
   Rated medium.
   What to do: If you use WireGuard, leave port 51820 as it is. Many firewalls close everything that no rule allows, so allow SSH and your websites first. If nobody outside needs it, close it in a firewall at your provider. One on the server itself can also cut off what runs on it: a cluster, containers or a VPN.
5. `c9827a` shop/db uses the server's own network. The rules between apps in the cluster do not hold for it.
   Rated medium. We do not know from where it can be reached, so we count it as open to anywhere.
   What to do: If it does not need the server's own network, take that out of its setup. Monitoring and network tools often need it.
6. `da09e5` The container shop/db is set to run as root. Some programs switch to another user by themselves: we only read the setup. If this one keeps root, a flaw in the app has more to work with.
   Rated medium. We do not know from where it can be reached, so we count it as open to anywhere. We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
   What to do: If the app can work without root, give the container a user of its own. Its files may need a new owner first.
7. `23c4b3` The container shop/web keeps crashing. That is a sign of something that needs a look.
   Rated medium, and open to anywhere as far as we can see. We know this from: the cluster opens port 30080 of this server for it, on the server's own addresses.
   What to do: If you do not know why, look at its last log lines. Low memory and a missing setting are the usual reasons.

And 10 more below, under "Everything we saw".

## What we would do, if you let us

- /srv/shop/.env can be read by every account on this server. By its name it holds a secret. We did not open it.
  What to do: If the others do not need to read it, let only its owner read it. A program that reads it as another account stops working then.
  After that: Only the owner can read the file.
  Can be undone: yes. Give the file its old permissions back.
- 2 containers do not declare a non-root user: shop/db-backup, shop/web. They may already run as another user: we only read the setup.
  What to do: If an image can run as another user, set runAsNonRoot, so that the cluster refuses to start it as root. Try it on one app first: an image that needs root will not start with it.
  After that: The cluster checks at every start that it does not run as root.
  Can be undone: yes. Take the setting out again.
- Containers without a health check while they run are in 2 places (each a namespace, a Compose project or a single container): shop, db. When one of these containers hangs, the server does not notice by itself.
  What to do: If you want to notice when a container hangs, add a small check that asks the app in it whether it works.
  After that: A broken app is noticed, and an update that breaks it can be taken back.
  Can be undone: yes. Take the health check out again.
- Unused Docker images and build leftovers take up about 30.5 GB.
  What to do: If you do not need them, remove the images that no container uses, and the build cache. What you still want has to be downloaded or built again.
  After that: The space is free again.
  Can be undone: no. Images that were removed have to be downloaded or built again.

## What can reach what

Ports for which we found no program: 5. The system itself holds some ports, as it does for WireGuard and for folders that it shares (NFS). A program that hides from us looks the same.

**From anywhere**

Not read: the firewall of this server, which Senn does not read yet, and one of your provider or router. Not tried from outside. For a site we do not read whether it passes on only one path, or asks for a login first.

- site shop.example.org, passed on to app shop/web, 127.0.0.1:3000, 127.0.0.1:3001 (nothing listens there), the socket file /run/php.sock (we do not see who answers)
  We know this from: the web server's files name it, and the web server listens on every IPv6 address. The cluster serves it too.
- site www.shop.example.org, passed on to 127.0.0.1:3000, 127.0.0.1:3001 (nothing listens there), the socket file /run/php.sock (we do not see who answers)
  We know this from: the web server's files name it, and the web server listens on every IPv6 address.
- port 22 (tcp): sshd
  We know this from: it listens on every IPv4 address.
- port 443 (tcp): nginx
  We know this from: it listens on every IPv6 address.
- port 5432 (tcp): container db
  We know this from: Docker publishes it on every address.
- port 8080 (tcp): app shop/web
  We know this from: the cluster opens it on the server's own addresses.
- port 9100 (tcp): node_exporter
  We know this from: it listens on every address.
- port 30080 (tcp): app shop/web
  We know this from: the cluster opens it on the server's own addresses.
- port 51820 (udp)
  We know this from: it listens on every IPv4 address.
- port 3000 (tcp): container shop-app
  We know this from: Docker publishes it on 127.0.0.1. These sites pass it on: shop.example.org, www.shop.example.org.

**Not known**

We could not tell. These may be open to anywhere.

- app shop/db
  We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.

**From the private network, unless the web server or app shop/web passes it on**

We do not know who is in it. Not read: the firewall of this server. Not tried from there.

Not read: targets in the web server's files that we did not understand (1); whether app shop/web passes on what comes in on its port for web pages.

- port 8443 (tcp)
  We know this from: it listens on the VPN interface wg0 (100.64.0.7).

**Only from this server and its containers, unless the web server or app shop/web passes it on**

No way in from outside that we saw.

Not read: targets in the web server's files that we did not understand (1); whether app shop/web passes on what comes in on its port for web pages.

- port 53 (tcp)
  We know this from: it listens on the container network docker0 (172.17.0.1).

**Only from this server, unless the web server passes it on**

Not read: targets in the web server's files that we did not understand (1).
A tunnel that holds no port of its own could pass on what is listed here. We do not look for one yet.

- port 53 (udp) on 127.0.0.53
- port 5432 (tcp) on 127.0.0.1

Containers and apps that we did not see running: watcher. We cannot tell from where they could be reached, and they are not in the lists.

Jobs that did their work and ended: shop/db-backup. Nothing answers there, so they are not in the lists.

1 site is in the web server's files, but nothing listens where they say, or another web server does. It is not in the lists.

## What we could not see

We saw these only in part:

- Sites the web server fronts, and when certificates end
  - Where some sites lead to: we did not understand 1 target in the web server's files (made of variables, or not a plain address).
  - Some certificates: we asked 127.0.0.1:443, 100.64.0.7:8443 and got none.

## Everything we saw

Each line has the id of its record. The records are in the data folder.

**Secrets in the wrong place: 1**

- `881ac662af1c74da` /srv/shop/.env can be read by every account on this server

**Too much privilege: 8**

- `50d0146a1e3a3950` The container shop/db runs as privileged
- `5953496c2fc8dc5a` The container shop/web can use the Docker socket
- `da09e55e7c2dc149` The container shop/db is set to run as root
- `6ea04c4ea8356dbe` The account anna is in the group docker, which is as good as root
- `0751e1c79498767c` The account deploy is in the group docker, which is as good as root
- `63111fee8568bd65` The container shop/db-backup (dump) does not declare a non-root user
- `c4f35cd80c6344a7` The container shop/web does not declare a non-root user
- `dab86c02d8428ab1` No user is set for the container db, so it starts as the container's root

**Too much reachable: 4**

- `154d995de08e6954` Docker publishes port 5432 of db on every network of this server
- `8b17492e006d7944` node_exporter listens on port 9100 (tcp) on every network of this server
- `e31d7dd25c71c405` We found no program that holds port 51820 (udp, usually WireGuard) on every network of this server. A program that hides from us looks the same
- `c9827ab98a774e07` shop/db uses the server's own network

**Failing quietly: 4**

- `23c4b3d4b4c6fc11` The container shop/web keeps crashing
- `a200c5072501e36e` The Flux kustomization infra is paused
- `386b415a1cfd8752` The Flux kustomization shop is not ready
- `f591748f6a3295e1` The service nightly-report.service has failed

**Out of date: 1**

- `e7c9ec9d4c4a22d2` 44 security updates from Ubuntu's extended support (ESM) are not installed

**No way back: 2**

- `5315897f05d761d0` 2 of 3 containers in the namespace shop have no health check (db, db (side))
- `5e7f796ca4c7d82c` The container db has no health check

**Housekeeping: 4**

- `7ae901bbac3461ba` The disk at / is 86 % full
- `83683070d5600c4e` Unused Docker images and build leftovers take up about 30.5 GB
- `1b76a9f5cdac36e8` 1 stopped container belongs to no project
- `55baa9124f0518f6` 2 Docker volumes belong to no container
