# Check-up of testhost, 5 March 2030

We looked at 2 areas of this server. We only looked.
What we saw there: running Docker containers: 4, images searched for known holes: 4, of these with holes that have a fix: 3, age of the list of known holes: 2 days.
Things that are yours to decide: 2.
We could look into every area, but into some only in part: 1. What is missing is listed below.

## Yours to decide

To answer one, type this on the server: `senn answer 424454 intended`, or `wrong` in place of `intended`. Each finding has its id beside it.

1. `424454` The image of proxy (shop:1) has known holes with a fix: 3 high, and there is a way in from anywhere. Somebody who can reach such a program may be able to use one. The scanner only compares version numbers: it cannot tell whether one can be used here.
   Rated medium. We know this from: Docker publishes its port on this server as port 443, on every IPv4 address.
   What to do: If you want the fixes, look whether a newer version is out. Fixed versions of the packages exist, but we cannot see whether an image has them. If none does, build the image anew or use another one.
2. `83d0b1` The image of shop (shop:1) has known holes with a fix: 13 critical, 118 high.
   Rated medium. No way in from outside that we saw, unless container proxy passes it on. We know this from: Docker publishes no port for it.
   What to do: the same as for 1.

And 1 more below, under "Everything we saw".

## What we would do, if you let us

Nothing in what we could see. What we could not see is listed under "What we could not see".

## What can reach what

**From anywhere**

Not read: the firewall of this server, which Senn does not read yet, and one of your provider or router. Not tried from outside.

- port 443 (tcp): container proxy
  We know this from: Docker publishes it on every IPv4 address.

**Only from this server and its containers, unless container proxy passes it on**

No way in from outside that we saw. Docker publishes no port for the containers listed without one. Not read: whether another container passes traffic on to those without a port, and the kind of network, if any.

Not read: whether container proxy passes on what comes in on its port for web pages.

- container db
- container queue
- container shop

## What we could not see

We saw these only in part:

- Known holes in the images of Docker containers
  - The image of cache: trivy ended with an error.
  - Java archives in the images: the scanner for known holes (trivy) does not look into them unless you turn that on. If you want that, type on the server: senn plugin on known-holes --java, with --program and --list. It needs a second list. The page docs/known-holes.md of Senn has the command for it.

## Everything we saw

Each line has the id of its record. The records are in the data folder.

**Out of date: 3**

- `4244549e53e72404` The image of proxy (shop:1) has known holes with a fix: 3 high, and there is a way in from anywhere
- `83d0b1d4c60b3fac` The image of shop (shop:1) has known holes with a fix: 13 critical, 118 high
- `f69d1c406a6b65aa` The image of db (db:17) has known holes with a fix: 9 high

The pages that this note names are here: https://github.com/senn-app/senn/tree/main/docs
