# Weekly note for testhost, 5 March 2030, 17:00 UTC

New since the last weekly note: 1. Gone: 1. Asked again: 1. Things that are yours to decide: 9. We only looked.

## New since the last weekly note
- `014c4f16ef09b311` We cannot see what holds port 9200 (tcp) on every network of this server. Databases and admin tools use this port. We cannot see whether a firewall or a login stops strangers.

## Gone since then, in the words of the last note about it
- We cannot see what holds port 9300 (tcp) on every network of this server (came and went)

## Asked again
- `8b17492e006d7944` nc listens on port 9100 (tcp) on every network of this server. We cannot see whether a firewall or a login stops strangers. If nobody outside needs it, it should not be open. You answered this on 5 March 2030 for port 9100 (tcp). It has changed since, so we ask again. Your answer was: intended. Then: node_exporter. Now: nc.

## Changed or worse since the last weekly note
- `7ae901bbac3461ba` The disk at / is 96 % full. When it is full, databases stop writing. Then: 86 % full. Now: 96 % full.

## Still yours to decide
- `50d0146a1e3a3950`, `5953496c2fc8dc5a` 2 containers have rights that reach beyond the container: shop/db, shop/web
- `c9827ab98a774e07` shop/db uses the server's own network
- `da09e55e7c2dc149` The container shop/db is set to run as root
- `23c4b3d4b4c6fc11` The container shop/web keeps crashing
- `6ea04c4ea8356dbe`, `0751e1c79498767c` 2 accounts are in a group that is as good as root: anna, deploy
- `a200c5072501e36e`, `386b415a1cfd8752` 2 parts of Flux are paused, are not ready or take too long: infra, shop

## What we could not see
- Some certificates: we asked 127.0.0.1:443, 100.64.0.7:8443 and got none.
- Where some sites lead to: we did not understand 1 target in the web server's files (made of variables, or not a plain address).

Answers of yours that still hold: 0. The full note is `/srv/senn/visits/20300305T170000.000Z/note.md`.
To answer one: `senn answer ID intended --data /srv/senn`, or `wrong`. The ID is the code at the start of its line. A line with several IDs needs an answer for each. What is gone needs none.
