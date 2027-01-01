# Weekly note for testhost, 5 March 2030, 13:00 UTC

Things that are yours to decide: 8. We only looked.

There is no earlier weekly note to count from. The next one says what is new and what is gone since this one.

## Yours to decide
- `50d0146a1e3a3950`, `5953496c2fc8dc5a` 2 containers have rights that reach beyond the container: shop/db, shop/web. Whoever takes one over has a short way to the whole server.
- `8b17492e006d7944` node_exporter listens on port 9100 (tcp) on every network of this server. We cannot see whether a firewall or a login stops strangers. If nobody outside needs it, it should not be open.
- `c9827ab98a774e07` shop/db uses the server's own network. The rules between apps in the cluster do not hold for it.
- `da09e55e7c2dc149` The container shop/db is set to run as root. Some programs switch to another user by themselves: we only read the setup. If this one keeps root, a flaw in the app has more to work with.
- `23c4b3d4b4c6fc11` The container shop/web keeps crashing. That is a sign of something that needs a look.
- `6ea04c4ea8356dbe`, `0751e1c79498767c` 2 accounts are in a group that is as good as root: anna, deploy. Members can start a container that has the whole disk.
- `a200c5072501e36e`, `386b415a1cfd8752` 2 parts of Flux are paused, are not ready or take too long: infra, shop. Until that changes, new versions may not arrive there.
- and 1 more in the full note

## What we could not see
- Some certificates: we asked 127.0.0.1:443, 100.64.0.7:8443 and got none.
- Where some sites lead to: we did not understand 1 target in the web server's files (made of variables, or not a plain address).

Answers of yours that still hold: 0. The full note is `/srv/senn/visits/20300305T130000.000Z/note.md`.
To answer one: `senn answer ID intended --data /srv/senn`, or `wrong`. The ID is the code at the start of its line. A line with several IDs needs an answer for each.
