using System.Diagnostics;
using System.Globalization;
using System.Text;
using Checkup.Judge;
using Checkup.Notes;
using Checkup.Probes;
using Checkup.Records;
using Checkup.Redact;
using Checkup.Run;

namespace Checkup;

/// <summary>What was typed after "judge". What holds nothing was not named.</summary>
internal sealed record JudgeOptions(string Data, string What, string? Adapter)
{
    public string? Program { get; init; }
    public string? Model { get; init; }
    public string? KeyEnv { get; init; }
    public int? Limit { get; init; }
    public int MaxCalls { get; init; } = JudgeSettings.DefaultCalls;
    public string? Url { get; init; }
    public string? Mode { get; init; }
    public string? ExtraBody { get; init; }

    /// <summary>null when the command line is wrong.</summary>
    public static JudgeOptions? Parse(string[] args)
    {
        var use = args is ["judge", "use", _, ..];
        if (!use && args is not ["judge", "off" or "show" or "preview" or "try", ..])
        {
            return null;
        }

        var http = use && args[2] == HttpJudge.Id;
        var options = new JudgeOptions(CheckupOptions.DefaultData(), args[1], use ? args[2] : null);
        for (var i = use ? 3 : 2; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i + 1] == "")
            {
                return null;
            }

            var value = args[i + 1];
            var number = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0; // 0 is refused later, with the range
            switch (args[i])
            {
                case "--data":
                    options = options with { Data = DataFolder.Typed(value) };
                    break;
                case "--url" when http:
                    options = options with { Url = value };
                    break;
                case "--mode" when http:
                    options = options with { Mode = value };
                    break;
                case "--extra-body" when http:
                    options = options with { ExtraBody = value };
                    break;
                case "--program" when use && !http:
                    options = options with { Program = value };
                    break;
                case "--model" when use:
                    options = options with { Model = value };
                    break;
                case "--key-env" when use:
                    options = options with { KeyEnv = value };
                    break;
                case "--limit" when use:
                    options = options with { Limit = number };
                    break;
                case "--max-calls" when use:
                    options = options with { MaxCalls = number };
                    break;
                default:
                    return null;
            }
        }
        return options;
    }
}

