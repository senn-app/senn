namespace Checkup.Tests.Support;

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public static readonly DateTimeOffset Now = new(2030, 3, 5, 12, 0, 0, TimeSpan.Zero);

    public FixedClock()
        : this(Now) { }

    public override DateTimeOffset GetUtcNow() => now;
}
