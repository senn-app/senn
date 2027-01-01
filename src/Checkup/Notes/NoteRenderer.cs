using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Checkup.Answers;
using Checkup.Json;
using Checkup.Judge;
using Checkup.Plugins;
using Checkup.Plugins.KnownHoles;
using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Rules;

namespace Checkup.Notes;

/// <summary>Writes the note. Every number and name in it comes from a record, an observation or the reach map.</summary>
public static partial class NoteRenderer
{
    internal const int MaxDecisions = 7;
    private const int MaxNamesLength = 160;
    internal const int MaxLine = 400;
    private const int MaxRows = 20;
    private const int MaxChanges = 10;
    private const int MaxListed = 150;
    private const int MaxAgain = 3;
    private const int MaxReasons = 3;
    private const int MaxValue = 100;
    internal const int MaxIds = 3;

    /// <summary>The slots the renderer can fill, by key. A test holds the wording file against this.</summary>
    internal static string[] SlotsFor(string key) =>
        key switch
        {
            _ when key.StartsWith("rule.") =>
            [
                "title",
                "name",
                "count",
                "names",
                "ports",
                "open",
                "image",
                "images",
                "numbers",
                "came",
                "places",
                "or_kernel",
            ],
            "item.todo.same" => ["number"],
            "view.reach.missing" => ["what"],
            "view.blind.past" or "view.blind.same_name" => ["count"],
            "view.holes.because" => ["name", "why"],
            "view.holes.not_looked" or "view.holes.left.name" => ["name"],
            "view.holes.left.port" => ["port"],
            "view.holes.left" or "view.holes.left.many" => ["which"],
            "view.target.socket" => ["path"],
            _ when key.StartsWith("view.target.") => ["name"],
            "view.html.terminal" => ["account", "path", "data", "program"],
            "view.no_visit" or "view.not_whole" or "view.other_version" or "view.damaged" => ["program", "product"],
            "why.because" => ["names"],
            "why.as_of" => ["date"],
            "why.until.read" => ["names"],
            _ when key.StartsWith("why.until.") => [],
            "why.rests_on" => ["text"],
            _ when key.StartsWith("why.rests.") => ["name", "port", "where"],
            _ when key.StartsWith("why.") => ["severity", "names"],
            "told.again.was" or "told.again.was.why" => ["value", "why"],
            "told.moved.for" or "told.moved.program" or "told.moved.both" or "told.moved.program.holds" => ["name"],
            "told.moved.address"
            or "told.moved.same"
            or "told.moved.account"
            or "told.moved.unseen"
            or "told.moved.program.unseen"
            or "told.moved.holds"
            or "told.last.earlier"
            or "told.last.unread"
            or "told.still" => [],
            "told.last.day" => ["date"],
            "told.last.program" or "told.last.none" or "told.last.gone" => ["when", "name"],
            "told.last.program.port" or "told.last.none.port" or "told.last.gone.port" => ["when", "name", "port"],
            "told.changed.then" => ["then"],
            "since.gone.answered" or "since.gone.answered.why" => ["value", "why", "date"],
            "item.devices" or "item.devices.many" => ["names", "ports"],
            "since.rows.not_read" => ["names"],
            "since.may_have_moved" => ["holder", "ports"],
            "answer.put_away" => ["count"],
            "answer.port_last.intended" or "answer.port_last.wrong" => ["name"],
            "told.moved" or "told.moved.why" => ["port", "where", "date", "value", "why"],
            "since.rows.new" => ["row", "from"],
            "since.rows.changed" => ["row", "then", "now"],
            _ when key.StartsWith("undo.") => ["how"],
            "answer.asks_again" => ["when"],
            "answer.short_reason" => ["why"],
            _ when key.StartsWith("answer.") => ["title", "severity"],
            "title" => ["host", "date"],
            "told.item" or "told.item.why" => ["title", "date", "why"],
            "told.changed" => ["then", "now"],
            _ when key.StartsWith("told.again.") => ["name", "date"],
            "opening.looked" => ["areas"],
            "yours.how" or "yours.how.root" or "weekly.how" or "weekly.how.root" => ["command"],
            _ when key.StartsWith("yours.how.") && key.EndsWith(".no_folder") => ["program"],
            _ when key.StartsWith("weekly.how.") && key.EndsWith(".no_folder") => ["program"],
            "pages" => ["home", "place"],
            "opening.yours"
            or "opening.blind"
            or "opening.partly"
            or "yours.more"
            or "yours.only_low"
            or "yours.only_low.blind"
            or "weekly.yours.only_low"
            or "weekly.yours.only_low.blind"
            or "reach.more"
            or "blind.records"
            or "since.more"
            or "all.more"
            or "item.at_least"
            or "weekly.took_over"
            or "opening.answered"
            or "blind.replies"
            or "blind.left" => ["count"],
            "blind.versions" => ["count", "way"],
            "versions.way" => ["product"],
            "opening.seen" => ["seen"],
            "opening.tunnels"
            or "view.tile.questions.tunnel"
            or "view.tile.since.tunnel"
            or "zone.private_network.unless"
            or "zone.this_server.unless"
            or "zone.containers_only.unless"
            or "rests.passed_on"
            or "rests.passed_on.many"
            or "weekly.tunnels.before" => ["names"],
            "seen.holes" => ["count", "fix", "days"],
            "seen.holes.java" => ["days"],
            "seen.apps" => ["count", "namespaces"],
            "seen.jobs" => ["count", "backups"],
            "seen.listeners"
            or "seen.containers"
            or "seen.sites"
            or "reach.hidden.port"
            or "reach.hidden.port.root"
            or "reach.hidden.port.all_seen"
            or "reach.hidden.site" => ["count"],
            "reach.not_running" or "reach.done" => ["names"],
            "item.open_port" => ["names"],
            "item.todo" or "item.undo" or "item.effect" => ["text"],
            "weekly.title" => ["host", "date", "time"],
            "weekly.opening.first" => ["yours"],
            "weekly.opening" => ["new", "gone", "back", "yours"],
            "weekly.more" => ["count"],
            "weekly.blind.area" => ["area", "why"],
            "weekly.blind.part" or "weekly.blind.cluster" => ["part", "why"],
            "weekly.close" or "weekly.close.short" => ["count", "path"],
            "reach.port" or "reach.port.short" => ["port", "proto"],
            "reach.port.on" => ["name", "where"],
            "reach.leads" or "reach.site" or "reach.site.leads" => ["name", "to"],
            "reach.container"
            or "reach.workload"
            or "reach.nothing_there"
            or "reach.not_here"
            or "reach.a_name"
            or "reach.service" => ["name"],
            "reach.socket" => ["path"],
            "reach.rests" => ["text"],
            "reach.rests.each" => ["count", "text"],
            "where.more" => ["first", "second"],
            "unread" => ["what"],
            "unread.who.port" => ["port"],
            "unread.who.in" => ["name", "in"],
            "told.called" => ["title"],
            "told.called.port" or "since.gone.ports" => ["title", "ports"],
            "told.ports" => ["ports"],
            "weekly.called" => ["count"],
            _ when key.StartsWith("unread.") => ["names", "count"],
            _ when key.StartsWith("rests.cluster_here.") => ["name"],
            _ when key.StartsWith("rests.") => ["where"],
            _ when key.StartsWith("where.") => ["addresses", "iface"],
            "opinion.opening" => ["who", "power"],
            "opinion.who.named" => ["model", "program"],
            "opinion.who.address" => ["model"],
            "opinion.who.unnamed" => ["program"],
            "opinion.reasons" => ["reasons"],
            "opinion.words" => ["words"],
            "opinion.none" => ["why"],
            "opinion.not_judged" => ["count", "why"],
            "opinion.next.several" or "opinion.first.answered" or "opinion.rest" or "opinion.rest.all" => ["count"],
            "opinion.grade.wait" => ["severity"],
            "opinion.first.more" => ["ids"],
            "weekly.opinion" => ["id", "title"],
            "weekly.opinion.none" => ["why"],
            _ when key.StartsWith("plugin.known-holes.") => KnownHoles.SlotsFor(key),
            "plugin.hello.first" or "plugin.off_there" => ["command"],
            "plugin.hello.asked" => ["version", "age"],
            "plugin.hello.newer" or "plugin.hello.newer.security" => ["newest", "version"],
            "plugin.after_broke" or "plugin.after_note_broke" => ["name"],
            "plugin.check_no" => ["name", "why"],
            "plugin.tried_no" => ["name", "why"],
            "plugin.nothing_to_try" or "plugin.try_off" => ["name"],
            "plugin.file.arrived" or "plugin.file.arrived.roots" => ["file", "data"],
            "plugin.file.no.link" => ["file", "link", "real"],
            "plugin.file.no.link.way" => ["real"],
            "plugin.file.no.other_files" => ["file", "link"],
            "plugin.file.no.whose" or "plugin.file.no.theirs" => ["file", "who"],
            "plugin.file.no.shut"
            or "plugin.file.no.closed"
            or "plugin.file.no.no_folder"
            or "plugin.file.no.not_a_folder" => ["file", "path"],
            _ when key.StartsWith("plugin.file.no.") => key.EndsWith(".way") ? [] : ["file"],
            "plugin.not_arrived" => ["why"],
            "plugin.not_shown" => ["why", "path"],
            "plugin.too_slow" => ["name", "count"],
            "plugin.stopped" => ["name"],
            "plugin.broke" => ["name", "why"],
            "plugin.open" or "blind.plugin_open" => ["name", "path", "why"],
            _ when key.StartsWith("open_place.") => ["path"],
            "open_way.page" => ["page"],
            "plugin.open_owner" or "plugin.open_owner_root" or "plugin.open_group" => ["place", "who"],
            "plugin.open_everybody" or "plugin.open_list" => ["place"],
            "plugin.no_program" => ["path"],
            "data.not_roots" => ["path", "why", "way"],
            "data.way_own" => ["own"],
            "data.way_own_not" => ["why", "way"],
            "data.way_trust" => ["how"],
            "data.trust.owner" or "data.trust.write" => ["command"],
            "data.way_trust.several" => ["count"],
            "data.link" => ["path", "link"],
            "data.closed" or "data.no_folder" => ["path"],
            "plugin.opinion_none" or "plugin.opinion_there" => ["program"],
            "plugin.is_fixed" or "plugin.is_on" or "plugin.is_off" or "plugin.is_on_by_itself" => ["name", "what"],
            "plugin.is_off_because" => ["name", "what", "why"],
            "plugin.list_on_by_itself" => ["what"],
            "plugin.off_only_because" or "plugin.off_without_writing" => ["why"],
            "plugin.list_off_because" => ["what", "why"],
            "plugin.on_later" => ["name", "why"],
            "plugin.stays_off" => ["name"],
            "plugin.in_doubt" => ["name", "program"],
            "plugin.off_in_the_open" => ["name", "path", "why"],
            "plugin.off_not_kept" => ["name", "path"],
            "plugin.field" => ["word"],
            "plugin.off_unknown" => ["names"],
            "plugin.looks" => ["areas", "count"],
            "plugin.seconds" => ["count"],
            "plugin.held" => ["product"],
            "plugin.not_held" => ["product", "why"],
            "plugin.turned_on" or "plugin.turned_off" or "plugin.was_off" or "plugin.fixed" => ["name"],
            "plugin.unknown" => ["name", "program"],
            "plugin.no_such" => ["name", "word"],
            "plugin.no_value" or "plugin.no_path" => ["word"],
            "plugin.needs_value" => ["name", "word", "what"],
            "plugin.no_name" => ["word", "name"],
            "plugin.no_seconds" => ["word", "least", "most"],
            "plugin.no_file" or "plugin.no_folder" or "plugin.no_data" or "plugin.counts_for" => ["path"],
            "shut.ours" or "shut.others" => ["owner", "account"],
            "shut.always" => ["product"],
            _ when key.StartsWith("shut.") => ["path"],
            "since.more_ports" => ["name", "count", "then"],
            "tunnel.own_port" => ["name", "program"],
            "plugin.not_ours" or "plugin.others" => ["path", "why"],
            "plugin.unusable" => ["path", "why", "program"],
            "plugin.why_off"
            or "plugin.why_unusable"
            or "plugin.why_open"
            or "plugin.other_words"
            or "plugin.some_words" => ["name"],
            "plugin.asked" => ["name", "rows"],
            "item.unchecked.why" => ["why"],
            "item.off" or "item.off.all" or "item.off.some" => ["text"],
            "blind.plugins" => ["why", "program"],
            "since.counts" => ["new", "gone", "still", "unchecked"],
            _ => [],
        };

