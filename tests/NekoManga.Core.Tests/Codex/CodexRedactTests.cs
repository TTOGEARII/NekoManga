using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>Codex 로그 가리기 (CodexRedact) — Carrot의 두 단계(diagnosticText + errorReportRedaction)</summary>
public class CodexRedactTests
{
    [Theory]
    [InlineData("x headers={\"a\":1} tail", "x headers=<redacted>")]
    [InlineData("Set-Cookie: sid=abc; Path=/", "<redacted-header>")]
    [InlineData("see data:image/png;base64,iVBORw0KGgo end", "see <redacted-media> end")]
    public void Stage1_HidesHeadersCookiesAndMedia(string input, string expected) =>
        Assert.Equal(expected, CodexRedact.Diagnostic(input, 8000));

    [Fact]
    public void Stage1_HidesLongEncodedData() =>
        Assert.Equal("a <redacted-encoded-data> b", CodexRedact.Diagnostic("a " + new string('A', 600) + " b", 8000));

    [Theory]
    [InlineData(@"log C:\Users\kim\AppData\x.log", @"log <home>\AppData\x.log")]
    [InlineData("open c%3a%5cUsers%5ckim%5cx", "open <home>%5cx")]
    [InlineData("at /home/kim/app/x.txt", "at <local-path>")]
    [InlineData(@"file D:\work\secret\a.png done", "file <local-path> done")]
    [InlineData("{\"apiKey\":\"abc123\",\"ok\":1}", "{\"apiKey\":\"<redacted>\",\"ok\":1}")]
    [InlineData("{\"sourceText\":\"ドン\"}", "{\"sourceText\":\"<redacted>\"}")]
    [InlineData("password=hunter2; next", "password=<redacted>; next")]
    [InlineData("GET https://x.io/a?token=abc&b=1", "GET https://x.io/a?token=<redacted>&b=1")]
    [InlineData("use Bearer abcdefgh1234 now", "use Bearer <redacted> now")]
    [InlineData("key sk-proj-abcdefgh1234 end", "key <redacted-token> end")]
    [InlineData("jwt eyJhbGciOiJI.eyJzdWIiOiIx.abcdefghij1 end", "jwt <redacted-token> end")]
    public void Stage2_HidesPathsKeysAndTokens(string input, string expected) =>
        Assert.Equal(expected, CodexRedact.Redact(input));

    [Fact]
    public void KoreanBeforeToken_IsStillMasked()
    {
        // JS의 \b는 ASCII만 글자로 봄 — 한글 바로 뒤의 토큰도 가림
        Assert.Equal("토큰<redacted-token>", CodexRedact.Redact("토큰sk-abcdefgh1234"));
    }

    [Fact]
    public void Diagnostic_IsCutToMax() =>
        Assert.Equal(100, CodexRedact.Diagnostic(new string('가', 300), 100).Length);

    [Fact]
    public void LegacyPreview_IsOmitted() =>
        Assert.Equal("[Legacy model-response diagnostic omitted: contained raw user content.]", CodexRedact.Redact("raw preview=user text"));
}
