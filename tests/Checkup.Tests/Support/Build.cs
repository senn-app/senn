using Checkup.Probes;
using Checkup.Reach;
using Checkup.Records;

namespace Checkup.Tests.Support;

/// <summary>Small builders for made-up observations and records.</summary>
internal static partial class Build
{
    public static readonly DateTimeOffset Now = FixedClock.Now;
    public static readonly DateTimeOffset Earlier = Now.AddDays(-7);

    public static FindingRecord Record(
        string rule,
        string subject,
        string probe,
        DateTimeOffset? at = null,
        string title = "Something was found"
    ) =>
        new(
            2004,
            2,
            1,
            200401,
            (at ?? Now).ToUnixTimeMilliseconds(),
            3,
            1,
            null,
            Metadata.Ours,
            new FindingInfo(
                RecordId.For(rule, subject),
                title,
                "What it means.",
                ["too_much_reachable"],
                (at ?? Now).ToUnixTimeMilliseconds(),
                (at ?? Now).ToUnixTimeMilliseconds(),
                new Analytic(rule, 1)
            ),
            [new Resource("listener", subject, subject, null)],
            new Remediation("Let the program listen on this server only."),
            new Unmapped(
                new Ours(
                    Brand.RecordFormat,
                    Kind.TooMuchReachable,
                    new Proposal("bind_to_loopback", subject, "Only programs on this server can reach it."),
                    new Undo("yes", "Put the old address back."),
                    new Decision("you", true),
                    [Evidence.Of(probe, Sight.Seen, at ?? Now, ("address", "0.0.0.0"))]
                )
            )
        );

    public static Visit Visit(string id, params FindingRecord[] records) =>
        new(
            id,
            "testhost",
            Now,
            true,
            [new Observation("host.listeners", Sight.Seen, null, null, Now, new Listeners([], true))],
            records,
            [],
            new ReachMap([], [], []),
            "# note\n",
            "{}\n"u8.ToArray()
        );
}