    public static string Render(Visit visit)
    {
        var note = new Lines();
        var open = visit.Records.Where(r => r.StatusId != FindingRecord.Gone).ToList();
        var answered = open.Where(r => r.StatusId == FindingRecord.Answered).ToList();
        var asked = open.Except(answered).ToList();
        var yours = asked.Where(IsForOwner).ToList();
        var decisions = Order.PerImage(Items(yours.Where(IsToDecide)));
        var blind = visit.Observations.Where(Checker.CouldNotSee).ToList();
        var partly = visit.Observations.Where(o => o.Sight == Sight.Seen && o.ToldGaps.Any()).ToList();
        var tunnels = visit.Reach.Tunnels;

        note.Add("# " + Wording.Say("title", ("host", Clean(visit.Host)), ("date", Day(visit.At))));
        note.Add("");
        note.Add(
            visit.Observations.Count(o => o.Sight is Sight.Seen or Sight.Stale) is var areas && areas == 1
                ? Wording.Say("opening.looked.one")
                : Wording.Say("opening.looked", ("areas", Number(areas)))
        );
        if (Counts(visit) is { Count: > 0 } counts)
        {
            note.Add(Wording.Say("opening.seen", ("seen", string.Join(", ", counts))));
        }

        // It may be one that is allowed to do everything. We do not ask the cluster whether it is.
        if (visit.Observations.Any(o => o.Data is KubeState))
        {
            note.Add(Wording.Say("opening.kubeconfig"));
        }

        note.Add(Wording.Say("opening.yours", ("count", Number(decisions.Count))));
        if (answered.Count > 0)
        {
            note.Add(Wording.Say("opening.answered", ("count", Number(answered.Count))));
        }

        if (blind.Count > 0)
        {
            note.Add(Wording.Say("opening.blind", ("count", Number(blind.Count))));
        }
        // Beside the areas, and before the rest: the rest says that we could look into every area.
        if (visit.UnusablePlugins is not null)
        {
            note.Add(Wording.Say("opening.plugins"));
        }
        else if (visit.OpenPlugins.Count > 0)
        {
            note.Add(Wording.Say("opening.plugin_open"));
        }
        else if (blind.Count == 0)
        {
            note.Add(
                partly.Count > 0 ? Wording.Say("opening.partly", ("count", Number(partly.Count)))
                : tunnels.Count > 0 ? Wording.Say("opening.tunnels", ("names", Tunnels.Names(tunnels)))
                : Wording.Say("opening.none")
            );
        }

        if (visit.TopLines.Count > 0)
        {
            note.Add("");
        }

        foreach (var line in visit.TopLines)
        {
            note.Add(line);
        }

        var called = SamePort.WhoBecame(visit.Records.InOrder());
        Decisions(note, decisions, yours.Count, visit, called);
        CrewWork(note, Items(asked.Where(r => Ours(r).Decision.Owner == "crew")), visit);
        ReachSection.Write(note, visit.Reach, visit.AsRoot, ReachSection.WhatListens(visit.Observations));
        Blind(note, blind, partly, visit);
        if (answered.Count > 0)
        {
            Told(note, answered, called, visit.Moved);
        }

        if (!visit.First)
        {
            Since(note, visit, [.. decisions.Take(MaxDecisions).SelectMany(i => i)], called);
        }

        if (visit.Judgement is { } judgement)
        {
            Opinion(note, judgement, open);
        }

        Everything(note, open, visit);
        if (visit.LastLines.Count > 0)
        {
            note.Add("");
        }

        foreach (var line in visit.LastLines)
        {
            note.Add(line);
        }

        if (NamedPage().IsMatch(note.ToString()))
        {
            note.Add("");
            note.Add(Wording.Say("pages", ("home", Brand.Home), ("place", PlaceOfPages(Program.Version))));
        }

        return note.ToString();
    }

    /// <summary>The words we use for a page of ours. A file of the server with such a name is none.</summary>
    [GeneratedRegex(@"The page docs/[a-z-]+\.md of " + Brand.Product, RegexOptions.CultureInvariant, 250)]
    private static partial Regex NamedPage();

    /// <summary>The pages as they were for this version. A build that nobody gave a version has none, and what follows a "+" names no tag.</summary>
    internal static string PlaceOfPages(string version) =>
        version.Split('+')[0] is var tag && tag.StartsWith("0.0.0", StringComparison.Ordinal) ? "main" : "v" + tag;

    /// <summary>"Nothing" is only good news where we could look.</summary>
    internal static string Nothing(string key, Visit visit) => Wording.Say(SawAll(visit) ? key : "none.blind");

    /// <summary>The same, when there is something that we rate low.</summary>
    internal static string OnlyLow(string key, Visit visit, int low) =>
        Wording.Say(SawAll(visit) ? key : key + ".blind", ("count", Number(low)));

    internal static bool SawAll(Visit visit) =>
        !visit.Observations.Any(o => Checker.CouldNotSee(o) || o.Sight == Sight.Seen && o.ToldGaps.Any());

    /// <summary>
    /// The sentence with the command that answers a finding, with the folder when it is not the usual one. When that would
    /// not stay whole on its way out, there is no command: it would answer in another folder. After a visit as root it is
    /// for root to type.
    /// </summary>
    /// <param name="after">What stands behind it on the same line.</param>
    internal static string HowToAnswer(string key, string id, Visit visit, string after = "")
    {
        key += visit.AsRoot ? ".root" : "";
        var command = $"{Brand.Name} answer {id} intended";
        return
            (visit.Data is { } data ? PluginCommand.WithFolder(command, data) : command) is { } whole
            && Wording.Say(key, ("command", $"`{whole}`")) + after is { Length: <= MaxLine } line
            && Scrubber.Scrub(line).Text == line
            ? line
            : Wording.Say(key + ".no_folder", ("program", Brand.Name)) + after;
    }

    private static List<string> Counts(Visit visit)
    {
        var counts = new List<string>();
        void Say(string key, int count) => counts.Add(Wording.Say(key, ("count", Number(count))));
        foreach (var o in visit.Observations)
        {
            switch (o.Data)
            {
                case Listeners l:
                    Say("seen.listeners", l.Items.Count);
                    break;
                case DockerState d:
                    Say("seen.containers", d.Running);
                    break;
                case KubeState k:
                    var apps = k.Workloads.Where(w => !RuleTable.IsJob(w)).ToList();
                    counts.Add(
                        Wording.Say(
                            "seen.apps",
                            ("count", Number(apps.Count)),
                            ("namespaces", Number(apps.Select(a => a.Namespace).Distinct().Count()))
                        )
                    );
                    if (k.CronJobs.Count > 0)
                    {
                        counts.Add(
                            Wording.Say(
                                "seen.jobs",
                                ("count", Number(k.CronJobs.Count)),
                                ("backups", Number(k.CronJobs.Count(RuleTable.SoundsLikeBackup)))
                            )
                        );
                    }

                    break;
                case ImageHolesData h:
                    counts.Add(
                        Wording.Say(
                            "seen.holes",
                            ("count", Number(h.Images)),
                            ("fix", Number(h.ImagesWithFix)),
                            ("days", KnownHoles.Days(o.SeenAt - h.ListFrom))
                        )
                    );
                    if (h.JavaListFrom is { } java)
                    {
                        counts.Add(Wording.Say("seen.holes.java", ("days", KnownHoles.Days(o.SeenAt - java))));
                    }

                    break;
            }
        }

        // Counted on the map, so that the number is that of the names below. A site can have several names, or none.
        if (visit.Reach.Nodes.Count(n => n.Kind == "site") is > 0 and var sites)
        {
            Say("seen.sites", sites);
        }

        return counts;
    }

    internal static Ours Ours(FindingRecord r) => r.Unmapped.Ours;

    /// <summary>What could not be seen has a section of its own.</summary>
    internal static bool IsForOwner(FindingRecord r) =>
        Ours(r).Decision.Owner == "you" && Ours(r).Kind != Kind.CouldNotSee;

    /// <summary>What we ask about: what is rated medium or higher and has no answer that holds, and what has to be answered again, however it is rated.</summary>
    internal static bool IsToDecide(FindingRecord r) =>
        r.StatusId is not (FindingRecord.Gone or FindingRecord.Answered)
        && IsForOwner(r)
        && (r.SeverityId >= 3 || Standings.Of(r) == Standing.AskedAgain);

