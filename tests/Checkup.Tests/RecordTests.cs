using System.Text.Json;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class RecordTests
{
    [Fact]
    public void IdIsStable()
    {
        var id = RecordId.For("R-REACH-01", "tcp/0.0.0.0/5432");
        Assert.Equal(id, RecordId.For("R-REACH-01", "tcp/0.0.0.0/5432"));
        Assert.NotEqual(id, RecordId.For("R-REACH-01", "tcp/0.0.0.0/5433"));
        Assert.NotEqual(RecordId.For("R-1", "2x"), RecordId.For("R-12", "x"));
        Assert.Matches("^[0-9a-f]{16}$", id);
    }

    [Fact]
    public void ExampleValidatesAgainstSchema() => Schema.AssertValid(Fixture.Text("record/example.json"));

    [Fact]
    public void SchemaRefusesWhatIsNotInTheFormat() =>
        Assert.NotNull(
            Schema.Check(
                Fixture.Text("record/example.json").Replace("\"severity_id\"", "\"secret_value\": 1, \"severity_id\"")
            )
        );

    [Fact]
    public void RoundTripValidates()
    {
        var record = Build.Record("R-REACH-01", "tcp/0.0.0.0/5432", "host.listeners");
        Schema.AssertValid(record);
        Schema.AssertValid(record with { StatusDetail = "not checked this time: x", Remediation = null });
        var ours = record.Unmapped.Ours with { Proposal = null };
        Schema.AssertValid(record with { Unmapped = new Unmapped(ours) });
        Assert.DoesNotContain("answer", Schema.Json(record)); // a record without one looks as it did before there were answers
    }

    [Fact]
    public void JsonUsesOcsfNames()
    {
        using var doc = JsonDocument.Parse(Schema.Json(Build.Record("R-REACH-01", "x", "host.listeners")));
        Assert.Equal(2004, doc.RootElement.GetProperty("class_uid").GetInt32());
        Assert.Equal(
            JsonValueKind.Number,
            doc.RootElement.GetProperty("finding_info").GetProperty("first_seen_time").ValueKind
        );
        Assert.Equal(
            "too_much_reachable",
            doc.RootElement.GetProperty("unmapped").GetProperty("senn").GetProperty("kind").GetString()
        );
    }

    [Fact]
    public void EvidenceIsScrubbedAndShort()
    {
        var e = Evidence.Of(
            "docker",
            Sight.Seen,
            Build.Now,
            ("a", "password=" + Canary.Values[0]),
            ("b", new string('x', 500))
        );
        Canary.AssertNone(e.Facts["a"]);
        Assert.Equal(200, e.Facts["b"].Length);
    }
}
