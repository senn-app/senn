using System.Diagnostics;
using System.Runtime.InteropServices;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;
using Checkup.Tests.Support;
using Microsoft.Win32.SafeHandles;

namespace Checkup.Tests;

/// <summary>
/// Where the note goes with --out, tried from the outside as somebody types it. World makes root of whoever runs the tests.
/// What only a second account can show is skipped for everybody but root.
/// </summary>
public sealed class OutTests : IDisposable
{
    private readonly TempTree _tree = TempTree.OnlyOurs();
    private const string Precious = "precious";
    private string Data => Path.Combine(_tree.Root, "home/data");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public OutTests() => Directory.CreateDirectory(Path.Combine(_tree.Root, "home"));

    public void Dispose() => _tree.Dispose();

    private string At(string path) => Path.Combine(_tree.Root, path);

    private string Folder(string path) => Directory.CreateDirectory(At(path)).FullName;

    private Task<Command.Said> Out(string to) => Command.Senn(Data, PluginList.All, "checkup", "--out", to);

    private static string Mode(string path) => Convert.ToString((int)File.GetUnixFileMode(path), 8);

    /// <summary>It is there, whole and closed, and we left nothing beside it.</summary>
    private static async Task Arrived(Task<Command.Said> run, string to, string? real = null, bool isNote = true)
    {
        var said = await run;
        Assert.Equal((0, ""), (said.Code, said.Errors));
        Assert.StartsWith($"The note is in {to}. ", said.Out);
        if (isNote)
        {
            Assert.StartsWith("# ", File.ReadAllText(real ?? to));
            Assert.Equal("600", Mode(real ?? to));
        }
    }

