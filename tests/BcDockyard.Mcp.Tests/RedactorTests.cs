using System.Text.Json;
using System.Text.Json.Nodes;
using BcDockyard.Mcp.Security;

namespace BcDockyard.Mcp.Tests;

public class RedactorTests
{
    [Theory]
    [InlineData("Password=hunter2")]
    [InlineData("password: hunter2")]
    [InlineData("-Password hunter2 other")]
    [InlineData("NAVSERVER_PASSWORD=hunter2")]
    [InlineData("DB_SECRET=hunter2")]
    [InlineData("API_TOKEN=hunter2")]
    [InlineData("\"password\": \"hunter2\"")]
    [InlineData("Server=sql;Database=x;User Id=sa;Password=hunter2;Encrypt=true")]
    [InlineData("NavUserPassword=hunter2")]
    [InlineData("client_secret = 'hunter2'")]
    [InlineData("AccountKey=hunter2==")]
    public void Secrets_are_masked(string text)
    {
        var redacted = Redactor.Redact(text)!;

        Assert.DoesNotContain("hunter2", redacted);
        Assert.Contains(Redactor.Mask, redacted);
    }

    [Theory]
    [InlineData("Downloading https://bcartifacts.blob.core.windows.net/sandbox/27.0/w1?sv=2022-11-02&ss=b&sig=hunter2AbC%2Bxyz%3D&se=2027", "&se=2027")]
    [InlineData("license https://files.example.com/dev.bclicense?sig=hunter2xyz", "dev.bclicense?sig=")]
    [InlineData("Using https://admin:hunter2@files.example.com/dev.bclicense", "https://admin:")]
    public void Url_secrets_are_masked_and_the_rest_of_the_url_stays(string text, string kept)
    {
        var redacted = Redactor.Redact(text)!;

        Assert.DoesNotContain("hunter2", redacted);
        Assert.Contains(Redactor.Mask, redacted);
        Assert.Contains(kept, redacted);
        Assert.Equal(redacted, Redactor.Redact(redacted)); // idempotent
    }

    [Fact]
    public void Well_known_prefixed_tokens_are_masked()
    {
        // Built from parts so secret scanners do not flag the fixtures.
        var github = "ghp" + "_" + new string('A', 36);
        var pat = "github" + "_pat_" + new string('B', 40);

        Assert.DoesNotContain(github, Redactor.Redact($"cloned with {github} ok")!);
        Assert.DoesNotContain(pat, Redactor.Redact($"token {pat}")!);
    }

    [Theory]
    [InlineData("Compass: north")]
    [InlineData("Bypass: true")]
    [InlineData("passed: 5 of 5")]
    [InlineData("Authentication is NavUserPassword, so use Basic authentication.")]
    public void Ordinary_words_that_contain_pass_are_not_masked(string text)
    {
        Assert.Equal(text, Redactor.Redact(text));
    }

    [Fact]
    public void Password_parameter_value_without_separator_is_masked_when_it_is_a_credential()
    {
        var redacted = Redactor.Redact("Get-Thing -Credential $cred -Other x")!;

        Assert.DoesNotContain("$cred", redacted);
        Assert.Contains("-Other x", redacted);
    }

    [Theory]
    [InlineData("Authorization: Bearer abc123def456ghi789")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz")]
    [InlineData("curl -H 'authorization=Bearer abc123def456ghi789'")]
    public void Authorization_headers_are_masked(string text)
    {
        var redacted = Redactor.Redact(text)!;

        Assert.DoesNotContain("abc123def456ghi789", redacted);
        Assert.DoesNotContain("dXNlcjpwYXNz", redacted);
        Assert.Contains(Redactor.Mask, redacted);
    }

    [Fact]
    public void Bare_bearer_tokens_and_jwts_are_masked()
    {
        // Built from parts so secret scanners do not flag the fixture as a real token.
        var jwt = string.Join(".", "eyJhbGciOiJIUzI1NiJ9", "eyJzdWIiOiIxMjM0NTY3ODkwIn0", "dozjgNryP4J3jVmNHl0w5N");

        Assert.DoesNotContain("abcdefgh12345678", Redactor.Redact("sent Bearer abcdefgh12345678 to host")!);
        Assert.DoesNotContain(jwt, Redactor.Redact("token seen: " + jwt)!);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", Redactor.Redact("value " + jwt)!);
    }

    [Fact]
    public void Private_key_blocks_are_masked()
    {
        var text = "before\n-----BEGIN RSA PRIVATE KEY-----\nMIIEabc\ndef\n-----END RSA PRIVATE KEY-----\nafter";

        var redacted = Redactor.Redact(text)!;

        Assert.DoesNotContain("MIIEabc", redacted);
        Assert.Contains("before", redacted);
        Assert.Contains("after", redacted);
    }

    [Fact]
    public void Harmless_text_is_unchanged()
    {
        const string text = "Container bcdev is running, image mcr.microsoft.com/businesscentral:ltsc2022, version 27.1";

        Assert.Equal(text, Redactor.Redact(text));
        Assert.Null(Redactor.Redact(null));
        Assert.Equal(string.Empty, Redactor.Redact(string.Empty));
    }

    [Fact]
    public void Redaction_is_idempotent()
    {
        var once = Redactor.Redact("password=hunter2 and Authorization: Bearer abcdefgh12345678")!;

        Assert.Equal(once, Redactor.Redact(once));
    }

    [Fact]
    public void Json_property_names_that_look_like_secrets_are_masked_and_strings_are_scanned()
    {
        var node = JsonNode.Parse("""
            { "name": "bc1", "password": "hunter2", "nested": { "apiToken": "hunter2", "ok": true, "passwordRequired": false },
              "lines": ["fine", "connect with pwd=hunter2"], "image": "r/i password=hunter2" }
            """);

        var json = Redactor.RedactNode(node)!.ToJsonString();

        Assert.DoesNotContain("hunter2", json);
        Assert.Contains("\"name\":\"bc1\"", json);
        Assert.Contains("\"passwordRequired\":false", json); // flags are not secrets
        Assert.Contains("\"fine\"", json);
    }

    [Fact]
    public void Redacted_elements_stay_valid_json()
    {
        using var doc = JsonDocument.Parse("""{"a":["x password=hunter2",1,true,null],"secret":"s"}""");

        var element = Redactor.RedactElement(doc.RootElement);

        Assert.DoesNotContain("hunter2", element.GetRawText());
        Assert.Equal(JsonValueKind.Object, element.ValueKind);
    }

    [Fact]
    public void Pathological_input_is_handled_quickly_and_never_leaks()
    {
        var text = string.Concat(Enumerable.Repeat("password=", 5000)) + new string('a', 100000);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var redacted = Redactor.Redact(text);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
        Assert.NotNull(redacted);
        Assert.NotEqual(Redactor.Withheld, redacted);
    }
}
