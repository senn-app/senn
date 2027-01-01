using System.Reflection;
using System.Runtime.InteropServices;
using Checkup.Judge;
using Checkup.Notes;
using Checkup.Outside;
using Checkup.Plugins;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Run;

namespace Checkup;

internal static class Program
{
    private const string Usage = $"""
        {Brand.Product}: looks at a server and writes down what it saw. It only looks.

        Usage:
          {Brand.Name} checkup    look at this server and print the note
              --data DIR             where records and notes are kept (default: ~/.local/state/{Brand.Name})
              --kubeconfig FILE      a read-only kubeconfig (default: $KUBECONFIG)
              --docker-socket PATH   the Docker socket (default: /var/run/docker.sock)
              --root DIR             the file system to look at (default: /)
              --out FILE             write the note to a file ("-" prints it, which is the default)
          {Brand.Name} weekly     the same look, and a short note that counts from the last weekly note
              (the same settings as checkup)
          {Brand.Name} answer ID intended|wrong|clear
                                 say that a finding is meant to be so, or is not true, or take that back
              --why TEXT             a short reason, for yourself
              --data DIR             as above
          {Brand.Name} answers    list your answers
              --data DIR             as above
          {Brand.Name} view       print the last visit as data (JSON), for your own AI. It only reads what is saved
              --html                 print a page for your browser in place of it, with the data in it
              --data DIR             as above
          {Brand.Name} judge use claude
                                 add a second opinion to the note: a model you choose reads the findings
              --program PATH         the program to ask (default: looked for in the folders of the system and ~/.local/bin)
              --model NAME           the model to ask (default: the one the program picks)
              --key-env NAME         a variable to hand to the program, when it needs a key from one
              --limit SECONDS        for one question (default: 120, and 300 with http)
              --max-calls N          questions for one visit, 40 findings in each (default: 4)
              --data DIR             as above, also for the four below
          {Brand.Name} judge use http --url URL --model NAME
                                 the same from an address that speaks the chat format of OpenAI
              --mode MODE            how it is told the form of the answer: json_schema (default), json_object or prompt
              --extra-body FILE      a JSON object to add to what is sent
              --key-env, --limit, --max-calls, --data   as above
          {Brand.Name} judge preview  print exactly what would be sent, and send nothing
          {Brand.Name} judge try      ask once, about a made-up finding
          {Brand.Name} judge show     print how it is set up and what the last one used
          {Brand.Name} judge off      ask no model any more
          {Brand.Name} plugins    list the plugins, and whether each is on
              --data DIR             as above, also for the next one
          {Brand.Name} plugin show|on|off|try NAME
                                 show the label of one, turn it on or off, or ask what it would work with
          {Brand.Name} probes     list what it looks at
          {Brand.Name} version    print the version
        """;

