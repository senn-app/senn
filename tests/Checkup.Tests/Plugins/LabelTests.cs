using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Checkup.Notes;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Rules;
using Checkup.Run;
using Checkup.Tests.Support;

namespace Checkup.Tests.Plugins;

/// <summary>A label says what a plugin is made of. These tests hold it against what is there.</summary>
public class LabelTests
{
    /// <summary>
    /// The plugins that may ask somebody outside, and whom. Written by hand on purpose: whoever adds one says it here too, and
    /// everybody who reads the change sees it.
    /// </summary>
    private static readonly Dictionary<string, string[]> MaySend = new() { ["hello"] = ["getsenn.dev"] };

    private static readonly string[] Types =
    [
        .. typeof(ProbeData).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(a => a.DerivedType.Name),
    ];
    private static readonly string[] Rows =
    [
        .. CommandTable.All.Keys.Select(k => k.Value),
        .. JudgeTable.All.Keys.Select(k => "judge." + k),
        .. ScanTable.All.Select(s => "scan." + s.Id),
    ];

    /// <summary>
    /// Everything that is wrong with these labels, one line each. Who adds a plugin reads here what is missing. The lists it
    /// names are the ones in "How to add one" in docs/plugins.md.
    /// </summary>
    internal static List<string> Problems(
        IReadOnlyList<Plugin> plugins,
        IReadOnlyList<string>? rows = null,
        CoreList? core = null,
        IReadOnlyDictionary<string, string[]>? may = null
    )
    {
        var wrong = new List<string>();
        core ??= CoreList.Ours;
        foreach (var p in plugins)
        {
            void Say(string what) => wrong.Add($"{p.Name}: {what}");
            var (label, says) = (p.Label, p.Label.Says);
            if (!Regex.IsMatch(p.Name, "^[a-z][a-z0-9]*(-[a-z0-9]+)*$"))
            {
                Say("the name is not in small letters");
            }

            foreach (var probe in says.Probes.Where(id => ProbeList.All.All(it => it.Id != id)))
            {
                Say($"probe {probe} is not in ProbeList");
            }

            foreach (
                var rule in says.Rules.Where(id =>
                    RuleTable.All.All(it => it.Id != id || it.Kind == Records.Kind.CouldNotSee)
                )
            )
            {
                Say($"rule {rule} is not in RuleTable, or not for a plugin");
            }

            foreach (var type in says.Data.Where(t => !Types.Contains(t.Name)))
            {
                Say($"type {type.Name} is not on ProbeData");
            }

            foreach (var file in says.Files.Where(f => !RecordStore.KnownNames.Contains(f)))
            {
                Say($"file {file} is not in RecordStore.KnownNames");
            }

            foreach (var row in label.Starts.SelectMany(s => s.Rows).Where(r => !(rows ?? Rows).Contains(r)))
            {
                Say($"command {row} is in no table");
            }

            foreach (var its in Named(p).Where(core.Has))
            {
                Say($"{its} is the core's own, see CoreList");
            }

            if (label.Starts.Any(s => s.Rows.Count == 0))
            {
                Say("a program has no command");
            }

            if (p.Kind == PluginKind.WayOut != p.WayOut is not null)
            {
                Say("a way out has a WayOut, and nothing else has one");
            }

            if (p.Kind == PluginKind.After != p.After is not null || p.After is not null && says.Files.Count != 1)
            {
                Say("what runs after a visit has an After and one file, and nothing else has one");
            }

            if (label.Sends == Place.Address != label.Hosts.Count > 0)
            {
                Say("who sends to an address names the hosts, and nobody else does");
            }

            if (
                !label
                    .Hosts.Order(StringComparer.Ordinal)
                    .SequenceEqual(((may ?? MaySend).GetValueOrDefault(p.Name) ?? []).Order(StringComparer.Ordinal))
            )
            {
                Say($"it may ask {string.Join(", ", label.Hosts)}, and MaySend in this file says something else");
            }

            foreach (
                var host in label.Hosts.Where(h => !Regex.IsMatch(h, @"^([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}$"))
            )
            {
                Say($"{host} is not a plain name of a host");
            }

            foreach (var host in label.Hosts.Where(h => p.Words(p.Key("sends"))?.Contains(h) != true))
            {
                Say($"the sentence {p.Key("sends")} does not name {host}");
            }

            if (p.OnUnlessOff && (p.AlwaysThere || label.Asks.Any(a => a.Kind != AskKind.Seconds)))
            {
                Say("what is on unless turned off can be turned off, and needs no file or folder named");
            }

            if (p.AlwaysThere && label.OffWhen.Count > 0)
            {
                Say("what is always there is never off");
            }

            if (label.Limit is { } limit && (limit <= TimeSpan.Zero || limit > TimeSpan.FromSeconds(60)))
            {
                Say("a limit is more than nothing and at most 60 seconds");
            }

            if (
                p.Kind == PluginKind.Look && (says.Probes.Count == 0 || says.Data.Count == 0)
                || p.Kind != PluginKind.Look && says.Probes.Count > 0
            )
            {
                Say("a look has a probe and its type, and nothing else has one");
            }

            foreach (
                var ask in label.Asks.Where(a =>
                    a.Kind == AskKind.Seconds && !(a.Least > 0 && a.Least <= a.Usual && a.Usual <= a.Most)
                )
            )
            {
                Say($"--{ask.Id} has no range with its usual number in it");
            }

            string[] words = [.. label.Options, .. label.Asks.Select(a => a.Id)];
            if (
                words.Append("data").Distinct().Count() != words.Length + 1
                || words.Any(w => !Regex.IsMatch(w, "^[a-z][a-z-]*$"))
            )
            {
                Say("two options have one name, or one is called data, or is not in small letters");
            }

            foreach (var ask in label.Asks.Where(a => a.Called is not null && a.Kind != AskKind.File))
            {
                Say($"--{ask.Id} has the name of a file, and it is none");
            }

            foreach (var id in label.Needs.Select(n => n.NamedBy).OfType<string>().Except(label.Asks.Select(a => a.Id)))
            {
                Say($"it needs something that --{id} names, and it does not ask for that");
            }

            string[] keys =
            [
                "what",
                .. label.Sends == Place.Nowhere ? Array.Empty<string>() : ["sends"],
                .. label.NotHeld is { } why ? [why] : Array.Empty<string>(),
                .. label.Needs.Select(n => "needs." + n.Key),
                .. label.Starts.Select(s => "starts." + s.Key),
                .. label.Options.Select(o => "options." + o),
                .. label.Asks.Select(a => "asks." + a.Id),
                .. label.OffWhen.Select(o => "off_when." + o.Key),
            ];
            foreach (var key in keys.Where(k => p.Words(p.Key(k)) is null or ""))
            {
                Say($"there is no sentence {p.Key(key)} in Wording.en.txt");
            }
        }
        IEnumerable<string> Twice(string what, Func<Plugin, IEnumerable<string>> of) =>
            plugins
                .SelectMany(p => of(p))
                .GroupBy(x => x)
                .Where(g => g.Count() > 1)
                .Select(g => $"{what} {g.Key} is claimed twice");
        return
        [
            .. wrong,
            .. Twice("name", p => [p.Name]),
            .. Twice("probe", p => p.Label.Says.Probes),
            .. Twice("rule", p => p.Label.Says.Rules),
            .. Twice("type", p => p.Label.Says.Data.Select(t => t.Name)),
            .. Twice("file", p => p.Label.Says.Files),
            .. Twice("command", p => p.Label.Starts.SelectMany(s => s.Rows)),
        ];
    }

