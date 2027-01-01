namespace Checkup.Reach;

/// <summary>What an earlier visit saw of ports and sites. The files are read only when somebody asks, because mostly the last visit is enough.</summary>
/// <param name="map">null when nobody can read it.</param>
internal sealed class EarlierVisit(Func<ReachMap?> map, Func<ReachMap, Hidden> hidden)
{
    private readonly Lazy<ReachMap?> _map = new(map);
    private Hidden? _hidden;

    public ReachMap? Map => _map.Value;

    /// <summary>Only of a visit with a map.</summary>
    public Hidden Hidden => _hidden ??= hidden(Map!);
}
