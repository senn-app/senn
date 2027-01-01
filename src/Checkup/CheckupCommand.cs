using System.Diagnostics;
using System.Text.Json;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Notes;
using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;
using Checkup.Run;

namespace Checkup;

/// <summary>What people can set. There is no option that adds a command.</summary>
internal sealed record CheckupOptions(string Data, string? Kubeconfig, string DockerSocket, string Root, string Out)
{
    internal const string UsualDockerSocket = "/var/run/docker.sock";

    public bool DockerSocketNamed { get; init; }

    /// <summary>What the note gives as a reason depends on it: "only root can" is none for root.</summary>
    public bool AsRoot { get; init; } = FileStat.OwnUser() == 0;

    /// <summary>null when the command line is wrong.</summary>
    public static CheckupOptions? Parse(ReadOnlySpan<string> args)
    {
        var config = Environment.GetEnvironmentVariable("KUBECONFIG");
        var options = new CheckupOptions(DefaultData(), OneOf(config), UsualDockerSocket, "/", "-");
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i + 1] == "")
            {
                return null;
            }

            var value = args[i + 1];
            switch (args[i])
            {
                case "--data":
                    options = options with { Data = DataFolder.Typed(value) };
                    break;
                case "--kubeconfig":
                    options = options with { Kubeconfig = value };
                    break;
                case "--docker-socket":
                    options = options with { DockerSocket = value, DockerSocketNamed = true };
                    break;
                case "--root":
                    options = options with { Root = value };
                    break;
                case "--out":
                    options = options with { Out = value };
                    break;
                default:
                    return null;
            }
        }
        return options;
    }

    /// <summary>$KUBECONFIG is a list. One file in it is one file; the runner says no to more.</summary>
    internal static string? OneOf(string? list) =>
        (list ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) switch
        {
            [] => null,
            [var one] => one,
            _ => list,
        };

    internal static string DefaultData()
    {
        var state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        return string.IsNullOrEmpty(state) ? UsualData() : Path.Combine(state, Brand.Name);
    }

    /// <summary>Where it is when no variable says otherwise.</summary>
    internal static string UsualData() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/state", Brand.Name);
}

/// <summary>One visit: look, judge by the rules, compare with last time, write it down.</summary>
internal static class CheckupCommand
{
    public static async Task<int> RunAsync(
        CheckupOptions options,
        TextWriter output,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        IReadOnlyList<IProbe> probes,
        CancellationToken ct,
        Func<JudgeSettings, IJudge>? judges,
        IReadOnlyList<Plugin> plugins
    )
    {
        var (code, visit) = await VisitAsync(options, errors, runners, clock, probes, ct, plugins: plugins);
        if (visit is null)
        {
            return code;
        }

        if (code != 0)
        {
            await Ways.LastResortAsync(visit.Note, output, ct);
            return code;
        }
        var store = new RecordStore(options.Data);
        var with = await SecondOpinion.AddAsync(store, visit, judges, errors, clock, ct);
        (with, var onceShown) = await LastWord.AddAsync(store, with, plugins, errors, clock, ct);
        var arrived = await Ways.HandOverAsync(
            new Handover(with.Note, NoteKind.Full, visit.Id, store.NotePath(visit.Id), options.Data),
            options.Out,
            plugins,
            output,
            errors,
            ct
        );
        if (arrived == 0)
        {
            onceShown();
        }

        return arrived;
    }

