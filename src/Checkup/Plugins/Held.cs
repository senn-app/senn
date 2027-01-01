using System.Collections.Concurrent;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Redact;

namespace Checkup.Plugins;

/// <summary>Who asks the runner for a program. The core makes it from a label.</summary>
internal sealed record Asker(string Name, IReadOnlyList<string> Rows)
{
    private static readonly AsyncLocal<Asker?> Now = new();

    /// <summary>The plugin whose code is running, also in what it started beside itself. null: the core.</summary>
    public static Asker? Current => Now.Value;

    /// <summary>Runs code of the plugin. Meanwhile only the runner that the core gave to it starts anything, see Runner.</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> its)
    {
        Now.Value = this; // gone again when this method returns
        return await its();
    }

    /// <summary>The same for a small function of its label.</summary>
    public T Run<T>(Func<T> its)
    {
        var before = Now.Value;
        Now.Value = this;
        try
        {
            return its();
        }
        finally
        {
            Now.Value = before;
        }
    }

    /// <summary>What it asked for that is not on its label.</summary>
    public ConcurrentQueue<string> Refused { get; } = new();

    /// <summary>Whom it may ask outside.</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];

    public static Asker Of(Plugin plugin) =>
        new(plugin.Name, [.. plugin.Label.Starts.SelectMany(s => s.Rows)]) { Hosts = plugin.Label.Hosts };

    /// <summary>Whether it may ask there. If not, it is remembered like a command that is not on its label.</summary>
    public bool MayAsk(Uri to)
    {
        if (to is { Scheme: "https", IsDefaultPort: true, UserInfo: "" } && Hosts.Contains(to.Host))
        {
            return true;
        }

        Refused.Enqueue("a request to " + PlainText.Name(to.Host == "" ? "nobody" : to.Host));
        return false;
    }

    /// <summary>It made a runner of its own. What that calls a command is not what stands in our tables.</summary>
    public void RefuseOwn(string row) => Refused.Enqueue(Rows.Contains(row) ? "a command of its own" : row);

    /// <summary>Whether it may. If not, it is remembered, and the visit says so.</summary>
    public bool May(string row)
    {
        if (Rows.Contains(row))
        {
            return true;
        }

        Refused.Enqueue(row);
        return false;
    }
}

/// <summary>What a plugin's probe says, held against its label.</summary>
internal static class Held
{
    /// <summary>
    /// Leaves out what is not on the label, and says that something was left out. A plugin speaks for its own probe and
    /// its own rules only, so it can neither hide what others see nor keep their findings open.
    /// </summary>
    /// <param name="said">null: it gave nothing back.</param>
    public static Observation Take(Observation? said, string probe, Plugin plugin, Asker asker, DateTimeOffset now)
    {
        var (says, name) = (plugin.Label.Says, ("name", plugin.Name));
        var fault = Wording.Say("plugin.fault");
        if (
            said is null
            || said.Probe != probe
            || said.Sight == Sight.Off
            || said.Data is { } data && !says.Data.Contains(data.GetType())
        )
        {
            return new Observation(probe, Sight.Failed, Wording.Say("plugin.other_words", name), fault, now, null);
        }

        // A gap that names no rule keeps nothing open.
        // All lists are new: it may still hold the old ones.
        var gaps = said
            .Gaps.Select(g =>
                g with
                {
                    Rules = [.. g.Rules.Where(says.Rules.Contains)],
                    Subjects = g.Subjects is null ? null : [.. g.Subjects],
                    Except = [.. g.Except],
                }
            )
            .Where((g, i) => g.Rules.Count > 0 || said.Gaps[i].Rules.Count == 0)
            .ToList();
        var left = new List<Gap>();
        if (gaps.Sum(g => g.Rules.Count) < said.Gaps.Sum(g => g.Rules.Count))
        {
            left.Add(
                new Gap(Wording.Say("plugin.some_words", name), Wording.Say("plugin.left_out")) { Unlock = fault }
            );
        }

        if (Asked(asker) is { } asked)
        {
            left.Add(asked);
        }

        if (left.Count == 0)
        {
            return said with { Gaps = gaps };
        }
        // Nobody reads the gaps of something that is not there. So then it counts as not seen.
        return said with
        {
            Gaps = [.. gaps, .. left],
            Sight = said.Sight == Sight.NotPresent ? Sight.Failed : said.Sight,
        };
    }

    /// <summary>What it asked for and did not get. null: nothing.</summary>
    internal static Gap? Asked(Asker asker) =>
        asker.Refused.IsEmpty
            ? null
            : new Gap(
                Wording.Say(
                    "plugin.asked",
                    ("name", asker.Name),
                    ("rows", string.Join(", ", asker.Refused.Distinct().Order(StringComparer.Ordinal)))
                ),
                Wording.Say("plugin.not_started")
            )
            {
                Unlock = Wording.Say("plugin.fault"),
            };
}