    /// <summary>No visit asks for these unless their plugin is on.</summary>
    internal static IEnumerable<string> RowsOfPlugins =>
        PluginList.All.SelectMany(p => p.Label.Starts).SelectMany(s => s.Rows);

    private static IEnumerable<string> Named(Plugin p) =>
        [
            .. p.Label.Says.Probes.Select(x => "probe " + x),
            .. p.Label.Says.Rules.Select(x => "rule " + x),
            .. p.Label.Says.Data.Select(x => "type " + x.Name),
            .. p.Label.Says.Files.Select(x => "file " + x),
            .. p.Label.Starts.SelectMany(s => s.Rows).Select(x => "command " + x),
        ];

    private static readonly string[] There =
    [
        .. ProbeList.All.Select(p => "probe " + p.Id),
        .. RuleTable.All.Select(r => "rule " + r.Id),
        .. Types.Select(t => "type " + t),
        .. RecordStore.KnownNames.Select(f => "file " + f),
        .. Rows.Select(r => "command " + r),
    ];

    /// <summary>What is in our lists and belongs to nobody, and what CoreList still names and is gone.</summary>
    internal static List<string> Unclaimed(IEnumerable<string> there, IReadOnlyList<Plugin> plugins, CoreList core)
    {
        var (all, labels) = (there.ToList(), plugins.SelectMany(Named).ToHashSet());
        return
        [
            .. all.Where(x => !core.Has(x) && !labels.Contains(x))
                .Select(x =>
                    $"{x} is on no label, and not on the list of the core. A plugin has to name it on its label"
                ),
            .. core.All.Except(all).Select(x => $"{x} is on the list of the core, and not there any more"),
        ];
    }