    /// <summary>What one rule found, or one case of it, is one item. In the order of the note.</summary>
    internal static List<List<FindingRecord>> Items(IEnumerable<FindingRecord> records) => Order.Items(records, Key);

    /// <summary>The sentence of a record: its rule's, or the one for a special case of the rule.</summary>
    internal static string Key(FindingRecord r)
    {
        var rule = "rule." + r.FindingInfo.Analytic.Uid;
        var facts = Ours(r).Evidence[0].Facts;
        return
            (facts.GetValueOrDefault(RuleTable.Case) ?? facts.GetValueOrDefault(RuleTable.Words)) is { } special
            && Wording.All.ContainsKey($"{rule}.{special}")
            ? $"{rule}.{special}"
            : rule;
    }

    /// <param name="first">Only the first sentence of it, which says what was found and not what it means.</param>
    /// <param name="onlyCounted">How many more there are that have no finding.</param>
    /// <param name="isLeast">There are more than these, and nobody can say how many of them belong here.</param>
    internal static string Sentence(
        List<FindingRecord> item,
        bool first = false,
        int onlyCounted = 0,
        bool isLeast = false
    )
    {
        var key = item.Count + onlyCounted == 1 ? Key(item[0]) : Key(item[0]) + ".many";
        var values = Slots(item, onlyCounted: onlyCounted, isLeast: isLeast);
        var ofThese = values.Single(v => v.Item1 == "open").Item2;
        return !first
            ? Wording.Say(key, values)
            : Wording.SayFirst(key, values) + (ofThese == "" ? "" : $". {ofThese.TrimEnd(' ', '.')}");
    }

    /// <param name="shortId">For a line that somebody answers: each name goes with its id.</param>
    private static (string, string)[] Slots(
        List<FindingRecord> item,
        Func<FindingRecord, string>? shortId = null,
        Print? print = null,
        int onlyCounted = 0,
        bool isLeast = false
    )
    {
        print ??= Print.Note;
        var count = Number(item.Count + onlyCounted);
        // A port on two addresses is two findings, and one name. A finding can have several ports.
        var (ports, isCut) = item[0].FindingInfo.Analytic.Uid is "R-REACH-01" or "R-REACH-02"
            ? SamePort.PortsOf(item)
            : ([], false);
        var names = item.Select(r => r.Resources[0].Name).Distinct().ToList();
        var open =
            item.Count == 1
                ? []
                : item.Where(r => Ours(r).Evidence[0].Facts.ContainsKey(RuleTable.OpenPort))
                    .Select(r => r.Resources[0].Name)
                    .Distinct()
                    .ToList();
        var ofThese =
            open.Count == 0 ? ""
            : open.Count == names.Count ? Wording.Say("item.open_port.all")
            : Wording.Say("item.open_port", ("names", Names(open, print)));
        return
        [
            ("open", ofThese == "" ? "" : ofThese + " "),
            ("title", print.Text(item[0].FindingInfo.Title)),
            ("name", print.Thing(item[0])),
            ("count", isLeast ? Wording.Say("item.at_least", ("count", count)) : count),
            (
                "names",
                Joined(
                    [.. names.Select(print.Name)],
                    shown: shortId is null
                        ? null
                        :
                        [
                            .. names.Select(n =>
                                $"{print.Name(n)} {string.Join(", ", item.Where(r => r.Resources[0].Name == n).Select(shortId))}"
                            ),
                        ],
                    left: ports.Count == 0 ? null : Left,
                    beside: onlyCounted
                )
            ),
            ("came", CameWithTheCluster(item)),
            ("places", Places(item)),
            ("ports", Ports()),
            (
                "or_kernel",
                Wording.Say(
                    ports.Any(p => p.EndsWith("(udp)", StringComparison.Ordinal))
                        ? "item.or_kernel.udp"
                        : "item.or_kernel"
                )
            ),
        ];

        // A record that does not say its ports still has a name.
        int Count() => ports.Count == 0 ? names.Count : ports.Count;
        string Ports() =>
            $"{(isCut ? "more than " : "")}{Number(Count())} {(Count() == 1 && !isCut ? "port" : "ports")}";
        // One name can stand for several ports, so those that are not shown are not as many as the names.
        int Left(int shown) =>
            ports.Except(SamePort.PortsOf(item.Where(r => names.IndexOf(r.Resources[0].Name) < shown)).Ports).Count();
    }

    /// <summary>The owner did not set these up. Their names begin with the namespace, so the line says which ones it means.</summary>
    private static string CameWithTheCluster(List<FindingRecord> item) =>
        item.Any(r => r.Resources[0].Namespace == "kube-system")
            ? Wording.Say(item.Count == 1 ? "item.of_cluster" : "item.of_cluster.some") + " "
            : "";

    /// <summary>What a line counts whose names are namespaces, Compose projects, or containers that belong to none.</summary>
    private static string Places(List<FindingRecord> item)
    {
        var spaces = item.Count(r => r.Resources[0].Namespace is not null);
        return spaces == item.Count ? $"{Number(spaces)} namespaces"
            : spaces == 0 ? $"{Number(item.Count)} places (each a Compose project or a single container)"
            : $"{Number(item.Count)} places (each a namespace, a Compose project or a single container)";
    }

    private static string Names(IEnumerable<string> names, Print print) => Joined([.. names.Select(print.Name)]);

    /// <summary>As many as fit on a line, and how many more there are.</summary>
    /// <param name="and">In a sentence: "a, b and c".</param>
    /// <param name="shown">What to write in the place of each. How many fit is still counted by the names alone.</param>
    /// <param name="left">How many there are beside the first ones, when a name can stand for several.</param>
    /// <param name="beside">How many there are that nobody named.</param>
    internal static string Joined(
        List<string> all,
        bool and = false,
        int most = MaxNamesLength,
        IReadOnlyList<string>? shown = null,
        Func<int, int>? left = null,
        int beside = 0
    )
    {
        var fit = Fit(all, most);
        var more = beside + (fit == all.Count ? 0 : left?.Invoke(fit) ?? all.Count - fit);
        return Joined([.. (shown ?? all).Take(fit)], more, and);
    }

    private static int Fit(List<string> all, int most = MaxNamesLength) =>
        all.TakeWhile((_, i) => i == 0 || all.Take(i + 1).Sum(x => Length(x) + 2) <= most).Count();

    /// <summary>How long it is in the note, also with marks in it. So the view cuts a list where the note does.</summary>
    internal static int Length(string text) => Marks.Plain(text, Clean).Length;

    private static string Joined(List<string> shown, int left, bool and)
    {
        if (and && shown.Count > 1 && left == 0)
        {
            return $"{string.Join(", ", shown.SkipLast(1))} and {shown[^1]}";
        }

        return string.Join(", ", shown) + (left == 0 ? "" : " " + Wording.Say("since.more", ("count", Number(left))));
    }

    private static string Advice(List<FindingRecord> item) => string.Join(" ", Advices(item));

    private static List<string> Advices(List<FindingRecord> item) =>
        [.. RuleTable.Advices([.. item.Select(r => r.Remediation?.Desc)]).Select(Escape)];

    internal static bool HasCritical(FindingRecord r) =>
        Order.IsOfImage(r) && Order.ImageOf(r).Critical is not (null or "0");

    /// <summary>What was found, sentence by sentence. The images say once what the numbers mean, in the first line about one.</summary>
    /// <param name="more">Images stand above it.</param>
    /// <param name="critical">An image in one of the lines has a critical hole.</param>
    internal static IEnumerable<string> Sentences(
        List<FindingRecord> item,
        bool more,
        bool critical,
        Func<FindingRecord, string>? shortId = null,
        Print? print = null
    )
    {
        print ??= Print.Note;
        var isWhole = item.Count == 1 && !more && critical == HasCritical(item[0]);
        if (!Order.IsOfImage(item[0]) || isWhole)
        {
            return Wording.Pieces(item.Count == 1 ? Key(item[0]) : Key(item[0]) + ".many", Slots(item, shortId, print));
        }

        var images = item.Select(Order.ImageOf).Distinct().ToList();
        // Of several the one with the worst numbers. The first one may only be open to more.
        static int Of(string? n) => int.TryParse(n, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var (image, criticalFix, high) = images
            .OrderByDescending(i => Of(i.Critical))
            .ThenByDescending(i => Of(i.High))
            .First();
        var key =
            "rule."
            + KnownHoles.Rule
            + (
                item.Count == 1 ? ".one"
                : images.Count == 1 ? ".image"
                : ".rest"
            );
        return Wording
            .Pieces(
                key,
                [
                    .. Slots(item, shortId, print),
                    ("image", print.Name(image ?? "")),
                    ("images", Number(images.Count)),
                    (
                        "numbers",
                        string.Join(
                            ", ",
                            new[] { (criticalFix, "critical"), (high, "high") }
                                .Where(n => n.Item1 is not (null or "0"))
                                .Select(n => $"{Escape(n.Item1!)} {n.Item2}")
                        )
                    ),
                ]
            )
            .Concat(
                more ? [] : Wording.Pieces("rule." + KnownHoles.Rule + (critical ? ".critical.means" : ".means"), [])
            );
    }

    /// <summary>
    /// Why an item stands where it stands: how bad it is, from where it can be reached, and what that rests on. An item
    /// stands as high as its worst one, so with several it names those.
    /// </summary>
    /// <param name="alone">How bad it is and what the reach rests on stand beside it, so they are left out.</param>
    internal static List<string> Why(List<FindingRecord> item, Print? print = null, bool alone = false)
    {
        print ??= Print.Note;
        static (int, Zone, string?, string?) Place(FindingRecord r) =>
            ReachFacts.Of(r) is var facts && ReachFacts.Asks(r)
                ? (
                    r.SeverityId,
                    ReachFacts.ZoneOf(r),
                    facts.GetValueOrDefault(ReachFacts.Unless),
                    facts.GetValueOrDefault(ReachFacts.AsOf)
                )
                : (r.SeverityId, Zone.ThisServer, null, null);
        var here = item.Where(r => Place(r) == Place(item[0])).ToList();
        var (severity, zone, unless, asOf) = Place(item[0]);
        var why = new List<string>();
        if (here.Count < item.Count)
        {
            why.Add(
                Wording.Say(
                    "why.because",
                    ("names", Joined([.. here.DistinctBy(r => r.Resources[0].Name).Select(print.Thing)]))
                )
            );
        }

        // The words before it have said that it is open.
        var isSaid =
            zone == Zone.Anywhere
            && unless is null
            && asOf is null
            && here.All(r =>
                item.Count == 1 && ReachFacts.Of(r).ContainsKey(RuleTable.OpenPort)
                || RuleTable.AboutPorts.Contains(r.FindingInfo.Analytic.Uid)
            );
        var key =
            !ReachFacts.Asks(item[0]) ? "why.not_asked"
            : isSaid && !alone ? "why.said"
            : zone is Zone.ThisServer or Zone.ContainersOnly ? "why.inside"
            : "why." + CheckupJson.ZoneText(zone);
        key += unless is null ? "" : ".unless";
        (string, string)[] values =
        [
            ("severity", JudgePrompt.Severities[severity - 1]),
            ("names", print.Text(unless ?? "")),
        ];
        why.AddRange(alone ? [Wording.SayAfter(key, "Rated {severity}", values)] : Wording.Pieces(key, values));
        // The title of a port says where it listens, and the one of an app that it uses the server's own network.
        bool SaysItself(string rests) =>
            Ours(item[0]).Kind == Kind.TooMuchReachable
            && (zone == Zone.Anywhere || rests == Wording.Say("rests.server_network").TrimEnd('.'));
        if (
            !alone
            && ReachFacts.Asks(item[0])
            && here.Select(r => ReachFacts.Of(r).GetValueOrDefault(ReachFacts.RestsOn)).Distinct().ToList()
                is [{ Length: > 0 } rests]
            && !SaysItself(rests)
        )
        {
            why.Add(Wording.Say("why.rests_on", ("text", print.Text(rests))));
        }

        if (
            asOf is not null
            && DateOnly.TryParseExact(
                asOf,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var day
            )
        )
        {
            why.Add(Wording.Say("why.as_of", ("date", day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture))));
        }

        var fromThen = here.Where(r =>
                asOf is not null || Ours(r) is { ReachUnreadThen: not null } or { ReachMissing.Count: > 0 }
            )
            .ToList();
        if (fromThen.Count > 0 && ReachFacts.Asks(item[0]) && WaysIn.IsOpen(zone))
        {
            // One that has to be checked again does not come down with what the others wait for.
            var missing = fromThen.Select(r => Ours(r).ReachMissing).ToList();
            why.AddRange(
                Until(missing.Any(m => m.Count == 0) ? [] : [.. missing.SelectMany(m => m).Distinct()], print)
            );
        }

        return why;
    }

