# The first visit

## Yours to decide

To answer one, type this on the server: `senn answer 3dde70 intended --data /srv/senn`, or `wrong` in place of `intended`. Each finding has its id beside it. A line with several ids needs an answer for each.

1. The cluster holds 2 ports of its own beyond this server and its private network: port 6443 (tcp, the cluster's own API) `3dde70`, port 10250 (tcp, the part of a cluster that runs on each server) `893933`. We cannot see the firewall, so we cannot tell who can get there.
   Rated high.
   What to do: Many firewalls close everything that no rule allows, so allow SSH and your websites first. If not everybody should reach them, let a firewall allow only you, and let that be one at your provider. One on the server itself can cut the cluster off: its apps use these ports too, through the server's own address. If the cluster has more servers, they need them too.
2. `6bed4d` The container agent runs as privileged. Whoever takes over this container has a short way to the whole server.
   Rated high. We do not know from where it can be reached, so we count it as open to anywhere. We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
   What to do: If the container can work without the privilege or the mount, take it away or give it a narrower one. If it needs it, answer "intended" and say why.
3. Programs listen on 2 ports, on addresses beyond this server and its private network: port 5222 (tcp) `ddf589`, port 41641 (udp, usually Tailscale) `453f4e`. We cannot see whether a firewall or a login stops strangers. What nobody outside needs should not be open.
   Rated medium.
   What to do: If nobody outside needs one, let its program listen on 127.0.0.1 or on the private network only. If you use Tailscale, leave port 41641 as it is. If you do not use Tailscale, find out what the program on port 41641 is.
4. `de7997` We cannot see what holds port 8096 (tcp) on every network of this server. We cannot see whether a firewall or a login stops strangers. If nobody outside needs it, it should not be open.
   Rated medium.
   What to do: To see what holds it, run the check-up as root on the server itself, without --data: each account keeps its own records. If a program holds it that nobody outside needs, and it is not how you sign in, let it listen on 127.0.0.1 or on the private network only. Many firewalls close everything that no rule allows, so allow SSH and your websites first.
   If nobody outside needs it, close it in a firewall at your provider. One on the server itself can also cut off what runs on it: a cluster, containers or a VPN.
5. `394064` Docker publishes port 2525 of mail on every network of this server. Docker sets its own firewall rules, so a firewall on the server may not stop it.
   Rated medium.
   What to do: If it should not be open to everybody: publish the port on 127.0.0.1 if only this server needs it, or let the web server pass it on if it is a website.
6. 4 containers are set to run as root: mail `537ce4`, admin `edc006`, blog-db `db16b9`, shop-db `9539e2`. Some programs switch to another user by themselves: we only read the setup. If one keeps root, a flaw in the app has more to work with.
   It stands here because of mail. Rated medium, and open to anywhere as far as we can see. We know this from: Docker publishes its port on this server as port 2525, on every IPv4 address.
   What to do: If an app can work without root, give its container a user of its own. Its files may need a new owner first.
7. `285b90` The image of agent (agent:3) has known holes with a fix: 1 critical, 4 high. Somebody who can reach the program may be able to use one. The scanner only compares version numbers: it cannot tell whether one can be used here.
   Rated medium. We do not know from where it can be reached, so we count it as open to anywhere. We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
   What to do: If you want the fixes, look whether a newer version is out. Fixed versions of the packages exist, but we cannot see whether an image has them. If none does, build the image anew or use another one.

And 9 more below, under "Everything we saw".

# The second visit

## Yours to decide

To answer one, type this on the server: `senn answer 3dde70 intended --data /srv/senn`, or `wrong` in place of `intended`. Each finding has its id beside it. A line with several ids needs an answer for each.

1. The cluster holds 2 ports of its own beyond this server and its private network: port 6443 (tcp, the cluster's own API) `3dde70`, port 10250 (tcp, the part of a cluster that runs on each server) `893933`. We cannot see the firewall, so we cannot tell who can get there.
   Rated high.
   What to do: Many firewalls close everything that no rule allows, so allow SSH and your websites first. If not everybody should reach them, let a firewall allow only you, and let that be one at your provider. One on the server itself can cut the cluster off: its apps use these ports too, through the server's own address. If the cluster has more servers, they need them too.
2. `6bed4d` The container agent runs as privileged. Whoever takes over this container has a short way to the whole server.
   Rated high. We do not know from where it can be reached, so we count it as open to anywhere. We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
   What to do: If the container can work without the privilege or the mount, take it away or give it a narrower one. If it needs it, answer "intended" and say why.
3. Programs listen on 3 ports, on addresses beyond this server and its private network: port 5222 (tcp) `eadfcf`, port 8096 (tcp) `de7997`, port 41641 (udp, usually Tailscale) `453f4e`. We cannot see whether a firewall or a login stops strangers. What nobody outside needs should not be open.
   Rated medium.
   What to do: If nobody outside needs one, let its program listen on 127.0.0.1 or on the private network only. If you use Tailscale, leave port 41641 as it is. If you do not use Tailscale, find out what the program on port 41641 is.
   You answered this on 5 March 2030 for port 8096 (tcp). It has changed since, so we ask again. Your answer was: intended, because "the music at home". Then: a program we could not see. Now: player.
   You answered port 5222 (tcp) for 203.0.113.9 on 5 March 2030: intended, because "our chat". That was for chatd. It is at another address now, so we ask again.
4. `394064` Docker publishes port 2525 of mail on every network of this server. Docker sets its own firewall rules, so a firewall on the server may not stop it.
   Rated medium.
   What to do: If it should not be open to everybody: publish the port on 127.0.0.1 if only this server needs it, or let the web server pass it on if it is a website.
5. 4 containers are set to run as root: mail `537ce4`, admin `edc006`, blog-db `db16b9`, shop-db `9539e2`. Some programs switch to another user by themselves: we only read the setup. If one keeps root, a flaw in the app has more to work with.
   It stands here because of mail. Rated medium, and open to anywhere as far as we can see. We know this from: Docker publishes its port on this server as port 2525, on every IPv4 address.
   What to do: If an app can work without root, give its container a user of its own. Its files may need a new owner first.
6. `285b90` The image of agent (agent:3) has known holes with a fix: 1 critical, 4 high. Somebody who can reach the program may be able to use one. The scanner only compares version numbers: it cannot tell whether one can be used here.
   Rated medium. We do not know from where it can be reached, so we count it as open to anywhere. We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.
   What to do: If you want the fixes, look whether a newer version is out. Fixed versions of the packages exist, but we cannot see whether an image has them. If none does, build the image anew or use another one.
7. `c41cf1` The image of mail (mail:2) has known holes with a fix: 12 high, and there is a way in from anywhere.
   Rated medium. We know this from: Docker publishes its port on this server as port 2525, on every IPv4 address.
   What to do: the same as for 6.

And 9 more below, under "Everything we saw".

## Since the last visit

new: 2, gone: 1, still there: 21, not checked this time: 1

New:

- chatd listens on port 5222 (tcp) on the public address 203.0.113.10
- 1 stopped container belongs to no project

Gone. This is what the last note said about it:

- chatd listens on port 5222 (tcp) on the public address 203.0.113.9

Ports and sites that raise no question, and are new or have another program behind them:

- Another program: port 443 (tcp) on every address. Then: nginx. Now: caddy.
- New: port 7040 (tcp) on the VPN interface tailscale0 (100.64.0.7): a program we could not see. It can be reached from the private network.