    [Fact]
    public void NothingIsLeftOffALabelUnnoticed()
    {
        Assert.Empty(Unclaimed(There, PluginList.All, CoreList.Ours));
        foreach (
            var more in new[]
            {
                "probe made.up",
                "rule R-MADE-01",
                "type MadeUp",
                "file made-up.json",
                "command made.up",
                "command scan.made-up",
            }
        )
        {
            Assert.StartsWith(
                $"{more} is on no label",
                Assert.Single(Unclaimed([.. There, more], PluginList.All, CoreList.Ours))
            );
        }

        Assert.Contains(
            "not there any more",
            Assert.Single(Unclaimed(There.Where(x => x != "probe docker"), PluginList.All, CoreList.Ours))
        );
        // With its label the made-up look has all of its own, and nothing when the label leaves one out.
        Assert.Empty(Unclaimed(There, MadeUpPlugins.WithLook, CoreList.WithoutLook));
        Assert.StartsWith(
            "rule R-UPD-05 is on no label",
            Assert.Single(
                Unclaimed(
                    There,
                    [.. PluginList.All, With(l => l with { Says = l.Says with { Rules = MadeUpPlugins.Rules[..^1] } })],
                    CoreList.WithoutLook
                )
            )
        );
    }

    [Fact]
    public void ALabelCannotClaimWhatIsTheCores()
    {
        var wrong = Problems(
            [
                With(l =>
                    l with
                    {
                        Says = l.Says with
                        {
                            Probes = ["docker"],
                            Rules = ["R-REACH-02"],
                            Data = [typeof(DockerState)],
                            Files = ["records"],
                        },
                        Starts = [new("pro", "df.all", "judge.claude")],
                    }
                ),
            ],
            core: CoreList.WithoutLook
        );
        Assert.Equal(
            [
                "probe docker",
                "rule R-REACH-02",
                "type DockerState",
                "file records",
                "command df.all",
                "command judge.claude",
            ],
            wrong.Select(w => w.Split(": ")[1].Split(" is the core's own")[0])
        );
    }

    private static Plugin With(Func<Label, Label> change) =>
        MadeUpPlugins.Look with
        {
            Label = change(MadeUpPlugins.Look.Label),
        };

    [Fact]
    public void TheListHasTheTwoWaysOut()
    {
        Plugin[] always = [.. PluginList.All.Where(p => p.AlwaysThere)];
        Assert.Equal(["terminal", "file"], always.Select(p => p.Name));
        Assert.All(always, p => Assert.Equal(PluginKind.WayOut, p.Kind));
        Assert.All(always, p =>
            Assert.Equal(
                (0, 0, 0, 0),
                (p.Label.Needs.Count, p.Label.Starts.Count, p.Label.Options.Count, p.Label.Asks.Count)
            )
        );
        Assert.Equal([Place.Terminal, Place.File], always.Select(p => p.Label.Sends));
    }