    private async Task Refused(string to, string says)
    {
        var said = await Out(to);
        Assert.Equal((3, says + "\n"), (said.Code, said.Errors));
        Assert.Contains("# ", said.Out); // the note goes to the terminal then
        Assert.Empty(
            Directory.EnumerateFiles(
                _tree.Root,
                ".senn-*",
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 } // and what is shut
            )
        );
    }

    // The walk down

    /// <summary>What another account can do without any race: a link in a folder of theirs, to a folder of root's.</summary>
    [Theory]
    [InlineData("bob's")]
    [InlineData("open to all")]
    [InlineData("open to a group")]
    [InlineData("with an access list")]
    [InlineData("with who knows what")]
    public async Task ALinkInAFolderThatAnotherAccountCanChangeIsNotFollowed(string how)
    {
        var (theirs, real) = (Folder("theirs"), Folder("real"));
        var old = _tree.Add("real/old.md", Precious);
        Directory.CreateSymbolicLink(At("theirs/docs"), real);
        World.Is(World.AsRoot(theirs, how));
        foreach (var name in new[] { "note.md", "old.md" })
        {
            await Refused(
                At("theirs/docs/" + name),
                $"We did not write to {At("theirs/docs/" + name)}: the link {At("theirs/docs")} could have been made or changed by another account, and it leads to {real}/{name}, so here is the note. If that is where you want it, name {real}/{name}."
            );
        }

        Assert.Equal([old], Directory.GetFileSystemEntries(real));
        Assert.Equal(Precious, File.ReadAllText(old));
    }

    /// <summary>
    /// The link and its folder are root's, as in a backup. But the folder above both is theirs, so they can move that folder,
    /// with the link in it, to where root is about to write.
    /// </summary>
    [Theory]
    [InlineData("bob's", "theirs/backup")]
    [InlineData("open to all", "theirs/backup")]
    [InlineData("with an access list", "theirs/backup")]
    [InlineData("with who knows what", "theirs/backup")]
    [InlineData("bob's", "theirs/a/b/c")]
    public async Task ALinkOfOursBelowAFolderOfAnotherAccountIsNotFollowed(string how, string folder)
    {
        var (ours, real) = (Folder(folder), Folder("real"));
        var old = _tree.Add("real/old.md", Precious);
        Directory.CreateSymbolicLink(ours + "/latest", real);
        World.Is(World.AsRoot(At("theirs"), how));
        foreach (var name in new[] { "note.md", "old.md" })
        {
            await Refused(
                $"{ours}/latest/{name}",
                $"We did not write to {ours}/latest/{name}: the link {ours}/latest could have been made or changed by another account, and it leads to {real}/{name}, so here is the note. If that is where you want it, name {real}/{name}."
            );
        }

        Assert.Equal([old], Directory.GetFileSystemEntries(real));
        Assert.Equal(Precious, File.ReadAllText(old));
        // Without a link nothing leads away from there, so the note goes where it was told to.
        await Arrived(Out(ours + "/note.md"), ours + "/note.md");
    }

    /// <summary>A link of ours leads into their folder, and there the next one is ours again.</summary>
    [Fact]
    public async Task NorIsTheSecondOneOnTheWay()
    {
        var (backup, real) = (Folder("theirs/backup"), Folder("real"));
        Directory.CreateSymbolicLink(At("first"), backup);
        Directory.CreateSymbolicLink(backup + "/latest", real);
        World.Is(World.AsRoot(At("theirs")));
        await Refused(
            At("first/latest/note.md"),
            $"We did not write to {At("first/latest/note.md")}: the link {backup}/latest could have been made or changed by another account, and it leads to {real}/note.md, so here is the note. If that is where you want it, name {real}/note.md."
        );
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    /// <summary>In a folder of root's, and made by somebody else: a list or an open day of the folder let them.</summary>
    [Fact]
    public async Task ALinkOfAnotherAccountIsNotFollowed()
    {
        var real = Folder("real");
        Directory.CreateSymbolicLink(At("docs"), real);
        World.Is(World.AsRoot(At("docs")));
        await Refused(
            At("docs/note.md"),
            $"We did not write to {At("docs/note.md")}: the link {At("docs")} could have been made or changed by another account, and it leads to {real}/note.md, so here is the note. If that is where you want it, name {real}/note.md."
        );
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    /// <summary>The last name is a link too: what it leads to stays as it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NorOneInThePlaceOfTheFile(bool leadsSomewhere)
    {
        var theirs = Folder("theirs");
        var real = leadsSomewhere ? _tree.Add("real.md", Precious) : At("new.md");
        File.CreateSymbolicLink(At("theirs/note.md"), "../" + Path.GetFileName(real));
        World.Is(World.AsRoot(theirs));
        await Refused(
            At("theirs/note.md"),
            $"We did not write to {At("theirs/note.md")}: the link {At("theirs/note.md")} could have been made or changed by another account, and it leads to {real}, so here is the note. If that is where you want it, name {real}."
        );
        Assert.Equal(leadsSomewhere ? Precious : null, File.Exists(real) ? File.ReadAllText(real) : null);
    }

    /// <summary>As /home leads to /data/home. In the middle, at the end, and to a file that is not there yet.</summary>
    [Fact]
    public async Task ALinkOfOursInAFolderOfOursIsFollowed()
    {
        var real = Folder("data/real");
        Directory.CreateSymbolicLink(At("home2"), "data/real");
        File.CreateSymbolicLink(At("latest"), "home2/there.md");
        File.WriteAllText(At("data/real/there.md"), Precious);
        World.Is(World.AsRoot());
        await Arrived(Out(At("home2/new.md")), At("home2/new.md"), real + "/new.md");
        await Arrived(Out(At("latest")), At("latest"), real + "/there.md");
        File.Delete(real + "/there.md");
        await Arrived(Out(At("latest")), At("latest"), real + "/there.md");
        Assert.Equal("home2/there.md", new FileInfo(At("latest")).LinkTarget); // the link itself is still there
    }

    /// <summary>".." behind a link leads to where the link leads, as the system does it.</summary>
    [Fact]
    public async Task DotsAndSlashesAreTakenAsTheSystemTakesThem()
    {
        Folder("a/b");
        Folder("c");
        Directory.CreateSymbolicLink(At("c/away"), At("a/b"));
        World.Is(World.AsRoot());
        await Arrived(Out(At("c/away/..//./one.md")), At("c/away/..//./one.md"), At("a/one.md"));
        await Arrived(Out("/../.." + At("c/two.md")), "/../.." + At("c/two.md"), At("c/two.md"));
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public async Task ManyLinksAreFollowedAsFarAsTheSystemDoesIt(int count, bool arrives)
    {
        for (var i = 1; i < count; i++)
        {
            File.CreateSymbolicLink(At("l" + i), "l" + (i + 1));
        }

        File.CreateSymbolicLink(At("l" + count), "end.md");
        World.Is(World.AsRoot());
        if (arrives)
        {
            await Arrived(Out(At("l1")), At("l1"), At("end.md"));
            return;
        }

        await Refused(
            At("l1"),
            $"We did not write to {At("l1")}: there are too many links on the way, or they lead in a circle, so here is the note."
        );
        Assert.False(File.Exists(At("end.md")));
    }

    /// <summary>The folder is exchanged for a link right after we saw that it is one.</summary>
    [Fact]
    public async Task AFolderThatBecomesALinkWhileWeLookLeadsNowhereElse()
    {
        var (theirs, real) = (Folder("theirs"), Folder("real"));
        var notes = Folder("theirs/notes");
        var swapped = false;
        World.Is(World.AsRoot(theirs, onTheWay: path =>
            {
                if (path == notes && !swapped)
                {
                    swapped = true;
                    Directory.Move(notes, notes + ".aside");
                    Directory.CreateSymbolicLink(notes, real);
                }
            }));
        await Out(notes + "/note.md");
        Assert.True(swapped);
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    /// <summary>By the time we ask where the link leads, a folder is there again. Then there is no other place to name.</summary>
    [Fact]
    public async Task ALinkThatIsGoneAgainIsNoPlaceToName()
    {
        var (theirs, real) = (Folder("theirs"), Folder("real"));
        var link = At("theirs/notes");
        Directory.CreateSymbolicLink(link, real);
        World.Is(World.AsRoot(theirs, onTheWay: path =>
            {
                if (path == link && new FileInfo(link).LinkTarget is not null)
                {
                    File.Delete(link);
                    Directory.CreateDirectory(link);
                }
            }));
        await Refused(
            link + "/note.md",
            $"We did not write to {link}/note.md: somebody changed what is there while we looked, so here is the note."
        );
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    /// <summary>With a real list and a real second account, which put the link there.</summary>
    [Fact]
    public async Task ForRealToo()
    {
        World.OnlyAsRoot();
        var (theirs, real) = (Folder("theirs"), Folder("real"));
        World.Gives(theirs, World.Bob);
        Assert.SkipUnless(World.AsBob("true") == 0, "there is no setpriv here");
        File.SetUnixFileMode(_tree.Root, (UnixFileMode)0b111_101_101);
        Assert.Equal(0, World.AsBob($"ln -s '{real}' '{theirs}/docs'"));
        Assert.StartsWith(
            $"We did not write to {theirs}/docs/note.md: the link {theirs}/docs could have been made",
            (await Out(theirs + "/docs/note.md")).Errors
        );
        var listed = Folder("listed");
        Assert.SkipUnless(World.LetsBobIn(listed), "this disk keeps no access lists");
        Directory.CreateSymbolicLink(listed + "/docs", real);
        Assert.StartsWith(
            $"We did not write to {listed}/docs/note.md: the link {listed}/docs could have been made",
            (await Out(listed + "/docs/note.md")).Errors
        );
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    // Never into a file that is there

    /// <summary>Who has the old one open goes on seeing the old one, and never half a note.</summary>
    [Fact]
    public async Task AFileOfOursIsReplacedAndNotWrittenInto()
    {
        var file = _tree.Add("note.md", Precious, (UnixFileMode)0b110_100_100);
        using var open = new StreamReader(file);
        await Arrived(Out(file), file);
        Assert.Equal(Precious, open.ReadToEnd());
        await Arrived(Out(file), file); // and once more, as every week
        Assert.Equal(2, Directory.GetFileSystemEntries(_tree.Root).Length); // it, and the folder home
    }

    [Fact]
    public async Task AFileWithASecondNameStays()
    {
        var (other, to) = (_tree.Add("other/precious", Precious), At("note.md"));
        Assert.Equal(0, World.Runs("ln", other, to));
        await Refused(
            to,
            $"We did not write to {to}: this file has a second name somewhere else, so here is the note. Name a new file."
        );
        Assert.Equal((Precious, Precious), (File.ReadAllText(other), File.ReadAllText(to)));
    }

    [Fact]
    public async Task AVeryLongNameFits()
    {
        var file = At(new string('n', 240));
        await Arrived(Out(file), file);
    }

    /// <summary>
    /// Right before our file gets its name, whoever may write in the folder puts another one in the place of it. Then what
    /// has the name in the end is not the note, and we do not say that it is.
    /// </summary>
    [Fact]
    public async Task WhatTookThePlaceOfOurFileIsNotTheNote()
    {
        var (theirs, file) = (Folder("theirs"), _tree.Add("theirs/note.md", "older"));
        var swapped = false;
        World.Is(World.AsRoot(theirs, onTheWay: path =>
            {
                if (
                    path == file
                    && !swapped
                    && new DirectoryInfo(theirs).GetFiles(".senn-*.tmp") is [{ Length: > 0 } filled]
                )
                {
                    swapped = true;
                    filled.Delete();
                    File.WriteAllText(filled.FullName, Precious);
                }
            }));
        await Refused(
            file,
            $"We did not write to {file}: somebody changed what is there while we looked, so here is the note."
        );
        Assert.True(swapped);
        Assert.Equal(Precious, File.ReadAllText(file));
    }

    private static readonly UnixFileMode ForEverybody = (UnixFileMode)0b1_111_111_111;

    /// <summary>
    /// Whose file root may put a new one in the place of. The third is a disk that gives every file an owner of its own, and
    /// the last a folder like /tmp.
    /// </summary>
    [Theory]
    [InlineData(0u, 0u, 0u, false, true)]
    [InlineData(World.Bob, World.Bob, 0u, false, true)]
    [InlineData(0u, World.Bob, World.Bob, false, true)]
    [InlineData(0u, World.Bob, 0u, false, false)]
    [InlineData(77u, World.Bob, 0u, false, false)]
    [InlineData(77u, 0u, 0u, false, true)]
    [InlineData(0u, 0u, 0u, true, true)]
    [InlineData(0u, World.Bob, 0u, true, false)]
    [InlineData(World.Bob, World.Bob, 0u, true, false)]
    public async Task WhoseFileIsReplaced(uint folder, uint file, uint made, bool forEverybody, bool isReplaced)
    {
        var (notes, to) = (Folder("notes"), _tree.Add("notes/note.md", Precious));
        FileStat.Facts? Look(string path) =>
            World.AsRoot().Look!(path) is not { } it ? null
            : path == notes ? it with { Uid = folder, Mode = forEverybody ? ForEverybody : it.Mode }
            : path == to ? it with { Uid = file }
            : Path.GetFileName(path).StartsWith(".senn-") ? it with { Uid = made }
            : it;
        World.Is(new(0, null, Look));
        if (isReplaced)
        {
            await Arrived(Out(to), to);
            return;
        }

        await Refused(
            to,
            $"We did not write to {to}: this file belongs to the account 4242, so here is the note. Name a new file."
        );
        Assert.Equal(Precious, File.ReadAllText(to));
    }

    /// <summary>With sudo, in the folder of the account that typed it.</summary>
    [Fact]
    public async Task InAFolderOfAnotherAccountRootSaysWhoseTheNoteIs()
    {
        var notes = Folder("notes");
        World.Is(World.AsRoot(notes));
        Assert.Equal(
            $"The note is in {notes}/note.md. It belongs to root, and only root can read it. Everything else is in {Data}.\n",
            (await Out(notes + "/note.md")).Out
        );
        World.Is(World.AsRoot());
        Assert.Equal(
            $"The note is in {notes}/note.md. Everything else is in {Data}.\n",
            (await Out(notes + "/note.md")).Out
        );
    }

    /// <summary>In a container some files are mounts by themselves. No file can be put in the place of one.</summary>
    [Fact]
    public async Task AFileThatIsAMountIsSaidToBeOne()
    {
        World.OnlyAsRoot();
        const string mount = "/etc/hosts";
        Assert.SkipUnless(
            File.ReadLines("/proc/self/mountinfo").Any(l => l.Split(' ')[4] == mount),
            "this file is no mount here"
        );
        var before = File.ReadAllText(mount);
        await Refused(
            mount,
            $"We could not write to {mount}: this file is a mount of its own, and no other can take its place, so here is the note. Name a file in a folder that is mounted."
        );
        Assert.Equal(before, File.ReadAllText(mount));
        Assert.Empty(Directory.GetFiles("/etc", ".senn-*"));
    }

    // The output that we have

    private const int WriteOnly = 1,
        Append = 0x400,
        NotInChildren = 0x80000;

    [DllImport("libc")]
    private static extern int open(string path, int flags);

    [DllImport("libc")]
    private static extern int close(int file);

    [DllImport("libc")]
    private static extern nint write(int file, byte[] content, nint count);

    /// <summary>As the shell opens "3>> log" for us.</summary>
    [Theory]
    [InlineData("/dev/fd/{n}")]
    [InlineData("/proc/self/fd/{n}")]
    [InlineData("{root}/link")]
    public async Task WhatWasOpenWhenWeStartedIsWrittenOnAndNotOpenedAnew(string name)
    {
        var log = _tree.Add("log", "older\n", (UnixFileMode)0b110_100_100);
        var number = open(log, WriteOnly | Append);
        try
        {
            File.CreateSymbolicLink(At("link"), "/dev/fd/" + number);
            var to = name.Replace("{n}", number.ToString()).Replace("{root}", _tree.Root);
            await Arrived(Out(to), to, isNote: false);
            await Arrived(Out(to), to, isNote: false);
        }
        finally
        {
            Assert.Equal(0, close(number)); // it is still open: we wrote to a copy
        }

        var text = File.ReadAllText(log);
        Assert.StartsWith("older\n# ", text);
        Assert.Equal(3, text.Split("\n# ").Length);
        Assert.Equal("644", Mode(log));
    }

    /// <summary>
    /// The same output by the number of a process. The system shows it as a link to the file, and with a new file in its place
    /// everything that was in a log would be gone. Behind it can be a pipe too, and that has no place at all.
    /// </summary>
    [Theory]
    [InlineData("/proc/thread-self/fd/{n}")]
    [InlineData("/proc/{pid}/fd/{n}")]
    [InlineData("/proc/{pid}/task/{pid}/fd/{n}")]
    [InlineData("{root}/link")]
    public async Task WhatAProcessHasOpenIsNotReplaced(string name)
    {
        string To(int number) =>
            name.Replace("{n}", number.ToString())
                .Replace("{pid}", Environment.ProcessId.ToString())
                .Replace("{root}", _tree.Root);
        async Task IsRefused(int number)
        {
            File.Delete(At("link"));
            File.CreateSymbolicLink(At("link"), $"/proc/{Environment.ProcessId}/fd/{number}");
            await Refused(
                To(number),
                $"We did not write to {To(number)}: it is what a process has open, so here is the note. Name /dev/stdout, and let the shell send it there with >."
            );
            Assert.Equal(0, close(number));
        }

        var log = _tree.Add("log", "older\n");
        await IsRefused(open(log, WriteOnly | Append));
        Assert.Equal("older\n", File.ReadAllText(log));
        Assert.Equal(0, World.Runs("mkfifo", At("pipe")));
        await IsRefused(open(At("pipe"), 2 | NotInChildren));
    }

    /// <summary>
    /// A process of a container has files of its own. The system shows its root as a link to "/", and by that name we would
    /// write into our root and say that the note is in the other one. The folder of such a process is made up here.
    /// </summary>
    [Theory]
    [InlineData("root")]
    [InlineData("cwd")]
    public async Task TheFilesThatAnotherProcessSeesAreNotOurs(string name)
    {
        var real = Folder("real");
        File.CreateSymbolicLink(Path.Combine(Folder("7/ns"), "mnt"), "mnt:[1]");
        Directory.CreateSymbolicLink(At("7/" + name), real);
        Directory.CreateSymbolicLink(At("link"), At("7/" + name));
        foreach (var to in new[] { At($"7/{name}/note.md"), At("link/note.md") })
        {
            await Refused(
                to,
                $"We did not write to {to}: {At("7/" + name)} leads to the files of a process that sees other files than we do, so here is the note. Name a file here, and then copy it there."
            );
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(real));
    }

    /// <summary>A process that sees the same files as we: what its links say is true for us too.</summary>
    [Theory]
    [InlineData("/proc/self/cwd")]
    [InlineData("/proc/self/root")]
    [InlineData("/proc/{pid}/root")]
    [InlineData("/proc/{pid}/task/{pid}/root")]
    public async Task WhatLeadsToOurOwnFilesGoesOnWorking(string way)
    {
        var folder = way.EndsWith("cwd")
            ? Path.GetRelativePath(Environment.CurrentDirectory, _tree.Root)
            : _tree.Root.TrimStart('/');
        var to = $"{way.Replace("{pid}", Environment.ProcessId.ToString())}/{folder}/note.md";
        await Arrived(Out(to), to, At("note.md"));
    }

    /// <summary>What comes next in the same output stands behind the note, and not over it.</summary>
    [Fact]
    public async Task ThePlaceInTheOutputMovesOn()
    {
        var log = _tree.Add("log");
        var number = open(log, WriteOnly);
        await Out("/dev/fd/" + number);
        await Out("/dev/fd/" + number);
        Assert.Equal(0, close(number));
        Assert.Equal(2, ("\n" + File.ReadAllText(log)).Split("\n# ").Length - 1);
    }

    /// <summary>A file that we opened ourselves is nobody's output, and neither is a number that nothing has.</summary>
    [Fact]
    public async Task ANumberThatNobodyGaveUsIsRefused()
    {
        var file = _tree.Add("ours", Precious);
        var number = open(file, WriteOnly | NotInChildren);
        foreach (var name in new[] { "/dev/fd/" + number, "/proc/self/fd/9999" })
        {
            await Refused(
                name,
                $"We did not write to {name}: nothing was open there when we started, so here is the note."
            );
        }

        Assert.Equal(0, close(number));
        Assert.Equal(Precious, File.ReadAllText(file));
        number = open(file, 0);
        var to = "/dev/fd/" + number;
        await Refused(to, $"We did not write to {to}: it is open only for reading, so here is the note.");
        Assert.Equal(0, close(number));
    }

    // What keeps nothing

    [Fact]
    public async Task NothingIsKeptByDevNull() => await Arrived(Out("/dev/null"), "/dev/null", isNote: false);

    [Fact]
    public async Task APipeThatSomebodyReadsTakesTheNote()
    {
        var (pipe, link) = (At("pipe"), At("link"));
        Assert.Equal(0, World.Runs("mkfifo", pipe));
        File.CreateSymbolicLink(link, pipe);
        var number = open(pipe, 2 | NotInChildren); // both ends, so nobody has to be there first
        var read = Task.Run(() => new StreamReader(pipe).ReadLine(), Ct);
        await Arrived(Out(link), link, isNote: false);
        Assert.StartsWith("# ", await read.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        Assert.Equal(0, close(number));
    }

    /// <summary>The pipe is full when we come, and its reader takes a while. We wait, and lose nothing.</summary>
    [Fact]
    public async Task WhoReadsSlowlyGetsTheWholeNote()
    {
        const int withoutWaiting = 0x800;
        var pipe = At("pipe");
        Assert.Equal(0, World.Runs("mkfifo", pipe));
        var number = open(pipe, 2 | withoutWaiting | NotInChildren);
        Task<string> read;
        try
        {
            var before = new byte[4096];
            Array.Fill(before, (byte)'x');
            while (write(number, before, before.Length) > 0) { }
            Assert.Equal(11, Marshal.GetLastSystemError()); // it is full

            read = Task.Run(
                async () =>
                {
                    await Task.Delay(300, Ct);
                    using var reader = new StreamReader(pipe);
                    return reader.ReadToEnd();
                },
                Ct
            );
            await Arrived(Out(pipe), pipe, isNote: false);
        }
        finally
        {
            close(number); // now the reader sees the end
        }

        var visit = Assert.Single(Directory.GetDirectories(Path.Combine(Data, "visits")));
        Assert.Equal(
            File.ReadAllText(visit + "/note.md").TrimEnd(),
            (await read.WaitAsync(TimeSpan.FromSeconds(20), Ct)).TrimStart('x').TrimEnd()
        );
    }

    /// <summary>To open it would wait for a reader, and in a weekly job nobody comes.</summary>
    [Fact]
    public async Task APipeThatNobodyReadsDoesNotHoldUsUp()
    {
        var pipe = At("pipe");
        Assert.Equal(0, World.Runs("mkfifo", pipe));
        var clock = Stopwatch.StartNew();
        await Refused(pipe, $"We could not write to {pipe}: nobody reads from this pipe, so here is the note.");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    /// <summary>The other way round: what is a file by now is not written into, and nobody is told that it is a pipe of root's.</summary>
    [Fact]
    public async Task APipeThatBecomesAFileWhileWeLookIsNotWrittenInto()
    {
        var pipe = At("pipe");
        Assert.Equal(0, World.Runs("mkfifo", pipe));
        var swapped = false;
        World.Is(
            World.AsRoot(onTheWay: path =>
            {
                if (path == pipe && !swapped)
                {
                    swapped = true;
                    File.Delete(pipe);
                    File.WriteAllText(pipe, Precious);
                }
            })
        );
        await Refused(
            pipe,
            $"We did not write to {pipe}: somebody changed what is there while we looked, so here is the note."
        );
        Assert.True(swapped);
        Assert.Equal(Precious, File.ReadAllText(pipe));
    }

    /// <summary>The file becomes a pipe of theirs right after we looked at it by its name.</summary>
    [Fact]
    public async Task AFileThatBecomesAPipeWhileWeLookDoesNotHoldUsUp()
    {
        var (theirs, file) = (Folder("theirs"), _tree.Add("theirs/note.md", Precious));
        Assert.Equal(0, World.Runs("mkfifo", At("pipe")));
        var swapped = false;
        World.Is(World.AsRoot(theirs, onTheWay: path =>
            {
                if (path == file && !swapped)
                {
                    swapped = true;
                    File.Move(At("pipe"), file, overwrite: true);
                }
            }));
        var clock = Stopwatch.StartNew();
        await Out(file);
        Assert.True(swapped);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task APipeOfAnotherAccountGetsNothing()
    {
        var pipe = At("pipe");
        Assert.Equal(0, World.Runs("mkfifo", pipe));
        var number = open(pipe, 2 | 0x800 | NotInChildren);
        World.Is(World.AsRoot(pipe));
        await Refused(
            pipe,
            $"We did not write to {pipe}: it is a pipe or a device of the account 4242, so here is the note. Name a new file."
        );
        Assert.Equal(0, close(number));
    }

    /// <summary>What has the name must keep nothing, and pass it on to nobody whom we were not told to give it to.</summary>
    [Fact]
    public void ADiskKeepsWhatItGets()
    {
        FileStat.Facts Made(uint uid) => new(uid, uid, UnixFileMode.UserWrite, (1, 2));
        Assert.True(NamedFile.IsPassedOn(Made(0))); // as /dev/null
        Assert.True(NamedFile.IsPassedOn(Made(FileStat.OwnUser())));
        Assert.False(NamedFile.IsPassedOn(Made(World.Bob)));
        Assert.False(NamedFile.IsPassedOn(Made(0) with { IsDisk = true }));
        Assert.False(NamedFile.IsPassedOn(Made(0) with { IsFolder = true }));
        // Our own output, whoever owns it: with sudo it is the terminal of the account that typed the command.
        using var output = new SafeFileHandle(1, ownsHandle: false);
        Assert.True(NamedFile.IsPassedOn(Made(World.Bob) with { Same = FileStat.Behind(output)!.Value.Same }));
    }

    /// <summary>
    /// The two numbers that are others on ARM. With the wrong ones the system follows the link and says nothing, so this is
    /// asked of the system on which the tests run.
    /// </summary>
    [Fact]
    public void TheSystemRefusesALinkWithOurNumbers()
    {
        var real = Folder("real");
        Directory.CreateSymbolicLink(At("link"), real);
        _tree.Add("file");
        using var folder = Opened(Libc.open(_tree.Root, Libc.ReadOnly | Libc.NotInChildren));
        int How(string name, int how) => Libc.openat(folder, name, how | Libc.ReadOnly | Libc.NotInChildren, 0);
        Assert.Equal((-1, Libc.TooManyLinks), (How("link", Libc.NotThroughALink), Marshal.GetLastPInvokeError()));
        Assert.Equal((-1, Libc.NoFolder), (How("file", Libc.OnlyAFolder), Marshal.GetLastPInvokeError()));
        foreach (
            var (name, how) in new[]
            {
                ("real", Libc.NotThroughALink | Libc.OnlyAFolder),
                ("link", Libc.OnlyAFolder),
                ("file", Libc.NotThroughALink),
            }
        )
        {
            using var open = Opened(How(name, how));
        }

        static SafeFileHandle Opened(int number)
        {
            Assert.True(number >= 0);
            return new SafeFileHandle(number, ownsHandle: true);
        }
    }

    // Every refusal says why

    [Fact]
    public async Task WhatIsWrongWithTheNameIsSaid()
    {
        var file = _tree.Add("file");
        var folder = Folder("folder");
        foreach (
            var (to, says) in new[]
            {
                (folder, "did not write to {to}: it is a folder, so here is the note. Name a file."),
                (folder + "/", "did not write to {to}: it is a folder, so here is the note. Name a file."),
                (folder + "/..", "did not write to {to}: it is a folder, so here is the note. Name a file."),
                (At("new/"), $"could not write to {{to}}: there is no folder {At("new")}, so here is the note."),
                (
                    At("none/note.md"),
                    $"could not write to {{to}}: there is no folder {At("none")}, so here is the note."
                ),
                (file + "/note.md", $"could not write to {{to}}: {file} is no folder, so here is the note."),
                ("/dev/full", "could not write to {to}: the disk is full, so here is the note."),
            }
        )
        {
            await Refused(to, "We " + says.Replace("{to}", to));
        }

        Assert.False(Path.Exists(At("new")));
    }

    [Fact]
    public async Task AFolderThatWeMayNotWriteInIsNamed()
    {
        TempTree.NotAsRoot();
        var (shut, file) = (Folder("shut"), _tree.Add("shut/note.md", Precious));
        File.SetUnixFileMode(shut, (UnixFileMode)0b101_000_000);
        await Refused(
            file,
            $"We could not write to {file}: we may not make a file in the folder {shut}, so here is the note."
        );
        File.SetUnixFileMode(shut, UnixFileMode.None);
        await Refused(
            file,
            $"We could not write to {file}: we may not look into the folder {shut}, so here is the note."
        );
        File.SetUnixFileMode(shut, (UnixFileMode)0b111_000_000);
        Assert.Equal(Precious, File.ReadAllText(file));
    }
}