    /// <summary>What has to happen before a reach of an earlier visit can come down.</summary>
    private static IEnumerable<string> Until(List<(string Probe, string Part)> missing, Print print)
    {
        if (missing.Any(m => Hidden.IsLine(m.Part)))
        {
            return Wording.Pieces("why.until.answer");
        }

        List<string> names =
        [
            .. missing.Where(m => Hidden.IsFile(m.Probe, m.Part)).Select(m => print.Name(m.Part)),
            .. missing
                .Where(m => !Hidden.IsFile(m.Probe, m.Part))
                .Select(m => Wording.Say("why.until.part." + m.Probe))
                .Distinct(),
        ];
        return names.Count == 0
            ? Wording.Pieces("why.until.checked")
            : Wording.Pieces("why.until.read", ("names", Joined(names, and: true)));
    }

    private static void Decisions(
        Lines note,
        List<List<FindingRecord>> items,
        int all,
        Visit visit,
        ILookup<string, FindingRecord> called
    )
    {
        note.Section("section.yours");
        if (items.Count == 0)
        {
            note.Add(all == 0 ? Nothing("yours.none", visit) : OnlyLow("yours.only_low", visit, all));
            return;
        }
        var shown = items.Take(MaxDecisions).ToList();
        var shortIds = ShortIds(visit);
        string Id(FindingRecord r) => $"`{shortIds[r.FindingInfo.Uid]}`";
        note.Whole(
            "",
            [
                HowToAnswer("yours.how", shortIds[shown[0][0].FindingInfo.Uid], visit),
                Wording.Say(
                    !shown.Any(LeavesOut) ? "yours.how.ids"
                    : IsWhole(visit) ? "yours.how.ids.some"
                    : "yours.how.ids.long"
                ),
                .. shown.Any(s => Named(s) > 1) ? [Wording.Say("yours.how.ids.several")] : (string[])[],
            ]
        );
        note.Add("");
        var said = new List<string>();
        var ofDevices = RuleTable.SomeOfDevices(visit.Observations);
        var critical = shown.SelectMany(s => s).Any(HasCritical);
        for (var i = 0; i < shown.Count; i++)
        {
            var more = shown.Take(i).Any(s => Order.IsOfImage(s[0]));
            var sentences = Sentences(shown[i], more, critical, Id);
            note.Whole(
                $"{i + 1}. ",
                shown[i] is [var one] ? sentences.Select((s, n) => n == 0 ? $"{Id(one)} {s}" : s) : sentences
            );
            note.Whole("   ", Why(shown[i]));
            if (ofDevices is var (ports, devices, areSeveral) && shown[i].Any(r => HasOneOf(r, ports)))
            {
                note.Add("   " + OfDevices(ports, devices, areSeveral, Print.Note));
                ofDevices = null; // once, and it is about all of them
            }

            said.Add(Advice(shown[i]));
            if (said.IndexOf(said[i]) is var first && first < i)
            {
                note.Add("   " + Wording.Say("item.todo.same", ("number", Number(first + 1))));
            }
            else if (Advices(shown[i]) is var advices)
            {
                note.Whole(
                    "   ",
                    [Wording.Say("item.todo", ("text", advices.FirstOrDefault() ?? "")), .. advices.Skip(1)]
                );
            }

            Again(note, shown[i]);
            Called(note, shown[i], called);
            Moved(note, shown[i], visit.Moved);
            SeenBefore(note, shown[i]);
            Unchecked(note, shown[i]);
        }
        if (all - shown.Sum(i => i.Count) is > 0 and var more_)
        {
            note.Add("");
            note.Add(Wording.Say("yours.more", ("count", Number(more_))));
            // One that waits for his answer again is not lost behind the seven.
            var waiting = items.Skip(MaxDecisions).SelectMany(i => i).Where(r => Ours(r).Answer is { Holds: false });
            Again(note, [.. waiting], alone: true, Id);
            var tookOver = items.Skip(MaxDecisions).SelectMany(i => i).Where(r => Ours(r).TookOver).ToList();
            foreach (var r in tookOver.Take(MaxAgain))
            {
                note.Whole(
                    "- ",
                    [$"{Id(r)} {Escape(r.FindingInfo.Title)}.", .. MovedFrom(visit.Moved[r.FindingInfo.Uid][0], r)]
                );
            }

            if (tookOver.Count > MaxAgain)
            {
                note.Add("- " + Wording.Say("since.more", ("count", Number(tookOver.Count - MaxAgain))));
            }
        }
    }

    /// <summary>That a port of these may be the one of a device of the kernel.</summary>
    internal static string OfDevices(PortList ports, string devices, bool areSeveral, Print print) =>
        Wording.Say(
            areSeveral ? "item.devices.many" : "item.devices",
            ("names", print.Marked(devices)),
            ("ports", Picked.Name(ports, "udp"))
        );

    internal static bool HasOneOf(FindingRecord r, PortList ports) =>
        ReachFacts.Of(r).GetValueOrDefault("process") == ""
        && ReachFacts.Of(r).GetValueOrDefault("proto") == "udp"
        && PortList.In(r).Numbers.Intersect(ports.Numbers).Any();

    /// <summary>Whether the line of these has no room for all their names, and so not for all their ids.</summary>
    private static bool LeavesOut(List<FindingRecord> item) => Named(item) < item.Count;

    /// <summary>How many of these the line names, each with its id. A port on two addresses is one name with two.</summary>
    private static int Named(List<FindingRecord> item)
    {
        static string Name(FindingRecord r) => Clean(r.Resources[0].Name);
        var names = item.Select(Name).Distinct().ToList();
        var shown = names.Take(Fit(names)).ToHashSet();
        return item.Count(r => shown.Contains(Name(r)));
    }

    /// <summary>Whether "Everything we saw" has a line for each finding.</summary>
    internal static bool IsWhole(Visit visit) =>
        visit.Records.Count(r => r.StatusId != FindingRecord.Gone) <= MaxListed;

    /// <summary>As few signs of each id as the answer command takes, and as many as tell it from every other.</summary>
    private static Dictionary<string, string> ShortIds(Visit visit)
    {
        var all = visit.Records.Select(r => r.FindingInfo.Uid).Distinct().Order(StringComparer.Ordinal).ToList();
        // In this order the one that is most like it stands beside it.
        static int Same(string a, string b) => a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        return all.Select(
                (id, i) =>
                    (
                        id,
                        Signs: new[]
                        {
                            AnswerCommand.ShortestId,
                            i > 0 ? Same(id, all[i - 1]) + 1 : 0,
                            i < all.Count - 1 ? Same(id, all[i + 1]) + 1 : 0,
                        }.Max()
                    )
            )
            .ToDictionary(s => s.id, s => s.id[..Math.Min(s.Signs, s.id.Length)]);
    }

    internal static bool AreSecretFiles(List<FindingRecord> item) =>
        item[0].FindingInfo.Analytic.Uid == SecretWalk.Rule;

    private static void CrewWork(Lines note, List<List<FindingRecord>> items, Visit visit)
    {
        note.Section("section.crew");
        if (items.Count == 0)
        {
            note.Add(Nothing("crew.none", visit));
        }

        foreach (var item in items)
        {
            var ours = Ours(item[0]);
            note.Add("- " + Sentence(item, onlyCounted: AreSecretFiles(item) ? visit.OnlyCounted : 0));
            note.Add("  " + Wording.Say("item.todo", ("text", Advice(item))));
            if (ours.Proposal is { } proposal)
            {
                note.Add("  " + Wording.Say("item.effect", ("text", Escape(proposal.Effect))));
            }

            note.Add(
                "  "
                    + Wording.Say(
                        "item.undo",
                        ("text", Wording.Say("undo." + ours.Undo.Possible, ("how", Escape(ours.Undo.How))))
                    )
            );
            Again(note, item);
            Unchecked(note, item);
        }
    }

    /// <summary>What we did not see again of what the line is about, and why not.</summary>
    private static void Unchecked(Lines note, List<FindingRecord> item)
    {
        if (Unchecked(item) is { Count: > 0 } sentences)
        {
            note.Whole("   ", sentences);
        }
    }

