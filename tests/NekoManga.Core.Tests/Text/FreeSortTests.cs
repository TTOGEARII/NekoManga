using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>무료 서비스를 빠른 차례로 놓기 — 차례 규칙 표, 아직 안 잰 줄 고르기, 연결 확인이 걸린 시간을 남기는지.</summary>
public class FreeSortTests
{
    private static FreeLlmService Row(string id, bool on = true, string key = "k") => new() { Id = id, Enabled = on, ApiKey = id == "Google" ? "" : key };

    private static Dictionary<string, (bool Ok, double Seconds)> Checks(params (string Id, bool Ok, double Seconds)[] rows) =>
        rows.ToDictionary(r => r.Id, r => (r.Ok, r.Seconds));

    [Fact]
    public void SortBySpeed_FastestFirst_ThenFailed_ThenDisabled_GoogleLast()
    {
        FreeServiceList list = [Row("Google"), Row("OpenRouter"), Row("Gemini", on: false), Row("Groq"), Row("Nvidia")];
        var checks = Checks(("OpenRouter", true, 3.8), ("Groq", true, 0.7), ("Nvidia", false, 0.2), ("Google", true, 0.1));

        var sorted = FreeLlmCatalog.SortBySpeed(list, checks);

        // 실패한 NVIDIA는 빨리 실패했어도 성공한 줄 뒤, 꺼 둔 Gemini는 그 뒤, Google 번역은 재서 빨랐어도 맨 끝
        Assert.Equal(["Groq", "OpenRouter", "Nvidia", "Gemini", "Google"], sorted.Select(f => f.Id));
        Assert.Equal(5, list.Count);
        Assert.Equal("Google", list[0].Id);   // 넘긴 목록은 그대로
    }

    [Fact]
    public void SortBySpeed_TiesAndUntimedRows_KeepTheirCurrentOrder()
    {
        FreeServiceList list = [Row("Nvidia"), Row("Gemini"), Row("OpenRouter"), Row("Groq"), Row("Google")];

        // 같은 시간이면 지금 차례
        Assert.Equal(["Nvidia", "Gemini", "OpenRouter", "Groq", "Google"],
            FreeLlmCatalog.SortBySpeed(list, Checks(("Nvidia", true, 1), ("Gemini", true, 1), ("OpenRouter", true, 1), ("Groq", true, 1))).Select(f => f.Id));
        // 잰 것이 없으면 아무것도 안 바뀜
        Assert.Equal(["Nvidia", "Gemini", "OpenRouter", "Groq", "Google"], FreeLlmCatalog.SortBySpeed(list, Checks()).Select(f => f.Id));
        // 안 잰 줄(켜 둠)은 실패한 줄과 같은 묶음, 지금 차례대로
        Assert.Equal(["Groq", "Nvidia", "Gemini", "OpenRouter", "Google"],
            FreeLlmCatalog.SortBySpeed(list, Checks(("Groq", true, 2), ("Gemini", false, 0))).Select(f => f.Id));
    }

    [Fact]
    public void SortBySpeed_DisabledRows_StayBehind_EvenWithAGoodTiming_AndGoogleIsLastEvenWhenOff()
    {
        FreeServiceList list = [Row("Google", on: false), Row("Gemini", on: false), Row("Groq", on: false), Row("Nvidia")];

        var sorted = FreeLlmCatalog.SortBySpeed(list, Checks(("Groq", true, 0.1), ("Nvidia", true, 5)));

        Assert.Equal(["Nvidia", "Gemini", "Groq", "Google"], sorted.Select(f => f.Id));
    }

    [Fact]
    public void Untimed_AreEnabledLlmRowsWithAKey_ThatHaveNoResultYet()
    {
        FreeServiceList list = [Row("Groq"), Row("Nvidia", key: ""), Row("Gemini", on: false), Row("OpenRouter"), Row("Google")];

        Assert.Equal(["Groq", "OpenRouter"], FreeLlmCatalog.Untimed(list, Checks()).Select(f => f.Id));
        Assert.Equal(["OpenRouter"], FreeLlmCatalog.Untimed(list, Checks(("Groq", false, 0))).Select(f => f.Id));   // 실패한 결과도 잰 것
        Assert.Empty(FreeLlmCatalog.Untimed(list, Checks(("Groq", true, 1), ("OpenRouter", true, 2))));
    }

    [Fact]
    public void Catalog_FreshOrder_IsGroqNvidiaGeminiOpenRouterGoogle()
    {
        Assert.Equal(["Groq", "Nvidia", "Gemini", "OpenRouter", "Google"], new AppSettings().FreeServices.Select(f => f.Id));
    }

    [Fact]
    public async Task Check_RecordsHowLongTheRequestTook()
    {
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;
        var groq = s.FreeServices.Single(f => f.Id == "Groq");
        groq.Enabled = true; groq.ApiKey = "k";
        async Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c)
        {
            await Task.Delay(60, c);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "[1] 안녕" }, finish_reason = "stop" } } })),
            };
        }

        var line = Assert.Single(await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send));

        Assert.True(line.Ok);
        Assert.InRange(line.Seconds, 0.04, 30);   // 너무 이르지만 않으면 됨
        // 키가 없어 안 물은 줄은 시간이 없음
        groq.ApiKey = "";
        Assert.Equal(0, Assert.Single(await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send)).Seconds);
    }

    [Theory]
    [InlineData(0.71, "✔ 번역 응답 확인 · 0.7초")]
    [InlineData(33.26, "✔ 번역 응답 확인 · 33.3초")]
    public void RowText_ShowsTheSeconds_OnlyForASuccess(double seconds, string text)
    {
        Assert.Equal(text, TranslatorCheck.RowText(new("Groq", "Groq", true, "m", "번역 응답 확인", seconds)));
        Assert.Equal("✖ 키 오류", TranslatorCheck.RowText(new("Groq", "Groq", false, "m", "키 오류", seconds)));
        Assert.Equal("✔ 번역 응답 확인", TranslatorCheck.RowText(new("Groq", "Groq", true, "m", "번역 응답 확인")));
    }
}