    [Fact]
    public void EveryNameIsSmallLettersAndUnique()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.All(PluginList.All, p => Assert.Matches("^[a-z][a-z0-9-]*$", p.Name));
        Assert.Equal(PluginList.All.Count, PluginList.All.Select(p => p.Name).Distinct().Count());
        Assert.Single(Problems([MadeUpPlugins.Look with { Name = "Made-Up" }], core: CoreList.WithoutLook), p =>
            p.Contains("small letters")
        );
    }

    [Fact]
    public void EveryLabelMatchesTheTables()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.Empty(Problems(PluginList.All));
        Assert.Empty(Problems(MadeUpPlugins.WithLook, core: CoreList.WithoutLook));
        // And no sentence is left over from a plugin that is gone or was renamed.
        Assert.All(Wording.All.Keys.Where(k => k.StartsWith("plugin.") && k.Count(c => c == '.') > 1), k =>
            Assert.Contains(k.Split('.')[1], PluginList.All.Select(p => p.Name))
        );
    }

    [Fact]
    public void ALabelThatNamesWhatIsNotThereFails()
    {
        void Fails(string says, Func<Label, Label> change) =>
            Assert.Contains(Problems([With(change)], core: CoreList.WithoutLook), p => p.Contains(says));
        Fails("probe host.nothing is not in ProbeList", l =>
            l with
            {
                Says = l.Says with { Probes = ["host.nothing"] },
            }
        );
        Fails("rule R-NONE-01 is not in RuleTable", l => l with { Says = l.Says with { Rules = ["R-NONE-01"] } });
        Fails("rule R-BLIND-01 is not in RuleTable, or not for a plugin", l =>
            l with
            {
                Says = l.Says with { Rules = ["R-BLIND-01"] },
            }
        );
        Fails("type String is not on ProbeData", l => l with { Says = l.Says with { Data = [typeof(string)] } });
        Fails("file made-up.json is not in RecordStore.KnownNames", l =>
            l with
            {
                Says = l.Says with { Files = ["made-up.json"] },
            }
        );
        Fails("command scan.nothing is in no table", l => l with { Starts = [new("pro", "scan.nothing")] });
        Fails("there is no sentence plugin.made-up-look.options.twice", l => l with { Options = ["twice"] });
        Fails("there is no sentence plugin.made-up-look.starts.other", l =>
            l with
            {
                Starts = [new("other", "df.all")],
            }
        );
        Fails("--folder names, and it does not ask for that", l =>
            l with
            {
                Needs = [new("list", _ => true) { NamedBy = "folder" }],
            }
        );
        Fails("--lists has the name of a file, and it is none", l =>
            l with
            {
                Asks = [.. l.Asks.Select(a => a.Kind == AskKind.Folder ? a with { Called = "known.txt" } : a)],
            }
        );
        Fails("one is called data", l => l with { Options = ["deep", "deep"] });
        Fails("no range", l => l with { Asks = [new("wait", AskKind.Seconds)] });
        Fails("at most 60 seconds", l => l with { Limit = TimeSpan.FromMinutes(2) });
        Assert.Contains(
            "a way out has a WayOut",
            Assert.Single(
                Problems(
                    [MadeUpPlugins.Look with { WayOut = given => new Terminal(given.Terminal!) }],
                    core: CoreList.WithoutLook
                )
            )
        );
        Assert.Contains(
            "one file",
            Assert.Single(
                Problems(
                    [MadeUpPlugins.Look with { After = _ => Task.FromResult(Added.Nothing) }],
                    core: CoreList.WithoutLook
                )
            )
        );
        Fails("a look has a probe", l => l with { Says = new Says { Rules = l.Says.Rules } });
    }

    [Fact]
    public void NothingIsClaimedTwice()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.DoesNotContain(Problems(PluginList.All), p => p.Contains("twice"));
        var twice = Problems([MadeUpPlugins.Look, MadeUpPlugins.Look]);
        Assert.All(
            ["name made-up-look", "probe host.updates", "rule R-UPD-01", "type Updates", "command apt.upgradable"],
            w => Assert.Contains($"{w} is claimed twice", twice)
        );
    }

    private static IEnumerable<string> ScannersOfNobody(
        IReadOnlyList<ScanProgram> scanners,
        IReadOnlyList<Plugin> plugins
    ) =>
        scanners
            .Select(s => "scan." + s.Id)
            .Where(row => plugins.Count(p => p.Label.Starts.Any(s => s.Rows.Contains(row))) != 1);

    [Fact]
    public void EveryScanRowBelongsToOnePlugin()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.Empty(ScannersOfNobody(ScanTable.All, PluginList.All));
        Assert.Equal(["scan.holes"], ScannersOfNobody([MadeUpScanner.Row], MadeUpPlugins.WithLook));
        Assert.Empty(
            ScannersOfNobody([MadeUpScanner.Row], [With(l => l with { Starts = [new("pro", "scan.holes")] })])
        );
    }

    [Fact]
    public void OnlyThoseThatMaySendToAnAddress()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.Equal(
            MaySend.Keys.Order(StringComparer.Ordinal),
            PluginList
                .All.Where(p => p.Label.Sends == Place.Address || p.Label.Hosts.Count > 0)
                .Select(p => p.Name)
                .Order(StringComparer.Ordinal)
        );
        Assert.Contains("MaySend in this file says something else", Assert.Single(Problems([MadeUpPlugins.Asks])));

        var may = new Dictionary<string, string[]> { [MadeUpPlugins.Asks.Name] = ["asked.example.org"] };
        Assert.Empty(Problems([MadeUpPlugins.Asks], may: may));
        Plugin Hosts(params string[] hosts) =>
            MadeUpPlugins.Asks with
            {
                Label = MadeUpPlugins.Asks.Label with { Hosts = hosts },
            };
        Assert.Contains(Problems([Hosts("asked.example.org", "other.example.org")], may: may), p =>
            p.Contains("says something else")
        );
        Assert.Contains(Problems([Hosts("other.example.org")], may: may), p =>
            p.Contains("does not name other.example.org")
        );
        Assert.Contains(Problems([Hosts()], may: may), p => p.Contains("names the hosts"));
        Assert.Contains(
            Problems(
                [MadeUpPlugins.Asks with { Label = MadeUpPlugins.Asks.Label with { Sends = Place.Nowhere } }],
                may: may
            ),
            p => p.Contains("nobody else does")
        );
        foreach (
            var host in new[]
            {
                "Asked.example.org",
                "asked.example.org:8443",
                "https://asked.example.org",
                "*.example.org",
                "203.0.113.5",
                "localhost",
                "asked.example.org/x",
                "asked.example.org.",
            }
        )
        {
            Assert.Contains(Problems([Hosts(host)], may: may), p => p.Contains("is not a plain name of a host"));
        }
    }

    [Fact]
    public void OnlyTheHelloIsOnUnlessTurnedOff()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.Equal("hello", Assert.Single(PluginList.All, p => p.OnUnlessOff).Name);
        Assert.Empty(Problems([.. PluginList.All, MadeUpPlugins.ByItself], core: CoreList.WithoutLook));
        Assert.Contains(Problems([MadeUpPlugins.Look with { OnUnlessOff = true }], core: CoreList.WithoutLook), p =>
            p.Contains("needs no file or folder named")
        );
        Assert.Contains(Problems([MadeUpPlugins.ByItself with { AlwaysThere = true }], core: CoreList.WithoutLook), p =>
            p.Contains("can be turned off")
        );
        var quiet = MadeUpPlugins.ByItself.Label with { OffWhen = [new("quiet", _ => true), new("nobody", _ => true)] };
        Assert.Contains(
            "there is no sentence plugin.made-up-look.off_when.nobody",
            Assert.Single(Problems([MadeUpPlugins.ByItself with { Label = quiet }], core: CoreList.WithoutLook))
        );
        Assert.Contains(
            Problems([MadeUpPlugins.ByItself with { Label = quiet, AlwaysThere = true }], core: CoreList.WithoutLook),
            p => p.Contains("never off")
        );
    }

    [Fact]
    public void EveryBuiltInPluginIsHeld()
    {
        Assert.NotEmpty(PluginList.All);
        Assert.All(PluginList.All, p => Assert.Null(p.Label.NotHeld));
    }
}
