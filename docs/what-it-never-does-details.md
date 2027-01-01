# Details on what Senn never does

Extra details for [what Senn never does](what-it-never-does.md).

## What it starts

A second opinion starts one more program: your own model's command-line tool, from the path saved when you turned it on, with arguments that are compiled in. That tool may write its own files in your home folder; we start it in an empty folder, and the model has no tool but the one that hands over its answer. If you name an address instead, no program is started. The plugin [`known-holes`](known-holes.md) starts the scanner that you put there, when you turned it on. Its arguments are compiled in too.

## Kubeconfig

`kubectl` signs in by itself, with the token or certificate in the file you name, with `--kubeconfig` or in `KUBECONFIG`. A kubeconfig that signs in by running a program (`exec`, `auth-provider`) is refused before `kubectl` starts, and so is one that we cannot be sure about, and one where the file or any folder above it belongs to, or can be written by, an account other than root and the one we run as.

## Secret values

The types it reads Docker's and Kubernetes' answers into have no place for them, and neither has the one for the scanner.

## What leaves the server

For a second opinion, `judge preview` shows what Senn would send about the last visit, and sends nothing. Each later visit sends what it finds then, and does not ask again. `plugin show hello` shows the weekly request. It asks this server's own programs, the Docker socket, and the ports on this server that show a certificate. We watched the three calls to `pro` in containers without a subscription, and saw no connection.