    /// <summary>The same in sentences. None: we saw all of it again.</summary>
    internal static List<string> Unchecked(List<FindingRecord> item, Print? print = null)
    {
        print ??= Print.Note;
        var details = item.Select(r => r.StatusDetail).OfType<string>().ToList();
        if (details.Count == 0)
        {
            return [];
        }

        var form =
            item.Count == 1 ? ""
            : details.Count == item.Count ? ".all"
            : ".some";
        // What is missing stands before a colon and begins a sentence. A reason alone may begin with the name of a program.
        string Reason(string why) =>
            why.Contains(": ")
                ? Begin(print.Text(why)) + "."
                : Wording.Say("item.unchecked.why", ("why", print.Text(why)));
        var byReason = details.Distinct().ToLookup(d => d.StartsWith(NotChecked.ThisTime, StringComparison.Ordinal));
        return
        [
            .. byReason[true].Any() ? [Wording.Say("item.unchecked" + form)] : (string[])[],
            .. byReason[true].Take(MaxReasons).Select(d => Reason(d[NotChecked.ThisTime.Length..])),
            .. byReason[false].Select(d => Wording.Say("item.off" + form, ("text", Begin(print.Text(d))))),
        ];
    }

    private static string Unlock(string? unlock, Print print) => unlock is null ? "" : " " + print.Text(unlock);

    /// <summary>An area that did not let us in, and why.</summary>
    internal static string OfArea(Observation o, Print print) =>
        $"{print.Text(RuleTable.ProbeTitle(o.Probe))}: {print.Text(o.Why ?? "")}.{Unlock(o.Unlock, print)}";

    /// <summary>What we did not see of an area.</summary>
    internal static string OfGap(Gap gap, Print print) =>
        $"{Begin(print.Text(gap.What))}: {print.Text(gap.Why)}.{Unlock(gap.Unlock, print)}";

    /// <summary>What we cannot see of the programs that pass ports on, one by one.</summary>
    internal static List<string> OfTunnels(Visit visit)
    {
        var asked = visit.Records.Where(IsToDecide).SelectMany(Programs).ToHashSet();
        var withPort = Tunnels
            .WithOwnWayOut(visit.Observations)
            .Where(p => !asked.Contains(p))
            .ToLookup(p => Tunnels.OfProgram(p)!);
        return
        [
            .. Tunnels
                .Of(visit.Reach.Tunnels)
                .Select(t =>
                    $"{t.InFull}: {Can(t)}{string.Concat(withPort[t.Id].Select(p => " " + Wording.Say("tunnel.own_port", ("name", t.Name), ("program", p))))}"
                ),
        ];
    }

    private static void Blind(Lines note, List<Observation> blind, List<Observation> partly, Visit visit)
    {
        note.Section("section.blind");
        void Area(Observation o)
        {
            note.Add("- " + (o.Sight == Sight.Seen ? Escape(RuleTable.ProbeTitle(o.Probe)) : OfArea(o, Print.Note)));
            foreach (var gap in o.ToldGaps)
            {
                note.Add("  - " + OfGap(gap, Print.Note));
            }
        }

        var tunnels = OfTunnels(visit);
        if (
            blind.Count == 0
            && partly.Count == 0
            && tunnels.Count == 0
            && visit.UnusablePlugins is null
            && visit.OpenPlugins.Count == 0
        )
        {
            note.Add(Wording.Say("blind.none"));
        }

        blind.ForEach(Area);
        if (partly.Count > 0)
        {
            if (blind.Count > 0)
            {
                note.Add("");
            }

            note.Add(Wording.Say("blind.partly"));
            note.Add("");
            partly.ForEach(Area);
        }
        if (tunnels.Count > 0)
        {
            if (blind.Count + partly.Count > 0)
            {
                note.Add("");
            }

            note.Add(Wording.Say("blind.tunnels"));
            note.Add("");
            tunnels.ForEach(t => note.Add("- " + t));
        }
        foreach (var (_, text) in OwnFiles(visit))
        {
            note.Add("");
            note.Whole("", InSentences(text));
        }
    }

    /// <summary>The programs that hold the port of a finding. None: it is not about a port, or we saw no name.</summary>
    private static string[] Programs(FindingRecord r) =>
        RuleTable.AboutPorts.Contains(r.FindingInfo.Analytic.Uid)
            ? ReachFacts
                .Of(r)
                .GetValueOrDefault("process", "")
                .Split(Counted.Between, StringSplitOptions.RemoveEmptyEntries)
            : [];

    /// <summary>What a tunnel program can do. Tailscale's own network is not the internet, so it has a sentence of its own.</summary>
    internal static string Can(Tunnel tunnel) =>
        Wording.Say(tunnel.Id == Tunnels.Tailscale ? "tunnel.tailscale" : "tunnel.other");

    /// <summary>Between two sentences.</summary>
    [GeneratedRegex(@"(?<=\.) (?=[A-Z])", RegexOptions.CultureInvariant, 250)]
    private static partial Regex SentenceEnd();

    internal static string[] InSentences(string text) => SentenceEnd().Split(text);

    /// <summary>What we could not do with our own files, in both notes. When a record cannot be read, that says enough about the last visit.</summary>
    /// <param name="most">So long may a text be. One that would be cut says what to do without the command. 0: it may be of any length.</param>
    internal static IEnumerable<(string Key, string Text)> OwnFiles(Visit visit, int most = 0, Print? print = null) =>
        new[]
        {
            ("blind.records", visit.DamagedRecords),
            ("blind.last_visit", visit.LastVisitUnread && visit.DamagedRecords == 0 ? 1 : 0),
            ("blind.versions", visit.OtherVersions),
            ("blind.replies", visit.DamagedReplies),
            ("blind.left", visit.LeftReplies),
        }
            .Where(own => own.Item2 > 0)
            .Select(own => (own.Item1, Wording.Say(own.Item1, ("count", Number(own.Item2)), ("way", WayWithVersions))))
            .Concat(
                visit.UnusablePlugins is { } why
                    ?
                    [
                        (
                            "blind.plugins",
                            Wording.Say("blind.plugins", ("why", Wording.Say(why)), ("program", Brand.Name))
                        ),
                    ]
                    : []
            )
            .Concat(
                visit.OpenPlugins.Select(p =>
                    (
                        "blind.plugin_open",
                        // What to do stands at the end. So where there is too little room, the names get shorter, and which
                        // page has the commands stands only in the full note.
                        new[] { (200, true), (40, true), (40, false), (10, false) }
                            .Select(it => NotOurs(p.Key, it.Item2 ? p.Value : p.Value.WithoutPage, it.Item1, print))
                            .SkipWhile((text, i) => i < 3 && most > 0 && text.Length > most)
                            .First()
                    )
                )
            );

    private static string NotOurs(string plugin, OpenPath open, int most, Print? print)
    {
        string Said(string text) => (print ?? Print.Note).Text(PlainText.Short(text, most));
        return Wording.Say(
            "blind.plugin_open",
            ("name", plugin),
            ("path", Said(open.Path)),
            ("why", open.InWords(Said))
        );
    }

    /// <summary>What to do about a record of another version. The answer command says it too.</summary>
    internal static string WayWithVersions => Wording.Say("versions.way", ("product", Brand.Product));

    /// <summary>With a capital, for the beginning of a line. In a record the same words stand in the middle of a sentence.</summary>
    internal static string Begin(string text) =>
        Marks.FirstOf(text) is var at && at < text.Length
            ? text[..at] + char.ToUpperInvariant(text[at]) + text[(at + 1)..]
            : text;

    /// <summary>What the owner answered, one by one, because each answer was given to one finding.</summary>
    private static void Told(
        Lines note,
        List<FindingRecord> answered,
        ILookup<string, FindingRecord> called,
        IReadOnlyDictionary<string, IReadOnlyList<Reply>> moved
    )
    {
        note.Section("section.told");
        var first = true;
        foreach (var (key, value) in new[] { ("told.intended", ReplyValue.Intended), ("told.wrong", ReplyValue.Wrong) })
        {
            var list = answered.Where(r => Ours(r).Answer!.Value == value).InOrder().ToList();
            if (list.Count == 0)
            {
                continue;
            }

            if (!first)
            {
                note.Add("");
            }

            first = false;
            note.Add(Wording.Say(key));
            note.Add("");
            foreach (var r in list.Take(MaxRows))
            {
                var answer = Ours(r).Answer!;
                note.Add(
                    "- "
                        + Wording.Say(
                            answer.Why is null ? "told.item" : "told.item.why",
                            ("title", Escape(r.FindingInfo.Title)),
                            ("date", Day(answer.At)),
                            ("why", Escape(answer.Why ?? ""))
                        )
                );
                List<string> since =
                [
                    .. !answer.ProgramUnseen ? []
                    : LastSaw(r).ToList() is { Count: > 0 } saw ? saw
                    : [Wording.Say("told.unseen")],
                    .. answer.PortsThen is { } ports
                        ? [Wording.Say("told.ports", ("ports", Escape(ports)))]
                        : (string[])[],
                ];
                if (since.Count > 0)
                {
                    note.Whole("   ", [.. since, Wording.Say("told.still")]);
                }

                Called(note, [r], called);
                Moved(note, [r], moved);
                Unchecked(note, [r]);
            }
            if (list.Count > MaxRows)
            {
                note.Add("- " + Wording.Say("since.more", ("count", Number(list.Count - MaxRows))));
            }
        }
    }

    /// <summary>Why something the owner has answered is asked again, and what it was then and is now.</summary>
    internal static string Reason(FindingRecord r)
    {
        var answer = Ours(r).Answer!;
        return string.Join(
            " ",
            [.. Again(r), Was(answer.Value, null, "told.again.was", Print.Note), .. ThenAndNowPieces(r, answer.Changes)]
        );
    }

