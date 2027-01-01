# Weekly note for testhost, 5 March 2030, 14:00 UTC

New since the last weekly note: 0. Gone: 0. Asked again: 0. Things that are yours to decide: 7. We only looked.

Nothing new and nothing gone since the last weekly note, as far as we could look.

## Still yours to decide
- `50d0146a1e3a3950`, `5953496c2fc8dc5a` 2 containers have rights that reach beyond the container: shop/db, shop/web
- `c9827ab98a774e07` shop/db uses the server's own network
- `da09e55e7c2dc149` The container shop/db is set to run as root
- `23c4b3d4b4c6fc11` The container shop/web keeps crashing
- `6ea04c4ea8356dbe`, `0751e1c79498767c` 2 accounts are in a group that is as good as root: anna, deploy
- `a200c5072501e36e`, `386b415a1cfd8752` 2 parts of Flux are paused, are not ready or take too long: infra, shop
- `7ae901bbac3461ba` The disk at / is 86 % full. When it is full, databases stop writing.

## What we could not see
- Some certificates: we asked 127.0.0.1:443, 100.64.0.7:8443 and got none.
- Where some sites lead to: we did not understand 1 target in the web server's files (made of variables, or not a plain address).

Answers of yours that still hold: 1. The full note is `/srv/senn/visits/20300305T140000.000Z/note.md`.
To answer one: `senn answer ID intended --data /srv/senn`, or `wrong`. The ID is the code at the start of its line. A line with several IDs needs an answer for each.
