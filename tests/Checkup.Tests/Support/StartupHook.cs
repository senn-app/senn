/// <summary>.NET calls this in a Senn that a test starts, before Senn itself. That loads us, and so puts up the fence.</summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        ArgumentNullException.ThrowIfNull(Checkup.Run.Strays.Fence);
        Checkup.Tests.Support.MadeUpScanner.ScanIfAsked();
    }
}