    /// <summary>
    /// What an earlier visit saw on the port, with its day, and that this one could not see it. Nothing when this one saw
    /// the holder, or nobody ever did. Who holds it "now" is said only by a visit that sees it.
    /// </summary>
    /// <param name="ofSeveral">The sentence stands under a line about several ports, so it names the one.</param>
    internal static IEnumerable<string> LastSaw(FindingRecord r, bool ofSeveral = false, Print? print = null)
    {
        print ??= Print.Note;
        var key =
            LastSeen.IsProgramOfBefore(r) ? "told.last.program"
            : LastSeen.IsProgramGone(r) ? "told.last.gone"
            : LastSeen.IsNoProgramOfBefore(r) ? "told.last.none"
            : null;
        if (key is null)
        {
            return [];
        }

        // Before "there" our usual words would read as if the name stood there.
        var ofUnread = Wording.Say("told.last.unread");
        var program = (LastSeen.NameOf(r) ?? "").Replace(Listener.Unread, ofUnread);
        return Wording.Pieces(
            ofSeveral ? key + ".port" : key,
            (
                "when",
                LastSeen.DayOf(r) is { } day
                    ? Wording.Say("told.last.day", ("date", Day(new DateTimeOffset(day, default, TimeSpan.Zero))))
                    : Wording.Say("told.last.earlier")
            ),
            ("name", Named()),
            ("port", print.Thing(r))
        );

        // Several programs can have shared the port, and one of them had a name that we could not read.
        string Named() =>
            program.Contains(ofUnread, StringComparison.Ordinal)
                ? string.Join(
                    Counted.Between,
                    program.Split(Counted.Between).Select(p => p == ofUnread ? print.Ours(p) : print.Name(p))
                )
                : print.Name(PlainText.Short(program, MaxValue));
    }

    /// <summary>The same for a question that nobody answered. Where an old answer stands, it is said there.</summary>
    private static void SeenBefore(Lines note, List<FindingRecord> item)
    {
        var all = item.Where(r => Standings.Of(r) == Standing.NotAnswered)
            .Select(r => LastSaw(r, ofSeveral: item.Count > 1).ToList())
            .Where(s => s.Count > 0)
            .ToList();
        foreach (var sentences in all.Take(MaxAgain))
        {
            note.Whole("   ", sentences);
        }

        if (all.Count > MaxAgain)
        {
            note.Add("   " + Wording.Say("since.more", ("count", Number(all.Count - MaxAgain))));
        }
    }

    /// <summary>A way in that we saw since then, and not this time, is no "more severe now".</summary>
    internal static IEnumerable<string> Again(FindingRecord r, Print? print = null)
    {
        print ??= Print.Note;
        var answer = Ours(r).Answer!;
        return Wording.Pieces(
            "told.again." + (answer.WayInSince ? "way_in_before" : answer.ChangedHow),
            // The subject has the numbers of now, and he answered for those of then.
            ("name", answer.PortsThen is { } ports ? print.Ours(ports) : print.Thing(r)),
            ("date", Day(answer.At))
        );
    }

    /// <summary>The old answer, in the words that a person typed.</summary>
    private static string Was(ReplyValue value, string? why, string key, Print print, params (string, string)[] more) =>
        Wording.Say(
            why is null ? key : key + ".why",
            [("value", AnswerCommand.Word(value)), ("why", why is null ? "" : print.Text(why)), .. more]
        );

    internal static string ThenAndNow(FindingRecord r, IReadOnlyList<Change> changes) =>
        string.Join(" ", ThenAndNowPieces(r, changes));

    /// <summary>What it was and what it is. A program that only an earlier visit saw is not called the one of now.</summary>
    internal static IEnumerable<string> ThenAndNowPieces(
        FindingRecord r,
        IReadOnlyList<Change> changes,
        Print? print = null
    )
    {
        print ??= Print.Note;
        var saw = LastSaw(r, print: print).ToList();
        var ofHolder = saw.Count == 0 ? null : changes.FirstOrDefault(c => c.Fact == "process");
        var others = changes.Where(c => c != ofHolder).ToList();
        return
        [
            .. others.Count > 0 ? ThenAndNowPieces(others, print) : [],
            .. ofHolder is null ? [] : Wording.Pieces("told.changed.then", ("then", print.Text(ofHolder.Then))),
            .. saw,
        ];
    }

    private static IEnumerable<string> ThenAndNowPieces(IReadOnlyList<Change> changes, Print print)
    {
        string Said(IEnumerable<string> values) => string.Join("; ", values.Select(v => print.Text(InShort(v))));
        return Wording.Pieces(
            "told.changed",
            ("then", Said(changes.Select(c => c.Then))),
            ("now", Said(changes.Select(c => c.Now)))
        );
    }

    /// <summary>What a fact was or is, as long as it may be in a sentence.</summary>
    internal static string InShort(string value) => PlainText.ShortWords(value, MaxValue);

    /// <param name="alone">What was found does not stand above it, so each line says it.</param>
    private static void Again(
        Lines note,
        List<FindingRecord> item,
        bool alone = false,
        Func<FindingRecord, string>? shortId = null
    )
    {
        var indent = alone ? "- " : "   ";
        var again = item.Where(r => Ours(r).Answer is { Holds: false }).ToList();
        foreach (var r in again.Take(MaxAgain))
        {
            var answer = Ours(r).Answer!;
            note.Whole(
                indent,
                [
                    .. alone ? [$"{shortId?.Invoke(r)} {Escape(r.FindingInfo.Title)}.".Trim()] : (string[])[],
                    .. Again(r),
                    Was(answer.Value, answer.Why, "told.again.was", Print.Note),
                    .. ThenAndNowPieces(r, answer.Changes),
                ]
            );
        }

        if (again.Count > MaxAgain)
        {
            note.Add(indent + Wording.Say("since.more", ("count", Number(again.Count - MaxAgain))));
        }
    }

    /// <summary>What an earlier note said of the same port. Under one line about several ports, of which one.</summary>
    private static void Called(Lines note, List<FindingRecord> item, ILookup<string, FindingRecord> called)
    {
        var old = item.SelectMany(r => called[r.FindingInfo.Uid].Select(o => (Old: o, Now: r))).ToList();
        foreach (var (r, now) in old.Take(MaxAgain))
        {
            note.Add("   " + SaidBefore(r, now, ofSeveral: item.Count > 1));
        }

        if (old.Count > MaxAgain)
        {
            note.Add("   " + Wording.Say("since.more", ("count", Number(old.Count - MaxAgain))));
        }
    }

    /// <summary>It names the ports in question where the words around it do not: under a line about several, and when the old title leaves some out.</summary>
    internal static string SaidBefore(FindingRecord old, FindingRecord now, bool ofSeveral = false, Print? print = null)
    {
        print ??= Print.Note;
        var title = ("title", print.Text(old.FindingInfo.Title));
        return (ofSeveral || !PortList.In(old).IsNamedWhole) && SamePort.InBoth(old, now) is { Count: > 0 } ports
            ? Wording.Say("told.called.port", title, ("ports", Ports(ports, print)))
            : Wording.Say("told.called", title);
    }

    private static string Ports(IReadOnlyList<string> ports, Print print) =>
        Joined([.. ports.Select(p => "port " + print.Ours(p))], and: true);

    /// <summary>What is gone. When only some of its ports are closed, only those are.</summary>
    internal static string GoneOf(FindingRecord r, Print print) =>
        Ours(r).ClosedPorts is { } closed
            ? Wording.Say(
                "since.gone.ports",
                ("title", print.Text(r.FindingInfo.Title)),
                ("ports", Begin(Ports(closed, print)))
            )
            : print.Text(r.FindingInfo.Title);

    /// <summary>The answers for the same port at another address, which went away with that one.</summary>
    private static void Moved(
        Lines note,
        List<FindingRecord> item,
        IReadOnlyDictionary<string, IReadOnlyList<Reply>> moved
    )
    {
        var old = item.SelectMany(r => moved.GetValueOrDefault(r.FindingInfo.Uid, []).Select(a => (Answer: a, Now: r)))
            .DistinctBy(a => a.Answer.Uid)
            .ToList();
        foreach (var (answer, now) in old.Take(MaxAgain))
        {
            note.Whole("   ", MovedFrom(answer, now));
        }

        if (old.Count > MaxAgain)
        {
            note.Add("   " + Wording.Say("since.more", ("count", Number(old.Count - MaxAgain))));
        }
    }

    private const string TheKernel = "what we take for the kernel";

    /// <summary>Who has the port: its program, or the container that Docker publishes it for.</summary>
    internal static string HolderOf(string rule, string subject, IReadOnlyDictionary<string, string> facts) =>
        ContainerOf(rule, subject) is { } container ? container
        : facts.GetValueOrDefault("process") is { Length: > 0 } program ? program
        : facts.ContainsKey(RuleTable.ByKernel) ? TheKernel
        : facts.ContainsKey(RuleTable.NoProgram) ? Wording.Say("told.moved.none")
        : "";

    private static string? ContainerOf(string rule, string subject) =>
        rule == "R-REACH-03" && subject.Split('/') is ["docker", { Length: > 0 } container, ..] ? container : null;

    /// <summary>What he said, what that was for, and what is not the same any more.</summary>
    internal static IEnumerable<string> MovedFrom(Reply answer, FindingRecord now, Print? print = null)
    {
        print ??= Print.Note;
        static string[] Addresses(IReadOnlyDictionary<string, string> of) =>
            (of.GetValueOrDefault("addresses") ?? "").Split(Counted.Between, StringSplitOptions.RemoveEmptyEntries)
                is var all
            && all.Any(Zones.IsEverywhere)
                ? []
                : all;
        // A container can be called like what we say where there is no program.
        string Named(string rule, string subject, string holder) =>
            holder == "" ? Wording.Say("since.rows.no_program")
            : ContainerOf(rule, subject) is not null ? print.Name(PlainText.Short(holder, MaxValue))
            : holder == TheKernel || holder == Wording.Say("told.moved.none") ? print.Ours(holder)
            : print.Program(PlainText.Short(holder, MaxValue));
        var (facts, factsNow) = (answer.Seen.Facts, LastSeen.Of(now).Facts);
        var addresses = Addresses(facts);
        var (holder, holderNow) = (
            HolderOf(answer.RuleId, answer.Subject, facts),
            HolderOf(now.FindingInfo.Analytic.Uid, now.Resources[0].Uid, factsNow)
        );
        var moved = !addresses.ToHashSet().SetEquals(Addresses(factsNow));
        var isOfAnother =
            facts.GetValueOrDefault(RuleTable.SocketUid) is { } account
            && factsNow.GetValueOrDefault(RuleTable.SocketUid) is { } its
            && !LastSeen.Share(account, its);
        yield return Was(
            answer.Value,
            answer.Why,
            "told.moved",
            print,
            (
                "port",
                print.Ours(Picked.Name(PortList.In(facts) ?? new([], false), facts.GetValueOrDefault("proto", "")))
            ),
            (
                "where",
                addresses.Length == 0
                    ? Wording.Say("where.every")
                    : Joined([.. addresses.Select(print.Address)], and: true)
            ),
            ("date", Day(answer.At))
        );
        yield return Wording.Say("told.moved.for", ("name", Named(answer.RuleId, answer.Subject, holder)));
        var holds = Standings.Of(now) == Standing.Holds;
        var saw = LastSaw(now, print: print).ToList();
        if (holder != holderNow && saw.Count > 0)
        {
            foreach (var sentence in saw)
            {
                yield return sentence;
            }

            yield return Wording.Say(
                holds ? "told.moved.holds"
                : moved ? "told.moved.address"
                : "told.moved.unseen"
            );
            yield break;
        }

        yield return Wording.Say(
            (holds, moved, holder != holderNow) switch
            {
                (true, _, true) => "told.moved.program.holds",
                (true, _, false) => "told.moved.holds",
                (_, false, true) when holderNow == "" => "told.moved.program.unseen",
                (_, true, true) => "told.moved.both",
                (_, true, false) => "told.moved.address",
                (_, false, true) => "told.moved.program",
                (_, false, false) when isOfAnother => "told.moved.account",
                _ => "told.moved.same",
            },
            ("name", Named(now.FindingInfo.Analytic.Uid, now.Resources[0].Uid, holderNow))
        );
    }

