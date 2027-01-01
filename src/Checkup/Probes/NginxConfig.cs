using System.Text;
using System.Text.RegularExpressions;
using Checkup.Reach;

namespace Checkup.Probes;

/// <summary>
/// Reads the web server's own files. Not "nginx -T": that needs root and prints whatever secrets the files hold.
/// Only the directives named here are kept; everything else is read over.
/// </summary>
internal sealed partial class NginxConfig
{
    private const int MaxDepth = 8;
    private const int MaxFiles = 2000;
    private const long MaxBytes = 32 << 20; // of all files together: a file can include itself

    /// <summary>
    /// Servers, names, listen lines and targets of all files together. In 32 MB there is room for millions of each. The same
    /// again for what is made of them: a few thousand names and targets in one block are already millions of lines on the map.
    /// </summary>
    private const int MaxKept = 100_000;
    private const int MaxLinks = 40; // as many as the system follows

    /// <summary>Blocks inside each other in one file. nginx itself needs five or so, and each one takes room on our stack.</summary>
    private const int MaxBlocks = 100;

    private readonly string _root;
    private readonly Dictionary<string, List<string>> _pools = [];
    private readonly List<(Block Block, string File)> _servers = [];
    private readonly HashSet<string> _unreadable = [];
    private readonly HashSet<string> _likeSecrets = [];
    private readonly CancellationToken _stop;
    private int _files;
    private long _bytes;
    private int _kept;
    private int _made;

    public string WorkerUser { get; private set; } = "";

    /// <summary>What we did not read, for whatever reason.</summary>
    public IReadOnlyList<string> Unreadable => [.. _unreadable.Order(StringComparer.Ordinal)];

    /// <summary>How many of those we left shut because of their names. Root could read them, and still we do not.</summary>
    public int LikeSecrets => _likeSecrets.Count;

    public IReadOnlyList<Site> Sites { get; private set; } = [];

    /// <summary>How many targets are no plain host and port: made of variables, or written in a way we do not know.</summary>
    public int UnknownTargets { get; private set; }

    private sealed class Block
    {
        public List<string> Names { get; } = [];
        public List<string> Listen { get; } = [];
        public List<string> Targets { get; } = [];
    }

    private NginxConfig(string root, CancellationToken stop) => (_root, _stop) = (root, stop);

    public static NginxConfig Read(string root, CancellationToken stop)
    {
        var config = new NginxConfig(root, stop);
        if (Path.Exists(config.OnDisk("/etc/nginx/nginx.conf")))
        {
            config.ReadFile("/etc/nginx/nginx.conf", null, null, 0);
        }
        else if (Directory.Exists(config.OnDisk("/etc/nginx")))
        {
            config._unreadable.Add("/etc/nginx/nginx.conf");
        }
        // Only now, because a pool may be written after the site that uses it.
        var (sites, lines) = (new List<Site>(), new SiteLines());
        foreach (var (block, file) in config._servers)
        {
            var site = new Site(
                block.Names,
                block.Listen,
                [.. block.Targets.SelectMany(t => config.Resolve(t, file)).Distinct()],
                block.Listen.Any(l => l.EndsWith(" ssl")),
                file
            );
            if (config.Fits(ref config._made, lines.Of(site), file))
            {
                lines.Take(site);
                sites.Add(site);
            }
        }

        config.Sites = sites;
        return config;
    }

    /// <summary>For one thing more.</summary>
    private bool HasRoom(string file) => Fits(ref _kept, 1, file);

    /// <summary>When there is no room for so many more, none of them counts, and the file counts as not read.</summary>
    private bool Fits(ref int count, long more, string file)
    {
        if (more > MaxKept - count)
        {
            _unreadable.Add(file);
            return false;
        }

        count += (int)more;
        return true;
    }

    private string OnDisk(string path) => Path.Combine(_root, path.TrimStart('/'));

