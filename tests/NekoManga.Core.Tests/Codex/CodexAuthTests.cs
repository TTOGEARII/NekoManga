using System.Text.Json;
using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>Codex 로그인 만료 알아보기 (CodexAuth) — Carrot codexAuthentication 정규식</summary>
public class CodexAuthTests
{
    [Theory]
    [InlineData("Your access token could not be refreshed because your refresh token was revoked. Please log out and sign in again.")]
    [InlineData("refresh token has already been used")]
    [InlineData("REFRESH TOKEN HAS EXPIRED")]
    [InlineData("error: refresh_token_reused")]
    [InlineData("refresh_token_expired")]
    [InlineData("Authentication token is expired")]
    [InlineData("authentication token has expired")]
    public void Expired_IsRecognized(string text) => Assert.True(CodexAuth.IsExpired(text));

    [Theory]
    [InlineData("Unable to refresh model catalog: network timeout")]
    [InlineData("You've hit your usage limit.")]
    [InlineData("")]
    public void OtherErrors_AreNotExpired(string text) => Assert.False(CodexAuth.IsExpired(text));

    [Theory]
    [InlineData("https://auth.openai.com/oauth/authorize?client_id=x")]
    [InlineData("https://chatgpt.com/auth/login")]
    [InlineData("https://OPENAI.COM/x")]
    public void LoginUrl_Allowed(string url) => Assert.Null(CodexAuth.CheckLoginUrl(url));

    [Theory]
    [InlineData("http://auth.openai.com/oauth")]     // https만
    [InlineData("https://openai.com.evil.com/x")]    // 끝 일치가 아님
    [InlineData("https://evilopenai.com/x")]
    [InlineData("https://evil.com/?openai.com")]
    [InlineData("not a url")]
    [InlineData("")]
    public void LoginUrl_Rejected(string url) => Assert.NotNull(CodexAuth.CheckLoginUrl(url));

    [Fact]
    public void Models_DropHiddenAndUnknownEfforts_KeepDefaultIfSupported()
    {
        // Carrot codexAccountIpc normalizeModels: 숨김 뺌·아는 강도만·기본 강도는 남았으면 그것, 아니면 첫 것·강도가 없으면 뺌
        using var doc = JsonDocument.Parse("""
            [{"id":"a","displayName":"A","hidden":false,"defaultReasoningEffort":"minimal","supportedReasoningEfforts":[{"reasoningEffort":"minimal"},{"reasoningEffort":"high"},{"reasoningEffort":"low"}],"isDefault":true},
             {"id":"b","hidden":false,"supportedReasoningEfforts":[{"reasoningEffort":"medium"},{"reasoningEffort":"ultra"}]},
             {"id":"c","hidden":true,"supportedReasoningEfforts":[{"reasoningEffort":"low"}]},
             {"id":"d","hidden":false,"supportedReasoningEfforts":[{"reasoningEffort":"persistent"}]}]
            """);

        var models = CodexAuth.NormalizeModels(doc.RootElement.EnumerateArray());

        Assert.Equal(new[] { "a", "b" }, models.Select(m => m.Id));
        Assert.Equal(new[] { "high", "low" }, models[0].Efforts);
        Assert.Equal("high", models[0].DefaultEffort);       // minimal은 모르는 강도 → 첫 것
        Assert.True(models[0].IsDefault);
        Assert.Equal("b", models[1].DisplayName);             // 이름 없으면 id
        Assert.Equal("medium", models[1].DefaultEffort);      // 기본 강도가 없으면 medium
    }

    [Fact]
    public void ExpiredMessage_PointsToTheAccountCard()
    {
        Assert.Contains("다시 로그인", CodexAuth.ExpiredMessage);
        Assert.Contains("ChatGPT 계정", CodexAuth.ExpiredMessage);
    }
}
