using Checkup.Notes;
using Checkup.Records;
using Checkup.Redact;

namespace Checkup.Plugins;

/// <summary>What --out names. A pipe and the output that we have work too: see NamedFile.</summary>
internal sealed class ToFile(string file) : IWayOut
{
    private const string No = "plugin.file.no.";

    public Task<Arrival> HandOverAsync(Handover it, CancellationToken ct)
    {
        try
        {
            var onlyRoots = NamedFile.Write(file, it.Note, ct);
            return Task.FromResult(Arrival.Yes(Wording.All["plugin.file.arrived" + (onlyRoots ? ".roots" : "")]));
        }
        catch (NotWrittenException e)
        {
            return Task.FromResult(
                Arrival.No(Wording.All[No + e.Why]) with
                {
                    Way = Wording.All.GetValueOrDefault(No + e.Why + ".way"),
                    // Somebody else may have chosen a name on the way, with signs in it that nobody sees.
                    Names = [.. e.Slots.Select(s => (s.Slot, PlainText.OneLine(s.Value)))],
                }
            );
        }
    }
}
