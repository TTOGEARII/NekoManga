using System.Net;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>이 PC의 Ollama 찾기(OLLAMA_HOST 읽기·주소 후보·먼저 답하는 주소)와 [연결 확인]이 번역 요청을 보내기 직전에 알리는 것.
/// 네트워크는 안 씀: 모델 목록은 가짜 <see cref="IOllamaTags"/>, 번역 요청은 보내는 자리를 바꿔 끼움.</summary>
public class OllamaLocatorTests
{
    private const string Default = "http://localhost:11434/v1/chat/completions";

    /// <summary>답하는 주소만 모델을 주고 나머지는 연결 실패</summary>
    private sealed class Tags(params string[] alive) : IOllamaTags
    {
        public readonly List<string> Asked = [];
        public Task<IReadOnlyList<string>> ListAsync(string chatEndpoint, CancellationToken ct)
        {
            Asked.Add(chatEndpoint);
            if (!alive.Contains(chatEndpoint)) throw new HttpRequestException("refused");
            return Task.FromResult<IReadOnlyList<string>>(["gemma4:e4b"]);
        }
    }

    [Theory]
    [InlineData("127.0.0.1:11500", "http://127.0.0.1:11500/v1/chat/completions")]
    [InlineData("0.0.0.0", "http://127.0.0.1:11434/v1/chat/completions")]            // 모든 주소에서 듣는 서버는 이 PC 주소로 붙음
    [InlineData("0.0.0.0:8080", "http://127.0.0.1:8080/v1/chat/completions")]
    [InlineData(":11500", "http://127.0.0.1:11500/v1/chat/completions")]
    [InlineData("localhost", "http://localhost:11434/v1/chat/completions")]
    [InlineData(" 192.168.0.5:11434 ", "http://192.168.0.5:11434/v1/chat/completions")]
    [InlineData("http://192.168.0.5:11434/", "http://192.168.0.5:11434/v1/chat/completions")]
    [InlineData("http://box.example", "http://box.example:80/v1/chat/completions")]  // 앞머리를 적고 포트를 안 적으면 그 앞머리의 기본 포트 (Ollama와 같게)
    [InlineData("https://box.example", "https://box.example:443/v1/chat/completions")]
    [InlineData("[::]:11500", "http://127.0.0.1:11500/v1/chat/completions")]
    [InlineData("[::1]:11500", "http://[::1]:11500/v1/chat/completions")]
    public void EndpointOf_ReadsOllamaHost_TheWayOllamaDoes(string host, string endpoint)
    {
        Assert.Equal(endpoint, OllamaLocator.EndpointOf(host));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://box.example")]
    [InlineData("127.0.0.1:port")]
    [InlineData("127.0.0.1:0")]
    [InlineData("127.0.0.1:70000")]
    public void EndpointOf_UnreadableValue_IsNull(string? host)
    {
        Assert.Null(OllamaLocator.EndpointOf(host));
    }

    [Fact]
    public async Task Find_TheAddressInTheBoxAnswers_KeepsIt_WithoutAskingElsewhere()
    {
        var tags = new Tags("http://192.168.0.5:11434/v1/chat/completions");

        var found = await OllamaLocator.FindAsync(" http://192.168.0.5:11434/v1/chat/completions ", tags, "127.0.0.1:11500", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(("http://192.168.0.5:11434/v1/chat/completions", false), (found.Endpoint, found.Moved));
        Assert.Equal(["gemma4:e4b"], found.Models);
        Assert.Single(tags.Asked);   // 적어 둔 주소가 되면 다른 곳을 두드리지 않음
    }

    [Fact]
    public async Task Find_TheBoxIsDead_OllamaHostAnswers_MovesThere()
    {
        var tags = new Tags("http://127.0.0.1:11500/v1/chat/completions");

        var found = await OllamaLocator.FindAsync(Default, tags, "0.0.0.0:11500", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(("http://127.0.0.1:11500/v1/chat/completions", true), (found.Endpoint, found.Moved));
        // 적어 둔 주소 → OLLAMA_HOST의 주소 차례, 같은 주소는 두 번 안 물음
        Assert.Equal([Default, "http://127.0.0.1:11500/v1/chat/completions"], tags.Asked);
    }

    [Fact]
    public async Task Find_AWrongAddressInTheBox_FallsBackToTheDefaultPort()
    {
        var tags = new Tags(Default);

        var found = await OllamaLocator.FindAsync("http://localhost:1234/v1/chat/completions", tags, null, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal((Default, true), (found.Endpoint, found.Moved));
    }

    [Fact]
    public async Task Find_NothingAnswers_IsNull_AfterTryingEachPlaceOnce()
    {
        var tags = new Tags();

        Assert.Null(await OllamaLocator.FindAsync("not a url", tags, "127.0.0.1:11500", CancellationToken.None));
        Assert.Equal(tags.Asked.Count, tags.Asked.Distinct().Count());
        Assert.Contains(Default, tags.Asked);
        Assert.Contains("http://127.0.0.1:11500/v1/chat/completions", tags.Asked);
        Assert.DoesNotContain("not a url", tags.Asked);   // 주소 꼴이 아닌 것은 안 물음
    }

    [Fact]
    public async Task Find_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OllamaLocator.FindAsync(Default, new Tags(Default), null, cts.Token));
    }

    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local", null, true)]                                  // 설치기가 까는 자리
    [InlineData(null, @"C:\Windows;C:\tools\ollama", true)]                                  // PATH에 있는 것
    [InlineData(@"C:\Users\other\AppData\Local", @"C:\Windows;;C:\bin", false)]
    [InlineData(null, null, false)]
    public void IsInstalled_LooksWhereTheInstallerPutsIt_AndOnThePath(string? localAppData, string? path, bool installed)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Users\me\AppData\Local\Programs\Ollama\ollama.exe",
            @"C:\tools\ollama\ollama.exe",
        };

        Assert.Equal(installed, OllamaLocator.IsInstalled(files.Contains, localAppData, path));
    }

    [Fact]
    public async Task CheckLocal_SaysWhenItStartsAsking_OnlyForAnInstalledModel()
    {
        // 처음 묻는 모델은 Ollama가 올리느라 1분 넘게 걸림 — 창이 '모델을 올리는 중'으로 바꿔 보이게 번역 요청 직전에 알림
        var tags = new Tags(Default);
        var order = new List<string>();
        Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            order.Add("send");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"[1] 안녕"},"finish_reason":"stop"}]}""") });
        }

        var ok = await TranslatorCheck.LocalAsync(new AppSettings { OllamaModel = "gemma4:e4b" }, tags, CancellationToken.None, Send, () => order.Add("asking"));
        Assert.True(ok.Ok);
        Assert.Equal(["asking", "send"], order);

        order.Clear();
        var missing = await TranslatorCheck.LocalAsync(new AppSettings { OllamaModel = "missing:1b" }, tags, CancellationToken.None, Send, () => order.Add("asking"));
        Assert.False(missing.Ok);
        Assert.Empty(order);   // 없는 모델로는 묻지도 알리지도 않음
    }

    [Fact]
    public void OllamaProbe_WaitsLongEnoughForAColdModel()
    {
        // 기본 모델을 처음 올리는 데 이 PC에서 80초 — 90초 한도로는 느린 PC가 늘 '너무 늦다'로 끝남
        Assert.True(TranslatorFactory.OllamaProbeTimeout >= TimeSpan.FromMinutes(5));
        Assert.True(TranslatorFactory.OllamaProbeTimeout <= TranslatorFactory.OllamaTimeout);
    }
}
