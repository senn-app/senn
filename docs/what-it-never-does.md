# What it never does

This is Senn as it is today: it only looks.

- Senn itself writes only its own files, and it restarts, deletes and pulls nothing. Some programs that it starts or asks write to files of their own, as they do whenever somebody uses them. [Which files these are](probes.md#what-the-started-programs-write).
- The commands the checks run are compiled in, in [`CommandTable.cs`](../src/Checkup/Run/CommandTable.cs), and no flag or setting adds one. A second opinion starts one more program: your own model's command-line tool, from the path saved when you turned it on, with arguments that are compiled in. The plugin [`known-holes`](known-holes.md) starts the scanner that you put there, when you turned it on. [Details on a second opinion and `known-holes`](what-it-never-does-details.md#what-it-starts).
- It does not let a kubeconfig start a program. [Which kubeconfigs are refused](what-it-never-does-details.md#kubeconfig).
- It ends no program but the ones it started itself, and their children.
- It does not use a shell.
- It does not open files that look like secrets, except for the kubeconfig that you name, with `--kubeconfig` or in `KUBECONFIG`. It reports that they exist, who can read them and how old they are.
- It does not keep secret values. It does keep names, and somebody else may have chosen them: a name can be a whole sentence. Trivy also runs its rules for secrets over the settings stored in an image, and we cannot switch that off. Senn reads only the part about known holes. [Details](what-it-never-does-details.md#secret-values).
- It does not start itself. Nothing that repeats is installed, by `weekly` neither.
- Once a week it asks getsenn.dev whether a newer Senn is out. It sends its version and a number from 1 to 4, and you can turn that off. It sends nothing else to anybody outside, unless you turn something on. For a second opinion, `judge preview` shows what Senn would send about the last visit, and sends nothing. Each later visit sends what it finds then, and does not ask again. Two of the programs it starts can talk to others by themselves: `kubectl` asks the cluster named in the kubeconfig, and Ubuntu's `pro` may ask Canonical's servers. [Details on what it asks](what-it-never-does-details.md#what-leaves-the-server).