    /// <summary>
    /// Makes one visit and saves it, with its plain note. With an exit code other than 0 there may still be a visit: then it could not be
    /// saved, and its note is all that is left of it.
    /// </summary>
    /// <param name="usualLimit">For a test that does not want to wait as long as a probe may take.</param>
    internal static async Task<(int Code, Visit? Visit)> VisitAsync(
        CheckupOptions options,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        IReadOnlyList<IProbe> probes,
        CancellationToken ct,
        TimeSpan? usualLimit = null,
        IReadOnlyList<Plugin>? plugins = null
    )
    {
        var store = new RecordStore(options.Data);
        IReadOnlyDictionary<string, FindingRecord> before;
        IReadOnlyDictionary<string, RecordStore.LastAnswer>? lastTime;
        IReadOnlyDictionary<string, Reply> replies;
        IReadOnlyList<EarlierVisit> earlier;
        bool first;
        DateTimeOffset? lastAt;
        plugins ??= PluginList.All;
        try
        {
            store.Prepare(plugins); // said before the work, not after it
            first = !store.HasVisits;
            before = store.Load();
            lastTime = store.LastAnswers();
            replies = store.LoadReplies();
            earlier = store.Earlier();
            lastAt = store.LastVisitAt();
        }
        catch (LinkInTheWayException e)
        {
            await errors.WriteLineAsync(
                Wording.Say("data.link", ("path", PlainText.OneLine(options.Data)), ("link", PlainText.OneLine(e.Path)))
            );
            return (1, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(
                Shut.After(
                    $"We cannot use the data folder {options.Data}, so there is no point in looking. Name another one with --data.",
                    options.Data
                )
            );
            return (1, null);
        }

        var switches = store.LoadPluginSettings(plugins);
        foreach (var line in PluginCommand.NotUsable(switches, store))
        {
            await errors.WriteLineAsync(line);
        }

        using var trail = new MemoryStream();
        var env = new ProbeEnv(
            runners(trail, new RunConfig(options.Kubeconfig) { Folders = store, AsRoot = options.AsRoot }),
            clock,
            options.Root,
            options.DockerSocket,
            options.Kubeconfig
        )
        {
            DockerSocketNamed = options.DockerSocketNamed,
            AsRoot = options.AsRoot,
        };
        var observations = new List<Observation>();
        var (unusable, open) = (switches.Unusable, new Dictionary<string, OpenPath>(switches.Open));
        foreach (var probe in probes)
        {
            var (its, plugin, latest) = (
                env with
                {
                    Earlier = [.. observations],
                },
                plugins.WithProbe(probe.Id),
                switches
            );
            if (plugin is { AlwaysThere: false } && switches.Runs(plugin))
            {
                // Somebody may have turned it off since the visit began. What they turned on since is for the next one.
                latest = store.LoadPluginSettings(plugins);
                unusable ??= latest.Unusable;
                foreach (var (name, path) in latest.Open)
                {
                    open[name] = path;
                }
            }
            if (plugin is not null && !latest.Runs(plugin))
            {
                observations.Add(IsOff(plugin, probe.Id, latest, clock.GetUtcNow()));
                continue;
            }
            var asker = plugin is null ? null : Asker.Of(plugin);
            if (asker is not null)
            {
                its = its with
                {
                    Runner = env.Runner.For(asker),
                    Door = Door.Of(asker),
                    Choice = latest.ChoiceOf(plugin!),
                    Earlier = Copy(observations),
                };
            }

            Task<Observation> Look() => ProbeList.RunGuarded(probe, its, ct, ProbeList.LimitOf(probe, usualLimit));
            var seen = asker is null ? await Look() : await asker.RunAsync(Look);
            if (asker is not null)
            {
                seen = Held.Take(seen, probe.Id, plugin!, asker, clock.GetUtcNow());
            }
            // A plugin that was off last time saw nothing then. If it left nothing open, there is nothing to keep either.
            var leftNothing =
                plugin is not null
                && !before.Values.Any(r =>
                    r.StatusId != FindingRecord.Gone && plugin.Label.Says.Rules.Contains(r.FindingInfo.Analytic.Uid)
                );
            observations.Add(leftNothing ? seen : StillThere(seen, lastTime, before.Values));
        }

        var now = clock.GetUtcNow();
        var map = ReachBuilder.Build(observations);
        var (found, notChecked) = Checker.Run(observations, now, map);
        found = SamePort.Recognise(found, before, replies.Keys.ToHashSet(), notChecked, observations);
        notChecked = [.. notChecked, .. SamePort.MayHaveMoved(found, before, observations)];
        var (still, notNamed) = KeptOpen.Limit(
            Lifecycle.Merge(before, found, notChecked, now),
            observations.Select(o => o.Data).OfType<Basics>().FirstOrDefault()
        );
        if (notNamed.Count > 0)
        {
            var files = observations.FindIndex(o => o.Probe == HostBasics.Name);
            observations[files] = observations[files] with { Gaps = [.. observations[files].Gaps, .. notNamed] };
        }

        var linked = SamePort.Link(still, found, now);
        var merged = FluxBefore.Settle(linked, observations, now);
        var (records, retired) = Replies.Apply(
            Checker.WithTunnels(
                LastSeen.Keep(ReachFacts.Keep(merged, before, observations, map, earlier), before),
                observations
            ),
            replies,
            before,
            now
        );
        // Those of this visit are put away only when it is saved.
        IEnumerable<Reply> PutAwayAt(long at) =>
            at == now.ToUnixTimeMilliseconds() ? retired.Select(uid => replies[uid]) : store.PutAwayAt(at);
        var moved = Replies.Moved(records, before, PutAwayAt, now);
        records = Replies.Mark(records, moved);
        // Two under one id would share an answer, and only one of them would be saved. Every test that makes a visit asks this.
        Debug.Assert(
            records.DistinctBy(r => r.FindingInfo.Uid).Count() == records.Count,
            "A visit gave one id to two findings."
        );
        var visit = new Visit(
            IdOf(now),
            HostName(options.Root),
            now,
            first,
            observations,
            records,
            notChecked,
            map,
            "",
            trail.ToArray()
        )
        {
            DamagedRecords = store.Damaged,
            DamagedReplies = store.DamagedReplies,
            OtherVersions = store.OtherVersions.Count,
            UnusablePlugins = unusable,
            OpenPlugins = open,
            Earlier = earlier,
            MorePorts = Picked.MoreThan(before, records),
            AsRoot = options.AsRoot,
            Data = PluginCommand.IsUsual(options.Data) ? null : options.Data,
            LastVisitUnread = store.IsLastVisitUnread,
            ComparedWith = !first && lastAt is { } then ? new(ComparedBaseline.Visit, then) : null,
            Moved = moved,
            AnswerOfGone = gone => PutAwayAt(gone.Time).FirstOrDefault(a => a.Uid == gone.FindingInfo.Uid),
        };
        visit = visit with { Note = NoteRenderer.Render(visit) };
        try
        {
            // Another visit can have the same millisecond. It has a folder of its own, so this one takes the next free one.
            for (var further = 1; !store.SaveVisit(visit); further++)
            {
                if (further == MostAtOnce)
                {
                    throw new IOException("no name is free");
                }

                visit = visit with { Id = IdOf(now.AddMilliseconds(further)) };
                visit = visit with { Note = NoteRenderer.Render(visit) };
            }

            // Only now: had the visit not been saved, the answers would be away and their findings still open.
            if (store.RetireReplies(retired, now) is > 0 and var left)
            {
                visit = visit with { LeftReplies = left };
                visit = visit with { Note = NoteRenderer.Render(visit) };
                store.SaveNote(visit);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(Shut.After($"We could not save this visit in {options.Data}.", options.Data));
            return (1, visit);
        }
        return (0, visit);
    }

    /// <summary>More visits than this do not start in one moment. Then something else is wrong there, and we do not look for ever.</summary>
    internal const int MostAtOnce = 100;

    internal static string IdOf(DateTimeOffset at) => at.UtcDateTime.ToString("yyyyMMdd'T'HHmmss.fff'Z'");

    /// <summary>
    /// What is not here now may only have stopped. For one visit that counts as not seen. It is gone when the visit
    /// before found it away too, by the probe's own answer. The same goes for a part of what a probe looks at.
    /// </summary>
    private static Observation StillThere(
        Observation seen,
        IReadOnlyDictionary<string, RecordStore.LastAnswer>? lastTime,
        IEnumerable<FindingRecord> before
    )
    {
        if (lastTime is null)
        {
            return seen;
        }

        // Our record of the last visit does not say, or we cannot read it. That is no word about this server. Only what
        // we still have an open finding of is worth a second look.
        var isKnown = lastTime.ContainsKey(seen.Probe);
        if (!isKnown && !before.Any(r => r.StatusId != FindingRecord.Gone && IsFrom(seen.Probe, r)))
        {
            return seen;
        }

        var (last, away) = lastTime.GetValueOrDefault(seen.Probe, new(RecordStore.LastTime.NotSeen, []));
        if (seen.Away is { } parts)
        {
            var open = before.Where(r => r.StatusId != FindingRecord.Gone).ToList();
            var back = parts
                .Where(p => !away.Contains(p.What))
                .Select(p => p.WithFindings)
                .OfType<Gap>()
                .Where(g => open.Any(NotChecked.Of(seen.Probe, g).Covers));
            return seen with { Gaps = [.. seen.Gaps, .. back] };
        }

        return seen.Sight != Sight.NotPresent || last == RecordStore.LastTime.NotPresent
            ? seen
            : seen with
            {
                Sight = Sight.Failed,
                OwnSight = Sight.NotPresent,
                Why =
                    (
                        last == RecordStore.LastTime.Seen ? "we saw it last time, and now "
                        : !isKnown ? "we have a finding about it from an earlier visit, and now "
                        : "last time we could not see whether it was there, and now "
                    ) + seen.Why,
                Unlock =
                    "If you removed it, there is nothing to do: the next visit takes it as gone. If not, look whether it runs.",
            };
    }

    private static bool IsFrom(string probe, FindingRecord r) => r.Unmapped.Ours.Evidence.Any(e => e.Probe == probe);

    /// <summary>As the visit saves them, so nothing in a copy is shared, down to the last list.</summary>
    private static IReadOnlyList<Observation> Copy(IReadOnlyList<Observation> observations) =>
        JsonSerializer.Deserialize(
            JsonSerializer.SerializeToUtf8Bytes(observations, CheckupJson.Default.IReadOnlyListObservation),
            CheckupJson.Default.IReadOnlyListObservation
        ) ?? [];

    /// <summary>What stands for a probe that nobody asked. The core writes it: a plugin that does not run cannot say so itself.</summary>
    internal static Observation IsOff(Plugin plugin, string probe, Switches switches, DateTimeOffset now)
    {
        var why = Wording.Say(
            switches.Unusable is not null ? "plugin.why_unusable"
                : switches.IsOn(plugin) ? "plugin.why_open"
                : "plugin.why_off",
            ("name", plugin.Name)
        );
        return new Observation(probe, Sight.Off, why, null, now, null)
        {
            Gaps = [new Gap("everything it looks at", why, plugin.Label.Says.Rules)],
        };
    }

    private static string HostName(string root)
    {
        try
        {
            if (RegularFile.ReadLines(Path.Combine(root, "etc/hostname"))[0] is { Length: > 0 } name)
            {
                return name.Trim();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then the system's own answer has to do.
        }
        return Environment.MachineName;
    }
}