    /// <summary>
    /// What was answered for something that is gone now. Without it the answer would go away and nobody would say so. Where
    /// another finding quotes it, that is enough.
    /// </summary>
    internal static string? AnswerTo(FindingRecord gone, Visit visit, Print? print = null) =>
        Ours(gone).Became is null
        && !visit.Moved.Values.SelectMany(m => m).Any(a => a.Uid == gone.FindingInfo.Uid)
        && visit.AnswerOfGone(gone) is { } answer
            ? Was(answer.Value, answer.Why, "since.gone.answered", print ?? Print.Note, ("date", Day(answer.At)))
            : null;

    /// <summary>The line of something that is gone, with the answer it had.</summary>
    internal static string GoneOf(FindingRecord r, Visit visit) =>
        AnswerTo(r, visit) is { } answer ? $"{Ended(GoneOf(r, Print.Note))} {answer}" : GoneOf(r, Print.Note);

    /// <summary>With a full stop, also when it had none.</summary>
    internal static string Ended(string text) => text.EndsWith('.') ? text : text + ".";

    /// <summary>Ports and sites that raise no question get no answer. So it is said when one is new, or another program holds it.</summary>
    private static void RowsSince(Lines note, Visit visit)
    {
        var since = RowsSince(visit, visit.Earlier);
        foreach (var doubt in DoubtsAbout(since))
        {
            note.Add("");
            note.Add(doubt);
        }

        if (since?.Changes is not { Count: > 0 } changes)
        {
            return;
        }

        note.Add("");
        note.Add(Wording.Say("since.rows"));
        note.Add("");
        foreach (var change in changes.Take(MaxChanges))
        {
            note.Add("- " + OfRow(change, Print.Note));
        }

        if (changes.Count > MaxChanges)
        {
            note.Add("- " + Wording.Say("since.more", ("count", Number(changes.Count - MaxChanges))));
        }
    }

    /// <summary>What changed among the ports and sites that no finding is about. null: the list to compare with cannot be read.</summary>
    /// <param name="earlier">The visits to compare with, the last one first.</param>
    internal static RowsSince? RowsSince(Visit visit, IReadOnlyList<EarlierVisit> earlier)
    {
        if (earlier is not [{ Map: not null }, ..])
        {
            return null;
        }

        var asked = visit
            .Records.Where(r =>
                r.StatusId != FindingRecord.Gone && RuleTable.AboutPorts.Contains(r.FindingInfo.Analytic.Uid)
            )
            .Select(r => (Subject: r.Resources[0].Uid, Facts: ReachFacts.Of(r)))
            .Select(r => (r.Subject, r.Facts, Subjects: Picked.SubjectsOf(r.Subject, r.Facts)))
            .ToList();
        var edges = visit.Reach.Edges.ToLookup(e => e.From);
        var notRoots = visit
            .Observations.Select(o => o.Data)
            .OfType<Listeners>()
            .SelectMany(l => l.Items)
            .Where(l => !l.CanBeRoots)
            .Select(l => $"listener:{l.Proto}/{l.Addr}/{l.Port}")
            .ToHashSet();
        // On the other family the same number can be somebody else's.
        bool CanBeDockers(Node node) =>
            edges[node.Id].Any(e => e.Kind == "published_by")
            || !notRoots.Contains(node.Id)
                && edges[node.Id]
                    .Where(e => e.Kind == "held_by")
                    .All(e => e.To is "process:" + RuleTable.DockersHelper or "process:" + RuleTable.Dockerd);
        return RowChanges.Between(earlier, visit.Reach, new Hidden(visit.Observations, visit.Reach), node =>
            asked.Any(a =>
                WaysIn.SubjectsOf(node).Any(a.Subjects.Contains)
                // Docker's finding is about the container's port on every address that is open.
                || a.Subject.StartsWith("docker/", StringComparison.Ordinal)
                    && node.Zone == Zone.Anywhere
                    && CanBeDockers(node)
                    && WaysIn.PortOf(node) is var (proto, port)
                    && (proto, Number(port)) == (a.Facts.GetValueOrDefault("proto"), a.Facts.GetValueOrDefault("port"))
            )
        );
    }

    /// <summary>Why a port or a site may be new without a word about it. Only our own words.</summary>
    internal static IEnumerable<string> DoubtsAbout(RowsSince? since)
    {
        if (since is null)
        {
            yield return Wording.Say("since.rows.unknown");
            yield break;
        }

        if (since.IsOlder)
        {
            yield return Wording.Say("since.rows.older");
        }

        if (since.NotRead.Count > 0)
        {
            yield return Wording.Say(
                "since.rows.not_read",
                ("names", Joined([.. since.NotRead.Select(p => Wording.Say("since.rows.part." + p))], and: true))
            );
        }
    }

    /// <summary>One port or site that is new, or has another program behind it.</summary>
    internal static string OfRow(RowChange change, Print print)
    {
        string Programs(IReadOnlyList<string> names) =>
            names.Count == 0
                ? Wording.Say("since.rows.no_program")
                : Joined([.. names.Select(print.Program)], and: true);
        var node = change.Nodes[0];
        var row =
            node.Kind == "site"
                ? Wording.Say("reach.site", ("name", print.Name(node.Name)))
                : Wording.Say(
                    "reach.port.on",
                    (
                        "name",
                        WaysIn.PortOf(node) is var (proto, port)
                            ? Wording.Say("reach.port", ("port", Number(port)), ("proto", proto))
                            : ""
                    ),
                    ("where", ReachSection.Rows.Where(change.Nodes, print))
                );
        return change.Then is { } then
            ? Wording.Say("since.rows.changed", ("row", row), ("then", Programs(then)), ("now", Programs(change.Now)))
            : Wording.Say(
                "since.rows.new",
                (
                    "row",
                    node.Kind == "site" ? row : Wording.Say("reach.leads", ("name", row), ("to", Programs(change.Now)))
                ),
                ("from", Wording.Say("since.rows.from." + CheckupJson.ZoneText(change.Seen)))
            );
    }

    /// <summary>A program with the name of a tunnel that holds more ports than before.</summary>
    internal static string OfMorePorts((string Program, int Then, int Now) more, Print print) =>
        Wording.Say(
            "since.more_ports",
            ("name", print.Name(more.Program)),
            ("count", Number(more.Now)),
            ("then", Number(more.Then))
        );

    /// <param name="shown">What stands in "Yours to decide", with the answer it had at another address.</param>
    private static void Since(
        Lines note,
        Visit visit,
        IReadOnlyCollection<FindingRecord> shown,
        ILookup<string, FindingRecord> called
    )
    {
        var records = visit.Records;
        note.Section("section.since");
        var fresh = records.Where(r => r.StatusId == FindingRecord.New).ToList();
        var closed = records.Where(r => r.StatusId == FindingRecord.Gone).ToList();
        var gone = closed.Where(r => Ours(r).IsClosed).ToList();
        var unchecked_ = records.Count(r => r.StatusDetail is not null);
        note.Add(
            Wording.Say(
                "since.counts",
                ("new", Number(fresh.Count)),
                ("gone", Number(gone.Count)),
                ("still", Number(records.Count - fresh.Count - closed.Count - unchecked_)),
                ("unchecked", Number(unchecked_))
            )
        );
        foreach (var (key, list) in new[] { ("since.new", fresh), ("since.gone", gone) })
        {
            if (list.Count == 0)
            {
                continue;
            }

            note.Add("");
            note.Add(Wording.Say(key));
            note.Add("");
            foreach (var r in list.InOrder().Take(MaxChanges))
            {
                note.Add("- " + (r.StatusId == FindingRecord.Gone ? GoneOf(r, visit) : Escape(r.FindingInfo.Title)));
                if (!shown.Contains(r))
                {
                    Called(note, [r], called);
                    Moved(note, [r], visit.Moved);
                }
            }

            if (list.Count > MaxChanges)
            {
                note.Add("- " + Wording.Say("since.more", ("count", Number(list.Count - MaxChanges))));
            }
        }

        if (visit.MorePorts.Count > 0)
        {
            note.Add("");
            foreach (var more in visit.MorePorts)
            {
                note.Add("- " + OfMorePorts(more, Print.Note));
            }
        }

        RowsSince(note, visit);
    }

