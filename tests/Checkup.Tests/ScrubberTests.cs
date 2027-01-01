using Checkup.Redact;
using Checkup.Tests.Support;

namespace Checkup.Tests;

public class ScrubberTests
{
    [Theory]
    [InlineData("AKIAIOSFODNN7EXAMPLE", "AKIAIOSFODNN7EXAMPLE")]
    [InlineData("ghp_0123456789abcdefghijklmnopqrstuvwxyzAB", "0123456789abcdef")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl", "c2lnbmF0dXJl")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n-----END OPENSSH PRIVATE KEY-----", "abc")]
    [InlineData("postgres://app:s3cr3t-pw@db:5432/app", "s3cr3t-pw")]
    [InlineData("password=hunter2hunter2", "hunter2")]
    [InlineData("anna:s3cr3t-pw@registry.example.org/shop:1.4", "s3cr3t-pw")]
    [InlineData("image anna:s3cr/3t@pw@registry.example.org:5000/shop", "s3cr")]
    [InlineData(
        "anna:s3cr3t-pw@registry.example.org/shop:1@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        "s3cr3t-pw"
    )]
    [InlineData("API_KEY: 9f8e7d6c5b4a39281706f5e4d3c2b1a0", "9f8e7d6c")]
    [InlineData("--db-password hunter2hunter2", "hunter2")]
    [InlineData("Authorization: Bearer abcdefgh12345678", "abcdefgh12345678")]
    [InlineData("Authorization: Basic YWRtaW46c2VjcmV0", "YWRtaW46c2VjcmV0")]
    [InlineData("Authorization: Basic abcdefghijkl", "abcdefghijkl")]
    [InlineData("admin:$2y$05$abcdefghijklmnopqrstuv", "abcdefghijklmnopqrstuv")]
    [InlineData("seen 9f8e7d6c5b4a39281706f5e4d3c2b1a0 there", "9f8e7d6c")]
    public void RemovesSecretShapes(string input, string secretPart)
    {
        var (text, removed) = Scrubber.Scrub(input);
        Assert.True(removed > 0);
        Assert.DoesNotContain(secretPart, text);
        Assert.Contains("[removed]", text);
        Assert.Equal((text, 0), Scrubber.Scrub(text)); // a scrubbed text is not a hit again
    }

    [Fact]
    public void OnlyTheSignInLeavesAnAddress() =>
        Assert.Equal("postgres://[removed]@db:5432/app", Scrubber.Scrub("postgres://app:s3cr3t-pw@db:5432/app").Text);

    [Fact]
    public void OnlyThePasswordLeavesAnImageName() =>
        Assert.Equal(
            "anna:[removed]@registry.example.org/shop:1.4",
            Scrubber.Scrub("anna:s3cr3t-pw@registry.example.org/shop:1.4").Text
        );

    [Theory]
    [InlineData("nginx 1.27.3 listening on 0.0.0.0:443")]
    [InlineData("shop@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("registry.example.org/shop:0123456789abcdef0123456789abcdef01234567")]
    [InlineData("Applied revision: main@sha1:0123456789abcdef0123456789abcdef01234567")]
    [InlineData("123e4567-e89b-12d3-a456-426614174000")]
    [InlineData("token-service:8080")]
    [InlineData(
        "registry.example.org:5000/shop:1.4@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
    )]
    [InlineData("shop:1.4@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("git@github.com:somebody/shop")]
    [InlineData("getty@tty1.service")]
    [InlineData("at 10:30 anna@example.org came")]
    [InlineData("a turn-key solution with basic functionality")]
    [InlineData("/srv/shop/credentials.json")]
    [InlineData("shop/Deployment/a-long-name-that-goes-on-and-on-for-a-while-2")]
    public void KeepsOrdinaryText(string input) => Assert.Equal((input, 0), Scrubber.Scrub(input));

    [Fact]
    public void CanariesAreScrubbed() => Assert.All(Canary.Values, v => Canary.AssertNone(Scrubber.Scrub(v).Text));

    [Fact]
    public void SlowPatternCountsAsHit()
    {
        // Every "eyJ" could start a token, and each try reads to the end.
        var slow = string.Concat(Enumerable.Repeat("eyJ", 1_000_000));
        Assert.Equal(("[removed]", 1), Scrubber.Scrub(slow));
    }
}
