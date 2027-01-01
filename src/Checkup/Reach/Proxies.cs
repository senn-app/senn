using Checkup.Probes;

namespace Checkup.Reach;

/// <summary>
/// Web servers and other programs that pass on what comes from outside, and whose own files we do not read. nginx is one of
/// them when it runs in a container, or when its files are not where we look.
/// </summary>
internal static class Proxies
{
    public const string Nginx = "nginx";

    /// <summary>The name in a sentence, and the names it has as a program, as a service and as an image.</summary>
    private static readonly (string Name, string[] Programs)[] Known =
    [
        ("Caddy", ["caddy"]),
        ("Apache", ["apache2", "httpd", "apache"]),
        ("HAProxy", ["haproxy"]),
        ("Traefik", ["traefik", "mirrored-library-traefik"]), // the second is how k3s names its image
        ("Envoy", ["envoy"]),
        ("lighttpd", ["lighttpd"]),
        (Nginx, ["nginx", "nginx-unprivileged", "nginx-proxy", "nginx-proxy-manager", "swag"]),
        ("OpenResty", ["openresty"]),
        ("Angie", ["angie"]),
        ("LiteSpeed", ["litespeed", "openlitespeed", "lshttpd", "lsws"]),
        ("Varnish", ["varnishd", "varnish"]),
        ("Squid", ["squid"]),
        ("Kong", ["kong"]),
        ("H2O", ["h2o"]),
        ("Pound", ["pound"]),
        ("Hitch", ["hitch"]),
        ("stunnel", ["stunnel", "stunnel4"]),
        ("socat", ["socat"]),
        ("rinetd", ["rinetd"]),
    ];

    public static IEnumerable<string> InOrder(IReadOnlySet<string> names) =>
        Known.Select(k => k.Name).Where(names.Contains);

    /// <summary>It opens the ports of a service on the server, in k3s.</summary>
    public static bool IsServiceLb(string image) => Tunnels.ImageName(image) == "klipper-lb";

    /// <summary>One that we know, and that is surely not the nginx whose files we read. Two are made from nginx.</summary>
    public static bool IsAnother(string? name) => name is not (null or Nginx or "OpenResty" or "Angie");

    /// <summary>The whole name counts, as for a tunnel.</summary>
    public static string? OfProgram(string name) => Known.FirstOrDefault(k => k.Programs.Contains(name)).Name;

    public static string? OfService(string unit) => Tunnels.ServiceName(unit) is { } name ? OfProgram(name) : null;

    public static string? OfImage(string image) => OfProgram(Tunnels.ImageName(image));
}
