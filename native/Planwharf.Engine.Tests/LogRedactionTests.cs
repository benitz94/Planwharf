using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class LogRedactionTests
{
    [Fact]
    public void Preserves_angle_brackets_and_normalizes_line_endings_and_escapes()
    {
        var input = "cmd <input.txt >output.txt\r\nline2\r\x1b[31mred\x1b[0m\x1b]0;window title\x07\u0000\u0007\u007f";
        var redacted = LogRedaction.Redact(input);

        Assert.Equal("cmd <input.txt >output.txt\nline2\nred", redacted);
        Assert.DoesNotContain("&lt;", redacted);
        Assert.DoesNotContain("&gt;", redacted);
        Assert.DoesNotContain("\r", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("window title", redacted);
    }

    [Fact]
    public void Redacts_bearer_and_basic_credentials_with_boundary_safety()
    {
        Assert.Equal("Authorization: Bearer [REDACTED]", LogRedaction.Redact("Authorization: Bearer fake-bearer-token-123"));
        Assert.Equal("bearer\u00a0[REDACTED],next", LogRedaction.Redact("bearer\u00a0fake-tok,next"));
        Assert.Equal("Basic [REDACTED]", LogRedaction.Redact("Basic dXNlcjpwYXNzMTIz"));
        Assert.Equal("basic [REDACTED]", LogRedaction.Redact("basic YWRtaW46c2VjcmV0"));
        Assert.Equal("Authorization: Basic [REDACTED]", LogRedaction.Redact("Authorization: Basic dXNlcjpwYXNz"));

        // Ordinary prose containing "basic" must not be corrupted.
        Assert.Equal("basic authentication check passed", LogRedaction.Redact("basic authentication check passed"));
        Assert.Equal("Basic setup instructions", LogRedaction.Redact("Basic setup instructions"));
        Assert.Equal("Bearer [REDACTED]", LogRedaction.Redact("Bearer \"quoted\""));
        Assert.Equal("Bearer [REDACTED]", LogRedaction.Redact("Bearer 'single-quoted secret'"));
        Assert.Equal("Authorization: Bearer [REDACTED]", LogRedaction.Redact("Authorization: Bearer \"quoted-secret\""));
    }

    [Fact]
    public void Redacts_assignments_in_env_json_and_headers_without_false_positives()
    {
        var input = string.Join("\n",
        [
            "api_key=fake-val-1",
            "api-key: fake-val-2",
            "OPENAI_API_KEY=fake-val-3",
            "access_token=\"two words secret\"",
            "access_key='single quoted secret'",
            "refresh_token=rt-fake-123;next",
            "password=\"escaped \\\"quote\\\" secret\"",
            "passwd=hunter-fake-2",
            "client_secret=cs-fake-99",
            "x-api-key: header-fake-key",
            "cookie=session_fake_cookie&foo=bar",
            "\"token\": \"json-secret-token\"",
            "{\"nested\":\"{\\\"api_key\\\":\\\"nested-secret\\\",\\\"password\\\":\\\"nested-pass\\\"}\"}",
            "no tokens used",
            "keyboard shortcut",
            "public key verified",
            "public_key=ssh-ed25519-not-secret",
            "to\u212Aen=kelvin-not-ascii-k"
        ]);

        var redacted = LogRedaction.Redact(input);

        Assert.DoesNotContain("fake-val", redacted);
        Assert.DoesNotContain("two words secret", redacted);
        Assert.DoesNotContain("single quoted secret", redacted);
        Assert.DoesNotContain("rt-fake-123", redacted);
        Assert.DoesNotContain("quote\\\" secret", redacted);
        Assert.DoesNotContain("hunter-fake-2", redacted);
        Assert.DoesNotContain("cs-fake-99", redacted);
        Assert.DoesNotContain("header-fake-key", redacted);
        Assert.DoesNotContain("session_fake_cookie", redacted);
        Assert.DoesNotContain("json-secret-token", redacted);
        Assert.DoesNotContain("nested-secret", redacted);
        Assert.DoesNotContain("nested-pass", redacted);

        Assert.Contains("OPENAI_API_KEY=[REDACTED]", redacted);
        Assert.Contains("x-api-key: [REDACTED]", redacted);
        Assert.Contains("\"token\": [REDACTED]", redacted);
        Assert.Contains("no tokens used", redacted);
        Assert.Contains("keyboard shortcut", redacted);
        Assert.Contains("public key verified", redacted);
        Assert.Contains("public_key=ssh-ed25519-not-secret", redacted);
        Assert.Contains("to\u212Aen=kelvin-not-ascii-k", redacted);
        Assert.Contains("foo=bar", redacted);
    }

    [Fact]
    public void Redacts_secret_cli_flags_and_preserves_other_flags()
    {
        var cmd = "tool --api-key=secret1 --api_key secret2 --access-token secret3 --refresh-token=secret4 " +
                  "--token \"secret 5\" --password='secret 6' --passwd secret7 --secret secret8 " +
                  "--client-secret=secret9 --auth-token secret10 --filter LogsTests";

        var redacted = LogRedaction.Redact(cmd);

        for (var i = 1; i <= 10; i++)
            Assert.DoesNotContain($"secret{i}", redacted);
        Assert.DoesNotContain("secret 5", redacted);
        Assert.DoesNotContain("secret 6", redacted);
        Assert.Contains("--filter LogsTests", redacted);
        Assert.Contains("--api-key=[REDACTED]", redacted);
        Assert.Contains("--auth-token [REDACTED]", redacted);
    }

    [Fact]
    public void Redacts_credential_bearing_urls_and_keeps_normal_urls()
    {
        var input = string.Join("\n",
        [
            "https://alice:super-secret-pass@example.invalid/repo.git",
            "http://token-only-secret@localhost:8080/api?x=1",
            "https://ghp_faketoken12345@github.com/org/repo.git",
            "https://example.invalid/@handle/profile",
            "https://example.invalid/search?email=user@example.invalid"
        ]);

        var redacted = LogRedaction.Redact(input);

        Assert.DoesNotContain("alice:super-secret-pass", redacted);
        Assert.DoesNotContain("token-only-secret", redacted);
        Assert.DoesNotContain("faketoken12345", redacted);
        Assert.Contains("https://[REDACTED]@example.invalid/repo.git", redacted);
        Assert.Contains("http://[REDACTED]@localhost:8080/api?x=1", redacted);
        Assert.Contains("https://[REDACTED]@github.com/org/repo.git", redacted);
        Assert.Contains("https://example.invalid/@handle/profile", redacted);
        Assert.Contains("https://example.invalid/search?email=user@example.invalid", redacted);
    }

    [Fact]
    public void Redacts_known_provider_tokens_and_respects_boundaries()
    {
        var jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.fakeSigValue_1234567890";
        var telegram = "123456789:AAHfakeBotToken_12345678901234567890";
        var input = string.Join(" ",
        [
            "sk-12345678",
            "sk-proj-fakeprojectkey1234",
            "sk-ant-api03-fakeanthropic1234",
            "ghp_fakeghp1234",
            "gho_fakegho1234",
            "ghu_fakeghu1234",
            "ghs_fakeghs1234",
            "ghr_fakeghr1234",
            "github_pat_fakePatValue1234",
            "xai-fakexaik1234",
            "AIzaSyFakeGoogleApiKey123456",
            "AKIAIOSFODNN7EXAMPLE",
            "ASIA1234567890ABCDEF",
            jwt,
            telegram,
            "sk-short",
            "task-12345678"
        ]);

        var redacted = LogRedaction.Redact(input);

        Assert.DoesNotContain("fakeprojectkey1234", redacted);
        Assert.DoesNotContain("fakeanthropic1234", redacted);
        Assert.DoesNotContain("fakeghp1234", redacted);
        Assert.DoesNotContain("fakePatValue1234", redacted);
        Assert.DoesNotContain("fakexaik1234", redacted);
        Assert.DoesNotContain("AIzaSyFake", redacted);
        Assert.DoesNotContain("AKIAIOSFODNN7EXAMPLE", redacted);
        Assert.DoesNotContain("ASIA1234567890ABCDEF", redacted);
        Assert.DoesNotContain("fakeSigValue", redacted);
        Assert.DoesNotContain("AAHfakeBotToken", redacted);

        Assert.Contains("sk-short", redacted);
        Assert.Contains("task-12345678", redacted);
    }

    [Fact]
    public void Redacts_multiline_and_unterminated_private_keys_but_keeps_public_keys()
    {
        var multiline = "before\n-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktZmFrZQ==\nline2\n-----END OPENSSH PRIVATE KEY-----\nafter";
        var unterminated = "head\n-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEAfake\ntruncated";
        var publicKey = "-----BEGIN PUBLIC KEY-----\nMIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8A\n-----END PUBLIC KEY-----";

        var r1 = LogRedaction.Redact(multiline);
        var r2 = LogRedaction.Redact(unterminated);
        var r3 = LogRedaction.Redact(publicKey);

        Assert.Equal("before\n[REDACTED PRIVATE KEY]\nafter", r1);
        Assert.Equal("head\n[REDACTED PRIVATE KEY]", r2);
        Assert.Contains("BEGIN PUBLIC KEY", r3);
    }

    [Fact]
    public void Redacts_standalone_high_entropy_blobs_without_tripping_separators_or_identifiers()
    {
        var blob = "dGhpcy1pcy1hLXZlcnktbG9uZy1iYXNlNjR1cmwtc2VjcmV0LWJsb2ItMTIzNDU2";
        var separator = new string('-', 60);
        var snakeIdentifier = "should_preserve_long_snake_case_identifier_on_its_own_line";

        var redacted = LogRedaction.Redact($"{separator}\n{blob}\n{snakeIdentifier}");

        Assert.Contains(separator, redacted);
        Assert.Contains(snakeIdentifier, redacted);
        Assert.DoesNotContain(blob, redacted);
        Assert.Contains("[REDACTED ENCODED VALUE]", redacted);
    }

    [Fact]
    public void RedactAndBound_redacts_before_truncation_and_never_splits_surrogate_pairs()
    {
        // Secret placed right across the truncation boundary must be redacted first, never partially leaked.
        var secretAcrossCut = new string('a', 45) + " sk-1234567890abcdef";
        var bounded = LogRedaction.RedactAndBound(secretAcrossCut, 52, out var truncated);

        Assert.True(truncated);
        Assert.True(bounded.Length <= 52);
        Assert.EndsWith(LogRedaction.TruncatedMarker, bounded);
        Assert.DoesNotContain("123456", bounded);
        Assert.DoesNotContain("sk-", bounded);

        // Surrogate pair right at the cut boundary (prefix budget = 20 - 12 = 8; emoji at indices 7..8).
        var withEmoji = "1234567😀901234567890";
        var emojiBounded = LogRedaction.RedactAndBound(withEmoji, 20, out var emojiTruncated);

        Assert.True(emojiTruncated);
        Assert.Equal("1234567" + LogRedaction.TruncatedMarker, emojiBounded);
        Assert.False(char.IsHighSurrogate(emojiBounded[6]));

        var exact = LogRedaction.RedactAndBound("short text", 20, out var exactTruncated);
        Assert.False(exactTruncated);
        Assert.Equal("short text", exact);

        Assert.Equal("", LogRedaction.RedactAndBound("abc", 0, out var zeroTruncated));
        Assert.True(zeroTruncated);
        Assert.Equal("", LogRedaction.RedactAndBound("", 0, out var emptyZeroTruncated));
        Assert.False(emptyZeroTruncated);
        Assert.Equal("token=[RED", LogRedaction.RedactAndBound("token=supersecret", 10, out var tinyTruncated));
        Assert.True(tinyTruncated);
    }

    [Fact]
    public void Redact_is_thread_safe_under_parallel_calls()
    {
        var gate = new Barrier(8);
        var outputs = new string[8];

        Parallel.For(0, 8, i =>
        {
            gate.SignalAndWait();
            outputs[i] = LogRedaction.Redact($"password=\"secret-{i}\" Bearer tok-{i} https://u:p{i}@host.invalid");
        });

        for (var i = 0; i < outputs.Length; i++)
        {
            Assert.DoesNotContain($"secret-{i}", outputs[i]);
            Assert.DoesNotContain($"tok-{i}", outputs[i]);
            Assert.DoesNotContain($"p{i}@", outputs[i]);
            Assert.Contains("password=[REDACTED]", outputs[i]);
            Assert.Contains("Bearer [REDACTED]", outputs[i]);
            Assert.Contains("https://[REDACTED]@host.invalid", outputs[i]);
        }
    }
}
