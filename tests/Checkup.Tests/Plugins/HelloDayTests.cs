using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Plugins.Hello;

namespace Checkup.Tests.Plugins;

/// <summary>The time zone and the variables belong to the whole program, so nobody else runs beside this.</summary>
[CollectionDefinition(nameof(HelloDayTests), DisableParallelization = true)]
public sealed class Alone;

[Collection(nameof(HelloDayTests))]
public sealed class HelloDayTests
{
    /// <summary>A timer may have that variable, and whoever types the command may not. So the folder is named.</summary>
    [Fact]
    public void AFolderThatAVariableNamesIsNotTheUsualOne()
    {
        var before = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", "/made/up");
            Assert.Equal("/made/up/senn", CheckupOptions.DefaultData());
            Assert.Equal(
                "`senn plugin off hello --data /made/up/senn`",
                PluginCommand.LineWithOff("hello", CheckupOptions.DefaultData(), command => command)
            );
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", before);
        }
    }

    /// <summary>The day is the one in UTC. Else a server far away would have another Monday than the one we promise.</summary>
    [Theory]
    [InlineData("Pacific/Kiritimati", 14, "2030-03-05T23:30:00Z")]
    [InlineData("Etc/GMT+12", -12, "2030-03-05T00:30:00Z")]
    public async Task TheDayIsTheOneInUtc(string zone, int hours, string now)
    {
        var before = Environment.GetEnvironmentVariable("TZ");
        try
        {
            Environment.SetEnvironmentVariable("TZ", zone);
            TimeZoneInfo.ClearCachedData();
            Assert.Equal(TimeSpan.FromHours(hours), TimeZoneInfo.Local.BaseUtcOffset); // else this would show nothing
            var hello = Hello.Plugin("0.3.0");
            var kept = "";
            var added = await hello.After!(
                new AfterVisit(
                    Door.Of(Asker.Of(hello)),
                    DateTimeOffset.Parse(now),
                    change =>
                    {
                        if (change(null) is not { } file)
                        {
                            return false;
                        }

                        kept = System.Text.Encoding.UTF8.GetString(file);
                        return true;
                    },
                    _ => ""
                )
            );
            added.OnceShown!();
            Assert.Contains("\"since\": \"2030-03-05\"", kept);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", before);
            TimeZoneInfo.ClearCachedData();
        }
    }
}
