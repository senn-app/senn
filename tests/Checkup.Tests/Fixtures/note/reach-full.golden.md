What can reach what

Ports whose program we could not see: 22. The system names the program behind a port only to the account that runs it, and to root. Ports that the system itself holds have no program.

Sites that we name no target for: 2. We name one only when the web server's files or the cluster give an address and a port.

**From anywhere**

Not read: the firewall of this server, which Senn does not read yet, and one of your provider or router. Not tried from outside. For a site we do not read whether it passes on only one path, or asks for a login first.

- For each of these 12 we know this from: the web server's files name it, and the web server listens on every address.
  - site shop.example.org, passed on to app web/shop
  - site blog.example.org, passed on to app web/blog
  - site wiki.example.org, passed on to app web/wiki
  - site photos.example.org, passed on to app web/photos
  - site notes.example.org, passed on to app web/notes
  - site forms.example.org, passed on to app web/forms
  - site status.example.org, passed on to app web/status
  - site search.example.org, passed on to app web/search
  - site mail.example.org, passed on to app web/mail
  - site files.example.org, passed on to app web/files
  - site www.example.org
  - site old.example.org
- For each of these 3 we know this from: it listens on every address.
  - port 22 (tcp): sshd
  - port 80 (tcp): nginx
  - port 443 (tcp): nginx
- port 2525 (tcp): container mail
  We know this from: Docker publishes it on every IPv4 address.
- port 5222 (tcp): chatd
  We know this from: it listens on the public address 203.0.113.9.
- port 6443 (tcp): k3s-server
  We know this from: it listens on every address.
- port 8096 (tcp): player
  We know this from: it listens on every IPv4 address.
- port 10250 (tcp): k3s-server
  We know this from: it listens on every address.

And 2 more in reach.json, beside this note's copy in the data folder.

**Not known**

We could not tell. These may be open to anywhere.

- container agent
  We know this from: it uses the server's own network. We cannot tell which of the server's ports are its own.

**From the private network, unless the web server or Tailscale passes it on**

We do not know who is in it. Not read: the firewall of this server. Not tried from there.

Not read: files of the web server (sites-enabled/private); whether Tailscale passes a port on to your private network only (Serve) or to anywhere (Funnel).

- For each of these 5 we know this from: it listens on the VPN interface tailscale0 (100.64.0.7).
  - port 443 (tcp)
  - port 5252 (tcp)
  - port 7010 (tcp)
  - port 7020 (tcp)
  - port 7030 (tcp)
- port 9443 (tcp): container admin
  We know this from: Docker publishes it on the private address 100.64.0.7.
- For each of these 2 we know this from: it listens on the VPN interface tailscale0 (fd00::7).
  - port 12001 (tcp)
  - port 12002 (tcp)

**Only from this server and its containers, unless the web server or Tailscale passes it on**

No way in from outside that we saw. Docker publishes no port for the containers listed without one. The cluster opens no port of this server for the apps listed without one, and no ingress names them. In a cluster of several servers, the others get to its apps and its network too. Not read: whether another container passes traffic on to those without a port, and the kind of network, if any.

Not read: files of the web server (sites-enabled/private); whether Tailscale passes a port on to your private network only (Serve) or to anywhere (Funnel).

- port 2650 (tcp): container courier
  We know this from: it listens on 127.0.0.1 and the container network docker0 (172.17.0.1). Docker publishes it.
- port 3128 (tcp): squid
  We know this from: it listens on the container network docker0 (172.17.0.1).
- container blog-db
- container shop-cache
- container shop-db
- app kube-system/app-01
- app kube-system/app-02
- app kube-system/app-03
- app kube-system/app-04
- app kube-system/app-05
- app kube-system/app-06
- app kube-system/app-07
- app kube-system/app-08
- app tools/app-09
- app tools/app-10
- app tools/app-11
- app tools/app-12
- app tools/app-13
- app tools/app-14
- app tools/app-15

And 10 more in reach.json, beside this note's copy in the data folder.

**Only from this server, unless the web server or Tailscale passes it on**

Not read: files of the web server (sites-enabled/private); whether Tailscale passes a port on to your private network only (Serve) or to anywhere (Funnel).
Another tunnel that somebody started could pass these on too. We run here without the right to see every program.

- For each of these 4 we know this from: the web server's files name it, and the web server listens on 127.0.0.1.
  - site in-1.example.org, passed on to app web/blog
  - site in-2.example.org, passed on to app web/wiki
  - site in-3.example.org, passed on to app web/photos
  - site in-4.example.org, passed on to app web/notes
- port 53 (tcp) on 127.0.0.1
- port 4101 (tcp) on 127.0.0.1: puma
- port 4102 (tcp) on 127.0.0.1: puma
- port 4103 (tcp) on 127.0.0.1: puma
- port 4104 (tcp) on 127.0.0.1: puma
- port 4105 (tcp) on 127.0.0.1: puma
- port 4106 (tcp) on 127.0.0.1: puma
- port 4107 (tcp) on 127.0.0.1: puma
- port 4108 (tcp) on 127.0.0.1: puma
- port 5432 (tcp) on 127.0.0.1
- port 5501 (tcp) on 127.0.0.1
- port 5502 (tcp) on 127.0.0.1
- port 5503 (tcp) on 127.0.0.1
- port 6444 (tcp) on 127.0.0.1
- port 7501 (tcp) on 127.0.0.1
- port 7502 (tcp) on 127.0.0.1

And 6 more in reach.json, beside this note's copy in the data folder.