/// <summary>Turns a second opinion on and off, and shows what it is, what it would be sent, and whether it works.</summary>
internal static class JudgeCommand
{
    public static async Task<int> RunAsync(
        JudgeOptions options,
        TextWriter output,
        TextWriter errors,
        Func<JudgeSettings, IJudge>? judges,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var store = new RecordStore(options.Data);
        try
        {
            store.MustSee(); // else "it is off" would only mean that we do not see it
            return options.What switch
            {
                "use" => await UseAsync(store, options, output, errors),
                "off" => await OffAsync(store, output),
                "show" => await ShowAsync(store, output, errors),
                "preview" => await PreviewAsync(store, output, errors),
                _ => await TryAsync(store, output, errors, judges, clock, ct),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await errors.WriteLineAsync(Shut.After($"We could not read or write in {options.Data}.", options.Data));
            return 1;
        }
    }

    private static async Task<int> UseAsync(
        RecordStore store,
        JudgeOptions options,
        TextWriter output,
        TextWriter errors
    )
    {
        async Task<int> No(string why)
        {
            await errors.WriteLineAsync(why + " Nothing was changed.");
            return 2;
        }
        if (!Judges.Known.Contains(options.Adapter))
        {
            return await No(
                $"We do not know \"{PlainText.Name(options.Adapter!)}\". We know these: {string.Join(", ", Judges.Known)}."
            );
        }

        JudgeSettings settings;
        if (options.Adapter == HttpJudge.Id)
        {
            string? extra = null;
            try
            {
                extra = options.ExtraBody is { } file ? RegularFile.ReadText(file, HttpJudge.LongestExtra) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return await No(
                    $"We could not read {PlainText.OneLine(options.ExtraBody!)}. It must be a file of at most {HttpJudge.LongestExtra} bytes."
                );
            }
            settings = new JudgeSettings(
                HttpJudge.Id,
                null,
                options.Model,
                options.KeyEnv,
                options.Limit ?? HttpJudge.DefaultLimit,
                options.MaxCalls
            )
            {
                Url = options.Url,
                Mode = options.Mode ?? HttpJudge.Modes[0],
                ExtraBody = extra,
            };
        }
        else
        {
            var program = JudgeTable.All[options.Adapter!];
            if ((options.Program is { } named ? Path.GetFullPath(named) : Find(program.Program)) is not { } path)
            {
                return await No(
                    $"We found no {program.Program} in the folders of the system or in ~/.local/bin. Name it with --program."
                );
            }

            if (JudgeCheck.Path(program, path) is { } why)
            {
                return await No($"We cannot use {PlainText.OneLine(path)}: {why}.");
            }

            settings = new JudgeSettings(
                program.Id,
                path,
                options.Model,
                options.KeyEnv,
                options.Limit ?? JudgeSettings.DefaultLimit,
                options.MaxCalls
            );
        }
        if (settings.Problem() is { } problem)
        {
            return await No(PlainText.OneLine(problem));
        }

        if (
            new[] { settings.Program, settings.Url, settings.Model, settings.KeyEnv, settings.ExtraBody }.Any(s =>
                s is not null && Scrubber.Scrub(s).Text != s
            )
        )
        {
            return await No(
                "A part of what you named looks like a secret, and we do not write such a thing down. Use something else."
            );
        }

        store.SaveJudgeSettings(settings);
        if (store.LoadJudgeSettings() != settings)
        {
            store.RemoveJudgeSettings();
            return await No(
                $"Others could change what we save in {options.Data}: it, or a folder above it, is open to them."
            );
        }
        await output.WriteLineAsync(
            $"""
            The second opinion is on. From the next visit on we ask for one, after the note is saved.

            {About(settings)}

            What is sent, for each finding: what we found and where, how severe it is, what we would do about it, the facts it rests on, and what you answered, without your reason. The names of your apps, sites, accounts and files can be in that. No content of files, and no values that look like secrets.
            It goes to {(
                settings.Url is { } url
                    ? $"{new Uri(url).Host}, and whoever runs that can read it"
                    : $"{Path.GetFileName(settings.Program)}, and from there to the company behind it"
            )}.

            See the exact text first:  {Brand.Name} judge preview
            Try it with a made-up one:  {Brand.Name} judge try
            Turn it off again:          {Brand.Name} judge off
            """
        );
        if (options.KeyEnv is { } key && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
        {
            await output.WriteLineAsync($"\nThe variable {key} is empty here. It must be set where the visit runs.");
        }

        if (Judges.CannotAsk(settings) is { } noWay)
        {
            await output.WriteLineAsync($"\nIt does not work now: {noWay}.");
        }

        return 0;
    }

    private static string? Find(string name) =>
        Runner
            .SearchPath.Append(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/bin")
            )
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);

    private static string About(JudgeSettings s) =>
        s.Url is not null
            ? $"""
                Address:   {PlainText.OneLine(s.Url)}
                Model:     {s.Model}, asked in the mode {s.Mode}{(s.ExtraBody is null ? "" : ", with an extra body")}
                Key:       {(
                    s.KeyEnv is null ? "none" : $"from the variable {s.KeyEnv}. We never write down what is in it"
                )}
                Tools:     We give it no tools. Whether the server gives it any, we cannot see.
                {Limits(s)}
                """
            : $"""
                Program:   {PlainText.OneLine(s.Program!)}
                Model:     {s.Model ?? "the one the program picks"}
                Key:       {(
                    s.KeyEnv is null
                        ? "none from us, the program uses its own sign-in"
                        : $"from the variable {s.KeyEnv}. We never write down what is in it"
                )}
                It may do: nothing. We start it without tools, and check at every start that it says so.
                {Limits(s)}
                """;

    private static string Limits(JudgeSettings s) =>
        $"Limits:    {N(s.LimitSeconds)} seconds for a question, {N(s.MaxCalls)} questions for a visit, up to {N(JudgePrompt.PerQuestion)} findings in each";

    private static async Task<int> OffAsync(RecordStore store, TextWriter output)
    {
        await output.WriteLineAsync(
            store.RemoveJudgeSettings()
                ? "The second opinion is off. We ask no model. What earlier ones said stays with their visits."
                : "There was no second opinion to turn off. We ask no model."
        );
        return 0;
    }

    private static async Task<int> NotUsableAsync(RecordStore store, TextWriter errors)
    {
        await errors.WriteLineAsync(
            Shut.After(
                $"We cannot use the settings of the second opinion, so we ask no model. Turn it on again with \"{Brand.Name} judge use\".",
                store.Folder,
                store.JudgeFile
            )
        );
        return 1;
    }

    private static async Task<int> ShowAsync(RecordStore store, TextWriter output, TextWriter errors)
    {
        var settings = store.LoadJudgeSettings();
        if (settings is null && store.HasJudge)
        {
            return await NotUsableAsync(store, errors);
        }
        await output.WriteLineAsync(
            settings is null
                ? "The second opinion is off. We ask no model."
                : "The second opinion is on.\n\n" + About(settings)
        );
        if (settings is not null && (Judges.CannotStart(settings) ?? Judges.CannotAsk(settings)) is { } why)
        {
            await output.WriteLineAsync($"\nIt does not work now: {why}.");
        }

        if (store.LastJudgement() is { } last)
        {
            await output.WriteLineAsync(
                $"\nThe last one, on {NoteRenderer.Day(last.At)}: {N(last.Chunks.Where(c => c.Judged).Sum(c => c.Findings))} of {N(last.Chunks.Sum(c => c.Findings))} findings judged. {Used(last.Total)}"
            );
        }

        return 0;
    }

    /// <summary>Starts nothing and sends nothing.</summary>
    private static async Task<int> PreviewAsync(RecordStore store, TextWriter output, TextWriter errors)
    {
        if (store.LastVisit() is not { } visit)
        {
            await errors.WriteLineAsync($"There is no visit yet. Run \"{Brand.Name} checkup\" first.");
            return 2;
        }
        IReadOnlyList<Chunk> questions;
        try
        {
            questions = SecondOpinion.Questions(store, visit);
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
        {
            await errors.WriteLineAsync(
                $"We could not read the last visit, {visit}. The next one can be previewed again."
            );
            return 1;
        }
        var settings = store.LoadJudgeSettings();
        var calls = settings?.MaxCalls ?? JudgeSettings.DefaultCalls;
        var asked = questions.Take(calls).ToList();
        await output.WriteLineAsync(
            $"This is what a second opinion on the visit {visit} would be sent. Nothing was sent now."
        );
        await output.WriteLineAsync(
            "The code in the two lines with DATA is another one each time. A question whose answer we cannot use is sent once more, unchanged."
        );
        if (asked.Count == 0)
        {
            await output.WriteLineAsync("\nThere are no findings, so nothing would be sent.");
            return 0;
        }
        if (settings?.Url is null)
        {
            await output.WriteLineAsync($"\n===== With every question: the request =====\n{JudgePrompt.Request}");
            await output.WriteLineAsync($"\n===== With every question: the rules =====\n{JudgePrompt.Policy}");
        }
        else
        {
            await output.WriteLineAsync(
                $"\nIt would go to {PlainText.OneLine(HttpJudge.AddressOf(settings).ToString())}{(settings.KeyEnv is { } key ? $", with the key from the variable {key} beside it" : "")}."
            );
            foreach (var question in asked)
            {
                await output.WriteLineAsync(
                    $"\n===== Question {N(question.Index)} of {N(asked.Count)}: all of it, as it is sent =====\n{Encoding.UTF8.GetString(HttpJudge.Body(settings, question))}"
                );
            }

            await output.WriteLineAsync($"\n===== The rules in it, easier to read =====\n{JudgePrompt.Policy}");
        }
        foreach (var question in asked)
        {
            await output.WriteLineAsync(
                $"\n===== Question {N(question.Index)} of {N(asked.Count)}, with {N(question.Uids.Count)} findings{(settings?.Url is null ? "" : ", easier to read")} ====="
            );
            await output.WriteAsync(question.Text);
        }
        if (questions.Count > asked.Count)
        {
            await output.WriteLineAsync(
                $"\n===== Not sent =====\n{N(questions.Skip(calls).Sum(q => q.Uids.Count))} more findings: at most {N(calls)} questions are asked for a visit."
            );
        }

        return 0;
    }

    private static async Task<int> TryAsync(
        RecordStore store,
        TextWriter output,
        TextWriter errors,
        Func<JudgeSettings, IJudge>? judges,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (store.LoadJudgeSettings() is not { } settings)
        {
            if (store.HasJudge && Shut.CannotRead(store.JudgeFile))
            {
                return await NotUsableAsync(store, errors);
            }

            await errors.WriteLineAsync(
                $"There is nothing to try. Turn a second opinion on first, with \"{Brand.Name} judge use\"."
            );
            return 2;
        }
        if (Judges.CannotStart(settings) is { } why)
        {
            await errors.WriteLineAsync($"We did not start {PlainText.OneLine(settings.Program!)}: {why}.");
            return 1;
        }
        if (Judges.CannotAsk(settings) is { } noWay)
        {
            await errors.WriteLineAsync($"We did not ask {new Uri(settings.Url!).Host}: {noWay}.");
            return 1;
        }
        using var trail = new MemoryStream();
        var took = Stopwatch.StartNew();
        var (outcome, reply) = await JudgeRound.AskOnceAsync(
            judges?.Invoke(settings) ?? Judges.From(settings, trail, store),
            SecondOpinion.MadeUpQuestion(clock.GetUtcNow()),
            1,
            ct
        );
        took.Stop();
        store.SaveTryTrail(trail.ToArray());

        await output.WriteLineAsync(
            "We asked about one made-up finding. Nothing about this server was in the question.\n"
        );
        if (reply.Start is { } start)
        {
            await output.WriteLineAsync(
                $"What the program says the model has: tools: {List(start.Tools)}; servers: {List(start.Servers)}. "
                    + (
                        start.IsRight
                            ? "That is right: the one tool only hands over the answer."
                            : "That is not what we allow."
                    )
            );
        }
        else if (settings.Url is null)
        {
            await output.WriteLineAsync("We have not seen what tools the model has.");
        }

        if (outcome.Judged)
        {
            var said = outcome.Opinions[0];
            await output.WriteLineAsync(
                $"Its answer passed our checks. It says: {Wording.Say("opinion.importance." + Json.CheckupJson.WordOf(said.Importance))}{(said.Note == "" ? "" : $" \"{said.Note}\"")}"
            );
        }
        else
        {
            await output.WriteLineAsync(
                $"There is no answer we can use: {Wording.Say("opinion.why." + outcome.Why)}. How it ended is in judge-try.jsonl in the data folder."
            );
        }

        await output.WriteLineAsync(
            $"It took {took.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} seconds. {Used(reply.Usage)}"
        );
        return outcome.Judged ? 0 : 1;
    }

    private static string List(IReadOnlyList<string> names) =>
        names.Count == 0
            ? "none"
            : string.Join(", ", names.Take(20)) + (names.Count > 20 ? $" and {N(names.Count - 20)} more" : "");

    private static string Used(Usage? u)
    {
        string?[] said =
        [
            u?.TokensIn is { } tokensIn ? $"{tokensIn.ToString(CultureInfo.InvariantCulture)} tokens in" : null,
            u?.TokensOut is { } tokensOut ? $"{tokensOut.ToString(CultureInfo.InvariantCulture)} tokens out" : null,
            u?.CostUsd is { } cost ? $"{cost.ToString("0.####", CultureInfo.InvariantCulture)} US dollars" : null,
        ];
        return said.All(s => s is null)
            ? "It did not say what it used."
            : $"It says it used: {string.Join(", ", said.OfType<string>())}.";
    }

    private static string N(int n) => NoteRenderer.Number(n);
}