    private void ReadFile(string path, Block? server, string? pool, int depth)
    {
        _stop.ThrowIfCancellationRequested();
        string text;
        try
        {
            if (depth > MaxDepth || ++_files > MaxFiles)
            {
                throw new IOException("files that include each other");
            }

            if (path.Contains('\0'))
            {
                throw new IOException("no file has such a name");
            }

            if (NamesOf(OnDisk(path)).Any(SecretWalk.LooksLikeSecret))
            {
                _likeSecrets.Add(path);
                throw new IOException("a file that looks like a secret");
            }

            text = RegularFile.ReadText(OnDisk(path), Math.Min(RegularFile.Usual, MaxBytes - _bytes));
            _bytes += Encoding.UTF8.GetByteCount(text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unreadable.Add(path);
            return;
        }
        using var words = Words(text).GetEnumerator();
        ReadBlock(words, path, server, pool, depth, 0);
    }

    /// <summary>The name of a file, and where that is a link, each name on the way to what it leads to.</summary>
    private static IEnumerable<string> NamesOf(string path)
    {
        // A link puts its target in front of what is left to go, as the system does it. So "../" leads where it really leads.
        var (at, left, links) = ("/", new Stack<string>(), 0);
        void Go(string there)
        {
            foreach (var part in there.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                left.Push(part);
            }
        }
        Go(Path.GetFullPath(path));
        while (left.TryPop(out var part))
        {
            if (part is "." or "..")
            {
                at = part == "." ? at : Path.GetDirectoryName(at) ?? "/";
                continue;
            }

            if (left.Count == 0)
            {
                yield return part;
            }

            var next = Path.Combine(at, part);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                at = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                yield break; // the system does not open it either
            }

            at = target.StartsWith('/') ? "/" : at;
            Go(target);
        }
    }

    /// <summary>Reads directives until the block or the file ends. What came before too many blocks still counts.</summary>
    private void ReadBlock(IEnumerator<string> words, string file, Block? server, string? pool, int depth, int blocks)
    {
        if (blocks > MaxBlocks)
        {
            _unreadable.Add(file);
            while (words.MoveNext())
            {
                // To the end, so that the blocks around this one end too.
            }

            return;
        }

        var line = new List<string>();
        while (words.MoveNext())
        {
            switch (words.Current)
            {
                case ";":
                    Directive(line, file, server, pool, depth);
                    line.Clear();
                    break;
                case "{":
                    var inner = server;
                    if (line is ["server"])
                    {
                        inner = new Block();
                        if (HasRoom(file))
                        {
                            _servers.Add((inner, file));
                        }
                    }

                    ReadBlock(words, file, inner, line is ["upstream", var name] ? name : pool, depth, blocks + 1);
                    line.Clear();
                    break;
                case "}":
                    return;
                default:
                    line.Add(words.Current);
                    break;
            }
        }
    }

    private void Directive(List<string> line, string file, Block? server, string? pool, int depth)
    {
        switch (line)
        {
            case ["user", var name, ..]:
                WorkerUser = name;
                break;
            case ["include", var pattern]:
                foreach (var path in Expand(pattern))
                {
                    ReadFile(path, server, pool, depth + 1);
                }

                break;
            case ["server", var address, ..] when pool is not null && HasRoom(file):
                if (!_pools.TryGetValue(pool, out var members))
                {
                    _pools[pool] = members = [];
                }

                members.Add(address);
                break;
            case ["server_name", ..]:
                server?.Names.AddRange(line.Skip(1).TakeWhile(_ => HasRoom(file)));
                break;
            case ["listen", var address, .. var options] when server is not null && HasRoom(file):
                server.Listen.Add(
                    options.Contains("udp") ? address + " udp"
                    : options.Contains("ssl") || options.Contains("quic") ? address + " ssl"
                    : address
                );
                break;
            case [
                "proxy_pass"
                or "fastcgi_pass"
                or "grpc_pass"
                or "uwsgi_pass"
                or "scgi_pass"
                or "memcached_pass"
                or "tunnel_pass"
                // In a stream block. No other block that we read has a line with this word.
                or "pass",
                var target,
            ] when server is not null && HasRoom(file):
                server.Targets.Add(target);
                break;
            case ["tunnel_pass"] when server is not null && HasRoom(file):
                server.Targets.Add("$host:$request_port"); // whoever asks says where to
                break;
        }
    }

