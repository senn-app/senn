using System.Globalization;

namespace Checkup.Probes;

/// <summary>Whether a program on this server can hide from us. Being root is not enough: a container has a root too.</summary>
internal static class Sees
{
    // Linux gives the first namespaces of a machine these numbers. Every later one gets another.
    private const string ServersProcesses = "pid:[4026531836]",
        ServersUsers = "user:[4026531837]";

    // The numbers of capabilities, from linux/capability.h.
    private const int ReadEveryFile = 1, // CAP_DAC_OVERRIDE
        ListEveryFolder = 2, // CAP_DAC_READ_SEARCH
        LookIntoPrograms = 19; // CAP_SYS_PTRACE

    /// <summary>
    /// We are among the processes of the server itself, with the rights by which ss finds the program behind a port. A
    /// guard such as AppArmor can still forbid it, so we also try it on the first process.
    /// </summary>
    public static bool EveryProgram(string root) =>
        LinkOf(root, "proc/self/ns/pid") == ServersProcesses
        && NumbersOfAccounts(root)
        && RightsOf(root) is var rights
        && Has(rights, LookIntoPrograms)
        && (Has(rights, ReadEveryFile) || Has(rights, ListEveryFolder))
        && LinkOf(root, "proc/1/ns/pid") == ServersProcesses;

    /// <summary>
    /// The numbers of accounts that we read are those of the server. A container can have numbers of its own: there the
    /// same account has another one, and all that it does not know have one together.
    /// </summary>
    public static bool NumbersOfAccounts(string root) => LinkOf(root, "proc/self/ns/user") == ServersUsers;

    /// <summary>
    /// What the accounts of the server are called. A container on its network can have a list of its own, in which the same
    /// number is somebody else, so we take the list that the first process sees. Who may not look there and is among the
    /// processes of the server takes the usual one. It answers null when nobody here has this number. null in its place: we
    /// cannot tell whose list we read, or could read no line of it.
    /// </summary>
    public static Func<uint, string?>? NamesOfAccounts(string root)
    {
        if (LinkOf(root, "proc/self/ns/pid") != ServersProcesses || !NumbersOfAccounts(root))
        {
            return null;
        }

        // Whoever needs to know who is in which group says so when the list cannot be read. Here the number is left then.
        var first = Path.Combine(root, "proc/1/root");
        var all = Accounts.Read(File.Exists(Path.Combine(first, "etc/passwd")) ? first : root, []);
        return !all.KnowsUsers ? null : uid => all.User(uid) is var name && name != $"{uid}" ? name : null;
    }

    private static bool Has(ulong rights, int right) => (rights >> right & 1) == 1;

    private static ulong RightsOf(string root)
    {
        const string name = "CapEff:";
        try
        {
            var line = File.ReadLines(Path.Combine(root, "proc/self/status"))
                .FirstOrDefault(l => l.StartsWith(name, StringComparison.Ordinal));
            return ulong.TryParse(
                line?[name.Length..].Trim(),
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out var rights
            )
                ? rights
                : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string? LinkOf(string root, string path)
    {
        try
        {
            return new FileInfo(Path.Combine(root, path)).LinkTarget;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