    private static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        // A stopped timer sends TERM and a closed connection HUP. What we started must not outlive us then either.
        using var interrupt = On(PosixSignal.SIGINT);
        using var terminate = On(PosixSignal.SIGTERM);
        using var hangUp = On(PosixSignal.SIGHUP);
        PosixSignalRegistration On(PosixSignal signal) => PosixSignalRegistration.Create(signal, it =>
            {
                it.Cancel = true;
                stop.Cancel();
            });
        return await RunOrStopAsync(
            args,
            Console.Out,
            Console.Error,
            Runner.Create,
            TimeProvider.System,
            ProbeList.All,
            stop.Token
        );
    }

    /// <summary>A stop only gets as far as here while nothing is saved. After that, everybody ends what they are doing and goes on.</summary>
    internal static async Task<int> RunOrStopAsync(
        string[] args,
        TextWriter output,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        IReadOnlyList<IProbe> probes,
        CancellationToken ct,
        Func<JudgeSettings, IJudge>? judges = null,
        IReadOnlyList<Plugin>? plugins = null
    )
    {
        try
        {
            return await RunAsync(args, output, errors, runners, clock, probes, ct, judges, plugins);
        }
        catch (OperationCanceledException)
        {
            await errors.WriteLineAsync("Stopped. Nothing was saved.");
            return 130;
        }
    }

    /// <param name="asRoot">For a test that has to read the same whoever runs it. null: ask the system.</param>
    /// <param name="page">Where a page goes, and the data of a view that is no page. null: to stdout.</param>
    internal static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter errors,
        Func<Stream, RunConfig, IRunner> runners,
        TimeProvider clock,
        IReadOnlyList<IProbe> probes,
        CancellationToken ct,
        Func<JudgeSettings, IJudge>? judges = null,
        IReadOnlyList<Plugin>? plugins = null,
        bool? asRoot = null,
        FileOut? page = null
    )
    {
        plugins ??= PluginList.All;
        CheckupOptions? Visit() =>
            CheckupOptions.Parse(args.AsSpan(1)) is { } o ? o with { AsRoot = asRoot ?? o.AsRoot } : null;
        // Every command that has a data folder goes through here, before it looks at anything in it.
        async Task<int> In(string data, bool saysWhatIsThere, Func<Task<int>> command)
        {
            try
            {
                if (DataFolder.Refusal(data, saysWhatIsThere) is not { } why)
                {
                    return await command();
                }

                await errors.WriteLineAsync(why);
            }
            // Each command says by itself what it could not do. This is for what none of them thought of.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await errors.WriteLineAsync(Shut.After(Wording.Say("shut.stopped"), data));
            }

            return 1;
        }
        switch (args)
        {
            case ["checkup", ..] when Visit() is { } o:
                return await In(o.Data, false, () =>
                    CheckupCommand.RunAsync(o, output, errors, runners, clock, probes, ct, judges, plugins)
                );
            case ["weekly", ..] when Visit() is { } o:
                return await In(o.Data, false, () =>
                    WeeklyCommand.RunAsync(o, output, errors, runners, clock, probes, ct, judges, plugins)
                );
            case ["answer", ..] when AnswerOptions.Parse(args) is { } o:
                return await In(o.Data, true, () => AnswerCommand.AnswerAsync(o, output, errors, clock));
            case ["answers", ..] when AnswerOptions.Parse(args) is { } o:
                return await In(o.Data, true, () => AnswerCommand.ListAsync(o, output, errors));
            case ["view", ..] when ViewOptions.Parse(args.AsSpan(1)) is { } o:
                return await In(o.Folder, true, () =>
                    ViewCommand.RunAsync(
                        o,
                        output,
                        errors,
                        page ?? FileOut.OfProcess(),
                        asRoot ?? FileStat.OwnUser() == 0,
                        ct
                    )
                );
            case ["judge", ..] when JudgeOptions.Parse(args) is { } o:
                return await In(o.Data, o.What is not ("use" or "off"), () =>
                    JudgeCommand.RunAsync(o, output, errors, judges, clock, ct)
                );
            case ["plugins" or "plugin", ..] when PluginOptions.Parse(args) is { } o:
                return await In(o.Data, o.What is not ("on" or "off"), () =>
                    PluginCommand.RunAsync(o, plugins, output, errors, runners, clock, ct)
                );
            case ["version"]:
                await output.WriteLineAsync($"{Brand.Name} {Version}");
                return 0;
            case ["probes"]:
                foreach (var probe in probes)
                {
                    await output.WriteLineAsync($"{probe.Id, -16} {probe.Title}");
                }

                return 0;
            default:
                await errors.WriteLineAsync(Usage);
                return 2;
        }
    }

    internal static string Version { get; } = VersionOf(typeof(Program).Assembly);

    /// <summary>The whole version as the build was given it, with an ending such as -rc.1. The other number that a build carries has lost that.</summary>
    internal static string VersionOf(Assembly build) =>
        build.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
}
