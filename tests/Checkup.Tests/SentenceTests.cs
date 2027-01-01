using System.Text;
using System.Text.Json;
using Checkup.Json;
using Checkup.Notes;
using Checkup.Redact;
using Checkup.Tests.Support;

namespace Checkup.Tests;

/// <summary>Names from the server stand apart from our words, and nothing in them steers a terminal.</summary>
public class SentenceTests
{
    private static string Json(Sentence sentence) => ViewJson.Of(sentence, ViewJson.Types.Sentence);

    /// <summary>Without the line breaks between the values.</summary>
    private static string Flat(Sentence sentence) =>
        string.Concat(Json(sentence).Split('\n').Select(l => l.TrimStart())).Replace("\": ", "\":");

    [Fact]
    public void PlainSentenceSerializesAsJsonString() =>
        Assert.Equal(
            "\"It's on every address, \\\"all\\\" of them + more.\"",
            Json(Sentence.Plain("It's on every address, \"all\" of them + more."))
        );

    [Fact]
    public void NamedRunsSerializeAsArrayAndMergeAdjacentText() =>
        Assert.Equal(
            """[{"name":"nc"}," listens on port 9100 (tcp)."]""",
            Flat(
                Sentence.Of(
                    SentencePart.Name("nc"),
                    SentencePart.Plain(" listens on "),
                    SentencePart.Plain(""),
                    SentencePart.Plain("port 9100 (tcp).")
                )
            )
        );

    [Fact]
    public void TextsWithoutANameAreOneText() =>
        Assert.Equal("\"a b\"", Json(Sentence.Of(SentencePart.Plain("a "), SentencePart.Plain("b"))));

    [Fact]
    public void UnsplitSerializesAsObject() =>
        Assert.Equal("""{"unsplit":"Fallback sentence."}""", Flat(Sentence.Unsplit("Fallback sentence.")));

    [Fact]
    public void InvisibleAndControlCharsEscapeAsBackslashU()
    {
        const string name = "a\x1b[31m\u202eb\u200bc\u00a0d\U000E0041\u007f\u0085\u2028\u034f\u2800\u3164\ufe0f\r\n\t";
        var json = Json(Sentence.Of(SentencePart.Name(name)));
        foreach (
            var code in new[]
            {
                @"\u001b",
                @"\u202e",
                @"\u200b",
                @"\u00a0",
                @"\udb40\udc41",
                @"\u007f",
                @"\u0085",
                @"\u2028",
                @"\u034f",
                @"\u2800",
                @"\u3164",
                @"\ufe0f",
                @"\r\n\t",
            }
        )
        {
            Assert.Contains(code, json);
        }

        Assert.All(json.EnumerateRunes(), r => Assert.True(r.Value is '\n' or (>= 0x20 and < 0x7f), $"U+{r.Value:X4}"));
        Assert.Equal(name, JsonDocument.Parse(json).RootElement[0].GetProperty("name").GetString());
    }

    [Fact]
    public void LettersStayReadable()
    {
        const string name = "Zürich-東京-Ω";
        var json = Json(Sentence.Of(SentencePart.Name(name)));
        Assert.Contains(name, json);
        Assert.Equal(name, JsonDocument.Parse(json).RootElement[0].GetProperty("name").GetString());
    }

    /// <summary>Half of a pair is no sign, and no reader of JSON takes it.</summary>
    [Fact]
    public void HalfASignIsNone() =>
        Assert.Equal(
            "a\ufffdb",
            JsonDocument
                .Parse(Json(Sentence.Of(SentencePart.Name("a\ud83db"))))
                .RootElement[0]
                .GetProperty("name")
                .GetString()
        );

    [Fact]
    public void ANameOfOnlySpacesStays() =>
        Assert.Equal("""[{"name":"   "}]""", Flat(Sentence.Of(SentencePart.Name("   "))));

    [Fact]
    public void ScrubberRunsOnEveryPart()
    {
        const string token = "ghp_123456789012345678901234567890";
        foreach (
            var sentence in new[]
            {
                Sentence.Of(SentencePart.Name("app_token=" + token)),
                Sentence.Of(SentencePart.Plain($"a {token} b"), SentencePart.Name("c")),
                Sentence.Plain($"a {token} b"),
                Sentence.Unsplit($"a {token} b"),
            }
        )
        {
            Assert.Contains("[removed]", Json(sentence));
            Assert.DoesNotContain("123456789", Json(sentence));
        }
    }

    /// <summary>Signs that nobody sees can split a secret, and a cut can too.</summary>
    [Fact]
    public void ASecretInANameIsNotSavedByHidingOrCutting()
    {
        string[] names =
        [
            "ghp_12345678901\u200b2345678901234567890",
            new string('x', PlainText.MaxName - 20) + " ghp_123456789012345678901234567890",
            .. Canary.Values,
        ];
        foreach (var name in names)
        {
            var json = Json(Sentence.Of(SentencePart.Name(name)));
            Canary.AssertNone(json);
            Assert.DoesNotContain("ghp_1", json);
        }
    }

    [Theory]
    [InlineData("nc")]
    [InlineData("   ")]
    [InlineData("a\ue000b\ue001c\ue002d\ue003e")]
    [InlineData("a\x1b\u202e\nb")]
    [InlineData("\ue002")]
    public void AMarkedNameComesBackWhole(string name)
    {
        var sentence = Sentence.Read($"{Marks.Of(name)} listens on {Marks.Of("x")}");
        Assert.Equal(
            Sentence.Of(SentencePart.Name(name), SentencePart.Plain(" listens on "), SentencePart.Name("x")),
            sentence
        );
    }

    [Fact]
    public void TheNoteGetsTheSentenceWithoutMarks()
    {
        var marked = $"The container {Marks.Of("a\u202eb\ue001")} runs";
        Assert.Equal($"The container {PlainText.Name("a\u202eb\ue001")} runs", Marks.Plain(marked));
        Assert.Equal("nothing in it", Marks.Plain("nothing in it"));
    }

    [Fact]
    public void WhatWasWrittenDownBeforeIsNotSplit()
    {
        var sentence = Sentence.Read($"We saw this: {Marks.Mixed("shop is down")}.");
        Assert.True(sentence.IsUnsplit);
        Assert.Equal("We saw this: shop is down.", sentence.Words);
    }

    /// <summary>What is in a file already keeps its meaning, and only the look of its codes changes.</summary>
    [Fact]
    public void SafeTextChangesNoValue()
    {
        const string value = "a\\u202e \"q\" \\ / \u202e \u0001 é 😀 \\";
        var json = SafeText.Of(JsonSerializer.Serialize(value, CheckupJson.Default.String));
        Assert.Equal(value, JsonSerializer.Deserialize(json, CheckupJson.Default.String));
        Assert.DoesNotContain('\u202e', json);
    }
}
