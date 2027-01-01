using Checkup.Notes;

namespace Checkup.Plugins;

/// <summary>The way out that everybody has.</summary>
internal sealed class Terminal(TextWriter terminal) : IWayOut
{
    public async Task<Arrival> HandOverAsync(Handover it, CancellationToken ct)
    {
        try
        {
            await terminal.WriteAsync(it.Note);
            return Arrival.Yes();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) // the second is what a closed output gives
        {
            return Arrival.No(Wording.All["plugin.terminal.failed"]);
        }
    }
}
