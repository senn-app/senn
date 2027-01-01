# Details on known holes

Extra details for [known holes in your images](known-holes.md).

## What the note says

| What was found | We rate it |
|---|---|
| A critical hole with a fix | medium |
| Only high ones with a fix | low |
| The same, and we see a way in to the container from anywhere | one step higher |
| Holes without a fix, and milder ones | no finding, only counted in the record |

A way in is a port that Docker opens on a public address, or a site of the web server that leads to the container. One public address is enough. When we do not know whether there is one, nothing gets higher. When we saw ways in, nothing gets lower until we saw each of them closed. For that we have to read again whatever we could read on any visit that saw it. A file that came after the first of those visits has to be read too, because the site may be in it. The note says what is missing. A way in that we never saw keeps nothing up: it can be open, and the line of the finding says "unless ... passes it on".

"Yours to decide" has a line for each of the three worst images, with the containers that use it. All other images share one line, with the numbers of the worst of them. An answer is still for one container.

A container that is not running is skipped. What we found in it stays, and so does your answer. We look again when it runs. The note names such a container under "What we could not see", unless another one that runs uses the same image: then we did look into it.

When Trivy finds nothing in an image that it knows how to search, the note says that we did not look into it. That is not the same as an image without holes.

The record names the three worst. When we ask again after your answer is in [the table of all rules](answers-details.md#what-counts-for-each-rule).

## Get Trivy

If it speaks of "no properly formatted" lines, the list does not name your file or did not arrive whole.

`--no-same-owner` makes the file yours. Without it, root gets a file that belongs to the account that packed it, and Senn starts no program that somebody else could change. When an old `trivy` in `~/bin` belongs to somebody else, `mv` may ask whether to replace it: answer `y`.

## Load the lists

A call loads nothing while the list you have is new enough. Each list names the time from which Trivy looks for the next one, so running it more often does no harm.

## Turn it on

With `sudo senn plugin on known-holes --program ~/bin/trivy --list ~/trivy-lists` your shell puts your own home folder in the place of each `~`, before root sees it. Your account can change what is there, so Senn refuses it and says whose it is. In a login as root (`sudo -i`), `~` is root's home folder. Do not copy the lists there: the copy gets old. Load them as root, with [the same lines](known-holes.md#load-the-lists).

Every visit reads the images of all running containers again, one after the other. One takes about 5 to 15 seconds. After 8 minutes we begin with no other, and the note names those we did not get to.

## What we cannot keep it from

- **Memory.** No image we tried took trivy more than 400 MB. We set no limit.
- **When Senn is killed outright,** trivy goes on to its end, and up to 1 GB can stay in `tmp/` of the data folder. The next scan more than an hour later removes it.
- **A script in its place.** Name the program itself. If Senn has to stop a script, what the script started may go on.
- **Docker's own files.** For each image Trivy asks Docker for a copy. Where Docker keeps its images in containerd, containerd writes to two files of its own then.
