using System.Diagnostics;

namespace Checkup.Tests.Support;

/// <summary>A small shell script that stands in for a model's own tool. It lies where only root and we can change it.</summary>
internal sealed class FakeProgram : IDisposable
{
    /// <summary>What the real tool says first, when it has what we allow.</summary>
    public const string RightStart =
        """{"type":"system","subtype":"init","tools":["StructuredOutput"],"mcp_servers":[]}""";

    private readonly TempTree _tree = TempTree.OnlyOurs();
    public string Path { get; }

    /// <summary>What the script writes down beside itself.</summary>
    public string Beside(string name) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, name);

    /// <param name="body">Shell. $HERE is the folder of the script.</param>
    /// <param name="marked">
    /// Senn gives a program no more than it needs, so the mark of the test run does not get here by itself: the script starts
    /// itself once more with it.
    /// </param>
    public FakeProgram(string body, string name = "claude", bool marked = true)
    {
        var mark = marked
            ? $"[ -n \"${Fence.Name}\" ] || {{ export {Fence.Name}='{Fence.Run}'; exec \"$0\" \"$@\"; }}\n"
            : "";
        Path = System.IO.Path.Combine(_tree.Root, name);
        // Written by another process: were the file open here while another test starts a program, starting ours would fail.
        var write = new ProcessStartInfo("/bin/sh", ["-c", "umask 077; cat > \"$1\"; chmod 700 \"$1\"", "sh", Path])
        {
            RedirectStandardInput = true,
        };
        using var process = Process.Start(write)!;
        process.StandardInput.Write($"#!/bin/sh\n{mark}HERE='{_tree.Root}'\n{body}\n");
        process.StandardInput.Close();
        process.WaitForExit();
    }

    /// <summary>Starts right, reads the question, and prints this after it.</summary>
    public static FakeProgram Saying(string output) =>
        new(
            $"cat > \"$HERE/question\"\necho x >> \"$HERE/calls\"\ncat <<'END-OF-ANSWER'\n{RightStart}\n{output}\nEND-OF-ANSWER"
        );

    public int Calls => File.Exists(Beside("calls")) ? File.ReadAllLines(Beside("calls")).Length : 0;

    public void Dispose() => _tree.Dispose();
}