    /// <summary>
    /// What the model said. Nobody else reads the judgement: the rest of the note is made without it, in the same order.
    /// </summary>
    private static void Opinion(Lines note, Judgement judgement, List<FindingRecord> open)
    {
        note.Section("section.opinion");
        if (judgement.Chunks.All(c => !c.Judged))
        {
            note.Add(Wording.Say("opinion.none", ("why", Why(judgement))));
            return;
        }
        note.Add(
            Wording.Say(
                "opinion.opening",
                (
                    "who",
                    judgement.Model is { } model
                        ? judgement.Adapter == HttpJudge.Id
                            ? Wording.Say("opinion.who.address", ("model", Clean(model)))
                            : Wording.Say(
                                "opinion.who.named",
                                ("model", Clean(model)),
                                ("program", Clean(judgement.Adapter))
                            )
                        : Wording.Say("opinion.who.unnamed", ("program", Clean(judgement.Adapter)))
                ),
                (
                    "power",
                    Wording.Say(judgement.Adapter == HttpJudge.Id ? "opinion.power.address" : "opinion.power.program")
                )
            )
        );

        // What the owner has answered went along, so that the model knows the whole server. It is not open, so it is not in here.
        var said = Said(judgement, open);
        var next = Next(judgement, said);
        void Say(string line)
        {
            note.Add("");
            note.Add(line);
        }
        void List(string key, List<(FindingRecord Record, Opinion Opinion)> items, bool numbered)
        {
            Say(Wording.Say(key));
            note.Add("");
            for (var i = 0; i < items.Count; i++)
            {
                var ((record, opinion), mark) = (items[i], numbered ? $"{i + 1}. " : "- ");
                void More(string line) => note.Add(new string(' ', mark.Length) + line);
                note.Add($"{mark}`{record.FindingInfo.Uid}` {Escape(record.FindingInfo.Title)}");
                if (numbered && opinion.Importance == Importance.LookFirst)
                {
                    More(Wording.Say("opinion.grade.first"));
                }

                if (numbered && WeDisagree((record, opinion)))
                {
                    More(
                        Wording.Say("opinion.grade.wait", ("severity", JudgePrompt.Severities[record.SeverityId - 1]))
                    );
                }

                More(
                    opinion.Reasons.Count == 0
                        ? Wording.Say("opinion.reasons.none")
                        : Wording.Say(
                            "opinion.reasons",
                            (
                                "reasons",
                                string.Join(
                                    "; ",
                                    opinion.Reasons.Select(r => Wording.Say("opinion.reason." + CheckupJson.WordOf(r)))
                                )
                            )
                        )
                );
                if (opinion.Note != "")
                {
                    More(Wording.Say("opinion.words", ("words", Escape(opinion.Note))));
                }
            }
        }

        if (next.Count > 0)
        {
            List("opinion.next", next, numbered: true);
            if (judgement.Chunks.Count(c => c.Next.Count > 0) is > 1 and var orders)
            {
                Say(Wording.Say("opinion.next.several", ("count", Number(orders))));
            }
        }
        else
        {
            Say(Wording.Say(said.Count == 0 ? "opinion.next.closed" : "opinion.next.none"));
        }

        var others = said.Except(next).ToList();
        var first = others.Where(s => s.Opinion.Importance == Importance.LookFirst).ToList();
        if (first.Count > 0)
        {
            Say(Wording.Say("opinion.first.more", ("ids", Ids([.. first.Select(s => s.Record)]))));
        }
        // What is settled stays settled: how many, and not which.
        if (
            open.Where(IsAnswered)
                .Select(r => r.FindingInfo.Uid)
                .Intersect(judgement.Opinions.Where(o => o.Importance == Importance.LookFirst).Select(o => o.Uid))
                .Count()
            is > 0
                and var answered
        )
        {
            Say(Wording.Say("opinion.first.answered", ("count", Number(answered))));
        }
        // Before the rest: it is the most serious, and somebody may stop reading early. In the order it has its line already.
        var higher = others.Where(WeDisagree).ToList();
        if (higher.Count > 0)
        {
            List("opinion.higher", [.. higher.Take(MaxRows)], numbered: false);
            if (higher.Count > MaxRows)
            {
                note.Add("- " + Wording.Say("since.more", ("count", Number(higher.Count - MaxRows))));
            }
        }
        var rest = next.Count == 0 ? said.Count : others.Except(first).Except(higher).Count();
        if (rest > 0)
        {
            Say(
                next.Count == 0 ? Wording.Say("opinion.rest.all", ("count", Number(rest)))
                : rest == 1 ? Wording.Say("opinion.rest.one")
                : Wording.Say("opinion.rest", ("count", Number(rest)))
            );
        }

        foreach (var not in judgement.Chunks.Where(c => !c.Judged).GroupBy(c => c.Why))
        {
            note.Add("");
            note.Add(
                Wording.Say(
                    "opinion.not_judged",
                    ("count", Number(not.Sum(c => c.Findings))),
                    ("why", Wording.Say("opinion.why." + not.Key))
                )
            );
        }
    }

    /// <summary>It would let this one wait, and we rate it high.</summary>
    private static bool WeDisagree((FindingRecord Record, Opinion Opinion) said) =>
        said.Opinion.Importance == Importance.CanWait && said.Record.SeverityId >= 4;

    internal static bool IsAnswered(FindingRecord r) => r.StatusId == FindingRecord.Answered;

    /// <summary>What it said about the open findings, in the order of the note.</summary>
    internal static List<(FindingRecord Record, Opinion Opinion)> Said(
        Judgement judgement,
        IEnumerable<FindingRecord> open
    )
    {
        var byId = judgement.Opinions.ToDictionary(o => o.Uid);
        return
        [
            .. Items(open.Where(r => !IsAnswered(r)))
                .SelectMany(i => i)
                .Where(r => byId.ContainsKey(r.FindingInfo.Uid))
                .Select(r => (r, byId[r.FindingInfo.Uid])),
        ];
    }

    /// <summary>
    /// What it would do next, in its own order. With more than one question there is an order for each: a higher grade goes
    /// first, and among the same the earlier question, which had the more severe findings.
    /// </summary>
    internal static List<(FindingRecord Record, Opinion Opinion)> Next(
        Judgement judgement,
        List<(FindingRecord Record, Opinion Opinion)> said
    )
    {
        var byId = said.ToDictionary(s => s.Record.FindingInfo.Uid);
        return
        [
            .. judgement
                .Chunks.SelectMany(c => c.Next)
                .Where(byId.ContainsKey)
                .Select(id => byId[id])
                .OrderBy(s => s.Opinion.Importance)
                .Take(JudgeAnswer.MostNext),
        ];
    }

    /// <summary>In a weekly note first on the line, so that a long sentence cannot push them off its end.</summary>
    internal static string Ids(List<FindingRecord> item) =>
        string.Join(", ", item.Take(MaxIds).Select(r => $"`{r.FindingInfo.Uid}`"))
        + (item.Count > MaxIds ? " " + Wording.Say("since.more", ("count", Number(item.Count - MaxIds))) : "");

    /// <summary>Why there is no opinion at all: what went wrong first.</summary>
    internal static string Why(Judgement judgement) => Wording.Say("opinion.why." + judgement.Chunks[0].Why);

    private static void Everything(Lines note, List<FindingRecord> open, Visit visit)
    {
        note.Section("section.all");
        note.Add(open.Count == 0 ? Nothing("all.none", visit) : Wording.Say("all.how"));
        var left = MaxListed;
        foreach (var kind in open.GroupBy(r => Ours(r).Kind).OrderBy(g => g.Key))
        {
            note.Add("");
            note.Add($"**{Wording.Say("kind." + CheckupJson.KindText(kind.Key))}: {kind.Count()}**");
            note.Add("");
            foreach (var r in kind.InOrder().Take(left))
            {
                note.Add($"- `{r.FindingInfo.Uid}` {Escape(r.FindingInfo.Title)}{Mark(r)}");
            }

            left = Math.Max(0, left - kind.Count());
        }
        if (open.Count > MaxListed)
        {
            note.Add("");
            note.Add(Wording.Say("all.more", ("count", Number(open.Count - MaxListed))));
        }
    }

    /// <summary>The owner's answer, at the end of the line of its finding.</summary>
    private static string Mark(FindingRecord r) =>
        Ours(r).Answer is not { } answer
            ? ""
            : $" ({Wording.Say(!answer.Holds ? "all.again" : answer.Value == ReplyValue.Intended ? "all.intended" : "all.wrong")})";

    internal static string Day(DateTimeOffset at) => at.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    internal static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);

    internal static string Clean(string name) => Escape(PlainText.Name(name));

    private static string Cell(string text) => text.Replace("|", "\\|");

    /// <summary>
    /// So that text from the server stays text: no markup, no HTML, no link. Letters, dots and dashes stay as they
    /// are, because people read the note as plain text too.
    /// </summary>
    internal static string Escape(string text)
    {
        var plain = PlainText.OneLine(text);
        var safe = new StringBuilder(plain.Length);
        for (var i = 0; i < plain.Length; i++)
        {
            var c = plain[i];
            switch (c)
            {
                case '<':
                    safe.Append("&lt;");
                    break;
                case '>':
                    safe.Append("&gt;");
                    break;
                case '&':
                    safe.Append("&amp;");
                    break;
                case '\\' or '`' or '*' or '[' or ']' or '~':
                    safe.Append('\\').Append(c);
                    break;
                case '(' when i > 0 && plain[i - 1] == ']':
                    safe.Append("\\(");
                    break;
                case '_'
                    when i == 0
                        || i == plain.Length - 1
                        || !char.IsLetterOrDigit(plain[i - 1])
                        || !char.IsLetterOrDigit(plain[i + 1]):
                    safe.Append("\\_");
                    break;
                case '/' when i > 1 && plain[i - 1] == ':' && i + 1 < plain.Length && plain[i + 1] == '/':
                    safe.Append("\\/"); // "http://" would become a link by itself
                    break;
                default:
                    safe.Append(c);
                    break;
            }
        }
        return safe.ToString();
    }

    internal sealed class Lines
    {
        private readonly StringBuilder _text = new();

        public void Add(string line)
        {
            // The last step for every line: nothing that looks like a secret goes out.
            var clean = Scrubber.Scrub(line).Text;
            _text.Append(clean.Length <= MaxLine ? clean : clean[..(MaxLine - 1)] + "…").Append('\n');
        }

        /// <summary>
        /// Sentences that nobody may miss a part of. What does not fit goes on in a new line, between two sentences where
        /// that is possible, and before a word that no sign of the layout can be taken for.
        /// </summary>
        public void Whole(string mark, IEnumerable<string> sentences)
        {
            var (line, indent) = (mark, new string(' ', mark.Length));
            foreach (var sentence in sentences.Select(s => Scrubber.Scrub(s.Trim()).Text).Where(s => s != ""))
            {
                var fits = line.Length + 1 + sentence.Length <= MaxLine;
                if (line.Trim() != "" && line != mark)
                {
                    if (fits)
                    {
                        line += " " + sentence;
                        continue;
                    }

                    Add(line);
                    line = indent;
                }

                line += sentence;
                while (line.Length > MaxLine)
                {
                    var at = MaxLine;
                    while (at > indent.Length && !(line[at - 1] == ' ' && char.IsLetter(line[at])))
                    {
                        at--;
                    }

                    if (at <= indent.Length)
                    {
                        break; // one word alone is that long
                    }

                    Add(line[..at].TrimEnd());
                    line = indent + line[at..];
                }
            }
            Add(line);
        }

        public void Section(string key)
        {
            Add("");
            Add("## " + Wording.Say(key));
            Add("");
        }

        public override string ToString() => _text.ToString();
    }
}