    private IEnumerable<string> Expand(string pattern)
    {
        var path = pattern.StartsWith('/') ? pattern : "/etc/nginx/" + pattern;
        if (path.Contains('\0') || !path.Contains('*') && !path.Contains('?'))
        {
            return [path];
        }

        var folder = Path.GetDirectoryName(path)!;
        if (folder.Contains('*') || folder.Contains('?'))
        {
            _unreadable.Add(path); // we only know patterns for the file itself
            return [];
        }
        try
        {
            return Directory.Exists(OnDisk(folder))
                ?
                [
                    .. Directory
                        .EnumerateFiles(OnDisk(folder), Path.GetFileName(path))
                        .Select(f => $"{folder}/{Path.GetFileName(f)}")
                        .Order(StringComparer.Ordinal),
                ]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unreadable.Add(folder);
            return [];
        }
    }

    /// <summary>
    /// A target as host:port. What comes with it (scheme, sign-in, path, query) can hold a secret, so only a plain host
    /// with a plain port is kept. Everything else is counted and dropped.
    /// </summary>
    private IEnumerable<string> Resolve(string target, string file)
    {
        var defaultPort = target.StartsWith("https://") || target.StartsWith("grpcs://") ? 443 : 80;
        var rest = target.IndexOf("://", StringComparison.Ordinal) is var at and >= 0 ? target[(at + 3)..] : target;
        if (!rest.StartsWith("unix:"))
        {
            var end = rest.IndexOfAny(['/', '?', '#']);
            // An "@" after the end may belong to a sign-in with one of these signs in it. Then the start is a part of it.
            if (end >= 0 && rest.IndexOf('@', end) >= 0)
            {
                return Unknown();
            }

            rest = end < 0 ? rest : rest[..end];
            rest = rest[(rest.LastIndexOf('@') + 1)..];
        }
        if (_pools.TryGetValue(rest, out var members))
        {
            // Each target can name the same large pool again.
            return members.TakeWhile(_ => Fits(ref _made, 1, file)).SelectMany(m => Plain(m, 80));
        }

        return Plain(rest, defaultPort);
    }

    private IEnumerable<string> Plain(string address, int port)
    {
        if (SocketFile().Match(address) is { Success: true } socket)
        {
            return ["unix:" + socket.Groups[1].Value];
        }

        return HostAndPort().Match(address) is not { Success: true } m
            ? Unknown()
            : [m.Groups["port"].Success ? address : $"{address}:{port}"];
    }

    private string[] Unknown()
    {
        UnknownTargets++;
        return [];
    }

    [GeneratedRegex(
        @"^(?:[A-Za-z0-9_](?:[A-Za-z0-9_.-]{0,253}[A-Za-z0-9_])?|\[[0-9A-Fa-f:.]{2,45}\])(?::(?<port>[0-9]{1,5}))?$",
        RegexOptions.CultureInvariant,
        250
    )]
    private static partial Regex HostAndPort();

    // unix:/run/app.sock, or unix:/run/app.sock:/path after a scheme
    [GeneratedRegex(@"^unix:(/[A-Za-z0-9_./@+-]+)(?::.*)?$", RegexOptions.CultureInvariant, 250)]
    private static partial Regex SocketFile();

    /// <summary>Words, and the three signs ; { } on their own. Quotes and comments as nginx reads them.</summary>
    private static IEnumerable<string> Words(string text)
    {
        var word = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'' && word.Length == 0)
            {
                for (i++; i < text.Length && text[i] != c; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        i++;
                    }

                    word.Append(text[i]);
                }
                quoted = true;
            }
            else if (c == '$' && i + 1 < text.Length && text[i + 1] == '{')
            {
                while (i < text.Length && text[i] != '}')
                {
                    word.Append(text[i++]);
                }

                word.Append('}');
            }
            else if (char.IsWhiteSpace(c) || c is ';' or '{' or '}' || (c == '#' && word.Length == 0))
            {
                if (word.Length > 0 || quoted)
                {
                    yield return Sign(word.ToString(), quoted);
                }

                word.Clear();
                quoted = false;
                if (c == '#')
                {
                    while (i + 1 < text.Length && text[i + 1] != '\n')
                    {
                        i++;
                    }
                }
                else if (!char.IsWhiteSpace(c))
                {
                    yield return c.ToString();
                }
            }
            else if (c == '\\' && i + 1 < text.Length)
            {
                word.Append(c).Append(text[++i]);
            }
            else
            {
                word.Append(c);
            }
        }
        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    /// <summary>A quoted "{" is text, not the start of a block.</summary>
    private static string Sign(string word, bool quoted) => quoted && word is ";" or "{" or "}" ? $"\"{word}\"" : word;
}
