using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>대사 ChatGPT 번역기(<see cref="ChatGptTranslator"/>) — 쪽 그림이 붙은 대사만 묻고, 못 받은 쪽은 감싼 번역기로, 한도·잇단 실패면 작업에서 끔.
/// 세션은 가짜(<see cref="IDialogueCodex"/>)로 바꿔 본다 (Codex·네트워크는 안 씀).</summary>
public class ChatGptTranslatorTests
{
    /// <summary>가짜 세션: 받은 요청을 적어 두고 준비한 답을 차례대로 줌 (준비한 답이 없으면 줄마다 '챗n')</summary>
    private sealed class FakeCodex : IDialogueCodex
    {
        public readonly List<DialogueTurn> Turns = [];
        public readonly Queue<Func<CancellationToken, Task<string>>> Next = new();
        public bool Disposed;

        public IReadOnlyList<string> StartWarnings { get; set; } = [];

        public Task<string> AskDialogueAsync(DialogueTurn turn, CancellationToken ct)
        {
            Turns.Add(turn);
            int count = turn.Schema["properties"]!["lines"]!["minItems"]!.GetValue<int>();
            return Next.Count > 0 ? Next.Dequeue()(ct) : Task.FromResult(Answer([.. Enumerable.Range(1, count).Select(n => $"챗{n}")]));
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return default;
        }
    }

    /// <summary>감싼 번역기 대역: 받은 부름을 적고 줄마다 '안:원문'으로 답함 (Answers를 주면 그 답)</summary>
    private sealed class Inner : ITranslator, ITranslationReport
    {
        public readonly List<(IReadOnlyList<string> Texts, TranslateOptions? Options)> Calls = [];
        public string? Report;
        public bool Varies;
        public Func<IReadOnlyList<string>, IReadOnlyList<string>>? Answers;

        public bool AnswersVary => Varies;

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        {
            Calls.Add((texts, null));
            return Task.FromResult(Answers?.Invoke(texts) ?? [.. texts.Select(t => "안:" + t)]);
        }

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
        {
            Calls.Add((texts, options));
            return Task.FromResult(Answers?.Invoke(texts) ?? [.. texts.Select(t => "안:" + t)]);
        }

        public string? Summary() => Report;
        public bool NeedsALook { get; set; }
        public Action<string>? Notify { get; set; }
    }

    /// <summary>가짜 Google: 받은 요청 수를 세고 늘 같은 번역 하나로 답함</summary>
    private sealed class GoogleReply(string translation) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var body = "[[[" + JsonSerializer.Serialize(translation) + ",\"一\",null,null,1]],null,\"ja\"]";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    private readonly FakeCodex _codex = new();
    private readonly Inner _inner = new();
    private readonly List<string> _notes = [];
    private int _starts;

    private static string Answer(string[] ko, int[]? sound = null, string memo = "{\"scene\":\"\",\"terms\":[],\"voices\":[]}") =>
        "{\"lines\":[" + string.Join(",", ko.Select((k, i) => $"{{\"id\":\"{i + 1}\",\"who\":\"\",\"read\":\"\",\"ko\":{JsonSerializer.Serialize(k)},\"kind\":\"{(sound?.Contains(i + 1) == true ? "sound" : "speech")}\"}}"))
        + "],\"memo\":" + memo + "}";

    private static Func<CancellationToken, Task<string>> Says(string answer) => _ => Task.FromResult(answer);
    private static Func<CancellationToken, Task<string>> Throws(Exception ex) => _ => Task.FromException<string>(ex);
    private static Func<CancellationToken, Task<string>> Hangs() => async ct => { await Task.Delay(Timeout.Infinite, ct); return ""; };

    /// <summary>시험할 번역기를 만듦. 세션은 늘 대역으로 엶 (진짜 세션을 여는 자리가 시험에 남으면 안 됨 — 진짜 로그인으로 요청이 나감)</summary>
    /// <param name="inner">감싼 번역기 (없으면 받은 부름을 적는 대역)</param>
    private ChatGptTranslator Make(Action<AppSettings>? edit = null, Func<AppSettings, CancellationToken, Task<IDialogueCodex>>? start = null, TimeSpan? limit = null, ITranslator? inner = null)
    {
        var s = new AppSettings { TranslateDialogueChatGpt = true };
        edit?.Invoke(s);
        start ??= (_, _) => Task.FromResult<IDialogueCodex>(_codex);
        var t = Assert.IsType<ChatGptTranslator>(ChatGptTranslator.For(s, inner ?? _inner, (st, ct) => { _starts++; return start(st, ct); }));
        t.Notify = _notes.Add;
        if (limit is { } l) t.TurnLimit = l;
        return t;
    }

    /// <summary>세션을 못 여는 자리 (감싼 번역기만 답하게)</summary>
    private static Task<IDialogueCodex> NoSession(AppSettings s, CancellationToken ct) => Task.FromException<IDialogueCodex>(new CodexException("로그인 없음"));

    /// <summary>쪽 그림이 붙은 대사 요청의 옵션 (원고 1000×1500을 그대로 보냄, 줄마다 상자 하나)</summary>
    private static TranslateOptions Page(int lines, bool markSfx = false) => new([], [], Sfx: false)
    {
        Scan = [1, 2, 3],
        ScanSize = (1000, 1500),
        PageSize = (1000, 1500),
        Boxes = [.. Enumerable.Range(0, lines).Select(i => new Rect(100 * i, 200 * i, 50, 60))],
        MarkSfx = markSfx,
    };

    private static Task<IReadOnlyList<string>> Ask(ChatGptTranslator t, string[] texts, TranslateOptions? o = null, CancellationToken ct = default) =>
        t.TranslateAsync(texts, "ja", "ko", o ?? Page(texts.Length), ct);

    [Fact]
    public void For_SettingOff_ReturnsTheInnerTranslatorItself()
    {
        // 끄면 감싸지 않음: 지금 번역기 그대로
        Assert.Same(_inner, ChatGptTranslator.For(new AppSettings(), _inner));
    }

    [Fact]
    public async Task Translate_DialogueWithScan_AsksChatGptAndReturnsItsLines()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["안녕", "응"])));

        var got = await Ask(t, ["おはよう", "うん"]);

        Assert.Equal(["안녕", "응"], got);
        Assert.Empty(_inner.Calls);
        var turn = Assert.Single(_codex.Turns);
        Assert.Equal(DialoguePrompt.SystemText(TranslateGuide.Default), turn.SystemText);
        Assert.Equal([1, 2, 3], turn.PageJpeg);
        Assert.Equal("Image 1 is the full page, 1000x1500 px. Each \"box\" below is [x1, y1, x2, y2] in its pixels.", turn.ImageNote);
        Assert.Equal("Lines to translate, in reading order:\n[{\"id\":\"1\",\"jp\":\"おはよう\",\"box\":[0,0,50,60]},{\"id\":\"2\",\"jp\":\"うん\",\"box\":[100,200,150,260]}]", turn.User);
        Assert.Equal("low", turn.Effort);
    }

    [Fact]
    public async Task Translate_SfxRequest_GoesToTheInnerTranslator()
    {
        var t = Make();
        var o = Page(1) with { Sfx = true };

        var got = await Ask(t, ["ドン"], o);

        Assert.Equal(["안:ドン"], got);
        Assert.Same(o, Assert.Single(_inner.Calls).Options);
        Assert.Equal(0, _starts);
    }

    [Fact]
    public async Task Translate_NoScan_GoesToTheInnerTranslator()
    {
        // 쪽 그림을 안 받은 대사 쪽(더 안 묻는 작업·원고를 못 쓴 쪽)은 감싼 번역기로
        var t = Make();
        var o = Page(1) with { Scan = null };

        var got = await Ask(t, ["あっ"], o);

        Assert.Equal(["안:あっ"], got);
        Assert.Same(o, Assert.Single(_inner.Calls).Options);
        Assert.Equal(0, _starts);
        Assert.Equal("대사 번역: ChatGPT 0쪽 · 고른 번역기 1쪽", t.Summary());
    }

    [Fact]
    public async Task Translate_NoBoxes_GoesToTheInnerTranslator_AndIsNotCountedAsAPage()
    {
        // 블록 상자 없이 온 요청(늦게 넣는 블록)은 대사 쪽으로 안 셈
        var t = Make();
        var o = Page(1) with { Boxes = null };

        var got = await Ask(t, ["あっ"], o);

        Assert.Equal(["안:あっ"], got);
        Assert.Equal(0, _starts);
        Assert.Null(t.Summary());
    }

    [Fact]
    public async Task Translate_BoxesDoNotMatchTheLines_GoesToTheInnerTranslator()
    {
        var t = Make();

        var got = await Ask(t, ["一", "二"], Page(1));

        Assert.Equal(["안:一", "안:二"], got);
        Assert.Equal(0, _starts);
    }

    [Fact]
    public async Task Translate_WithoutOptions_GoesToTheInnerTranslator()
    {
        var t = Make();

        var got = await t.TranslateAsync(["一"], "ja", "ko", CancellationToken.None);

        Assert.Equal(["안:一"], got);
        Assert.Null(Assert.Single(_inner.Calls).Options);
    }


    [Fact]
    public async Task Translate_NoLines_GoesToTheInnerTranslator()
    {
        var t = Make();

        var got = await t.TranslateAsync([], "ja", "ko", Page(0), CancellationToken.None);

        Assert.Empty(got);
        Assert.Equal(0, _starts);
    }

    [Fact]
    public async Task Translate_SoundLineWithMarkSfx_TaggedForTheCaller()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["안녕", "쾅"], sound: [2])));

        var got = await Ask(t, ["おはよう", "ドン"], Page(2, markSfx: true));

        Assert.Equal("안녕", got[0]);
        // 있는 길(효과음 표시 떼기)이 그대로 알아봄
        Assert.Equal("쾅", LlmTranslator.StripSfxTag(got[1], out bool marked));
        Assert.True(marked);
        LlmTranslator.StripSfxTag(got[0], out bool speech);
        Assert.False(speech);
    }

    [Fact]
    public async Task Translate_SoundLineWithoutMarkSfx_NotTagged()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["안녕", "쾅"], sound: [2])));

        var got = await Ask(t, ["おはよう", "ドン"]);

        Assert.Equal(["안녕", "쾅"], got);
    }

    [Fact]
    public async Task Translate_UnusableAnswer_ThisPageFromTheInner_NextPageAsksAgain()
    {
        var t = Make();
        _codex.Next.Enqueue(Says("I'm sorry, but I can't help with that."));
        var first = Page(1);

        var one = await Ask(t, ["一"], first);
        var two = await Ask(t, ["二"]);

        Assert.Equal(["안:一"], one);
        Assert.Same(first, Assert.Single(_inner.Calls).Options);
        Assert.Equal(["챗1"], two);
        Assert.Equal(2, _codex.Turns.Count);
    }

    [Fact]
    public async Task Translate_UnusableAnswersInARow_KeepAsking()
    {
        // 거절은 서버가 살아 있다는 뜻이라 잇단 실패로 안 셈
        var t = Make();
        for (int i = 0; i < 3; i++) _codex.Next.Enqueue(Says("거절"));

        for (int i = 0; i < 4; i++) await Ask(t, [$"쪽{i}"]);

        Assert.Equal(4, _codex.Turns.Count);
    }



    // ── 답 꼴은 지키면서 줄 안에 거절을 적은 답 (진짜 계정에서 본 꼴: "번역 불가", "…번역할 수 없어요") ──

    [Fact]
    public async Task Translate_SomeLinesDeclined_ThoseLinesComeFromTheInner()
    {
        // 못 옮긴다는 말이나 빈 줄을 말풍선에 넣지 않음: 그 줄만 고른 번역기의 것으로
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["좋아", "번역 불가", ""])));
        var page = Page(3);

        var got = await Ask(t, ["一", "二", "三"], page);

        Assert.Equal(["좋아", "안:二", "안:三"], got);
        var call = Assert.Single(_inner.Calls);
        Assert.Equal(["一", "二", "三"], call.Texts);
        Assert.Same(page, call.Options);
        Assert.Contains("2줄", Assert.Single(_notes));
        Assert.Equal("대사 번역: ChatGPT 0쪽 · ChatGPT가 일부만 옮긴 쪽 1쪽 · 고른 번역기 0쪽", t.Summary());
    }

    [Fact]
    public async Task Translate_EveryLineDeclinedInWords_ThisPageFromTheInner()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["이 내용은 번역할 수 없어요", "번역 불가"],
            memo: "{\"scene\":\"거절한 쪽의 요약\",\"terms\":[],\"voices\":[]}")));

        var one = await Ask(t, ["一", "二"]);
        await Ask(t, ["三"]);

        Assert.Equal(["안:一", "안:二"], one);
        Assert.Equal("대사 번역: ChatGPT 1쪽 · 고른 번역기 1쪽", t.Summary());
        // 통째로 거절한 쪽의 메모는 안 쌓음
        Assert.DoesNotContain("거절한 쪽의 요약", _codex.Turns[1].User);
    }

    [Fact]
    public async Task Translate_SomeLinesDeclined_TheRestStillFeedsTheNextPage()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["좋아", ""], memo: "{\"scene\":\"둘이 이야기한다\",\"terms\":[],\"voices\":[]}")));

        await Ask(t, ["一", "二"]);
        await Ask(t, ["三"]);

        Assert.Contains("- 둘이 이야기한다", _codex.Turns[1].User);
    }

    [Fact]
    public async Task Translate_SomeLinesDeclined_InnerAnswersAnotherNumberOfLines_ItsAnswerAsIs()
    {
        // 줄 수가 안 맞으면 어느 줄이 어느 줄인지 모름: 섞지 않고 감싼 번역기의 답 그대로 (부르는 쪽이 다룸)
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["좋아", ""])));
        _inner.Answers = _ => ["한 줄뿐"];

        var got = await Ask(t, ["一", "二"]);

        Assert.Equal(["한 줄뿐"], got);
    }

    [Fact]
    public async Task Checked_SomeLinesDeclined_ChatGptIsNotAskedAgain()
    {
        // 거절한 줄을 ChatGPT에 또 묻지 않음 (감싼 번역기가 메운 쪽은 감싼 번역기의 규칙으로만 검사)
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["좋아", "번역 불가"])));
        _inner.Answers = ts => [.. ts.Select(_ => "메운 줄")];

        var got = await EmbeddedTranslator.TranslateCheckedAsync(t, ["一", "二"], Page(2), "ja", "ko", CancellationToken.None, new Inner());

        Assert.Equal(["좋아", "메운 줄"], got);
        Assert.Single(_codex.Turns);
        Assert.Single(_inner.Calls);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Translate_UsageLimitOrExpiredLogin_RestOfTheJobFromTheInner(bool limit, bool expired)
    {
        var t = Make();
        _codex.Next.Enqueue(Throws(new CodexException("한도나 만료", "turn/completed", authExpired: expired, usageLimit: limit)));

        var one = await Ask(t, ["一"]);
        var two = await Ask(t, ["二"]);

        Assert.Equal(["안:一"], one);
        Assert.Equal(["안:二"], two);
        Assert.Single(_codex.Turns);
        Assert.Contains("한도나 만료", Assert.Single(_notes));
        Assert.Equal($"대사 번역: ChatGPT 0쪽 · 고른 번역기 2쪽 ({(limit ? "사용 한도" : "로그인 만료")})", t.Summary());
    }

    [Fact]
    public async Task Translate_TwoFailuresInARow_StopsAsking()
    {
        var t = Make();
        _codex.Next.Enqueue(Throws(new CodexException("턴 실패 하나")));
        _codex.Next.Enqueue(Throws(new IOException("통로가 끊김")));

        for (int i = 0; i < 4; i++) Assert.Equal([$"안:쪽{i}"], await Ask(t, [$"쪽{i}"]));

        Assert.Equal(2, _codex.Turns.Count);
        Assert.Contains("통로가 끊김", _notes[^1]);
    }

    [Fact]
    public async Task Translate_FailureThenSuccess_KeepsAsking()
    {
        var t = Make();
        _codex.Next.Enqueue(Throws(new CodexException("실패")));
        _codex.Next.Enqueue(Says(Answer(["됨"])));
        _codex.Next.Enqueue(Throws(new CodexException("또 실패")));

        for (int i = 0; i < 4; i++) await Ask(t, [$"쪽{i}"]);

        // 사이에 성공이 끼면 잇단 실패가 아님
        Assert.Equal(4, _codex.Turns.Count);
    }


    [Fact]
    public async Task Translate_TurnsBlockedForTheirContent_KeepAsking()
    {
        // 내용 때문에 막힌 턴은 거절: 그 쪽만 넘기고 잇단 실패로 안 셈
        var t = Make();
        for (int i = 0; i < 3; i++)
            _codex.Next.Enqueue(Throws(new CodexException("Codex 요청이 실패했다냥: Your request was flagged as potentially violating our usage policy.", "turn/completed")));

        for (int i = 0; i < 4; i++) Assert.Equal(i < 3 ? $"안:쪽{i}" : "챗1", (await Ask(t, [$"쪽{i}"]))[0]);

        Assert.Equal(4, _codex.Turns.Count);
    }


    [Fact]
    public async Task Translate_EmptyAnswersInARow_KeepAsking()
    {
        // 빈 답은 거절: 그 쪽만 넘기고 잇단 실패로 안 셈
        var t = Make();
        for (int i = 0; i < 3; i++) _codex.Next.Enqueue(Throws(new CodexException("Codex가 빈 답을 돌려줬다냥.", "turn/completed", emptyAnswer: true)));

        for (int i = 0; i < 4; i++) await Ask(t, [$"쪽{i}"]);

        Assert.Equal(4, _codex.Turns.Count);
    }

    [Fact]
    public async Task Translate_BlockedTurnBetweenTwoFailures_TheFailuresAreNotInARow()
    {
        var t = Make();
        _codex.Next.Enqueue(Throws(new CodexException("턴 실패")));
        _codex.Next.Enqueue(Throws(new CodexException("blocked by the content policy")));
        _codex.Next.Enqueue(Throws(new CodexException("또 턴 실패")));

        for (int i = 0; i < 4; i++) await Ask(t, [$"쪽{i}"]);

        Assert.Equal(4, _codex.Turns.Count);
    }

    [Fact]
    public async Task Translate_Cancelled_ThrowsWithoutAskingTheInner()
    {
        var t = Make();
        _codex.Next.Enqueue(Hangs());
        using var cts = new CancellationTokenSource();

        var asking = Ask(t, ["一"], ct: cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        Assert.Empty(_inner.Calls);
    }

    [Fact(Timeout = 20_000)]
    public async Task Translate_TurnOverTheLimit_ThisPageFromTheInner()
    {
        var t = Make(limit: TimeSpan.FromMilliseconds(50));
        _codex.Next.Enqueue(Hangs());

        var one = await Ask(t, ["一"]);
        var two = await Ask(t, ["二"]);

        Assert.Equal(["안:一"], one);
        // 한 번 넘긴 것으로는 안 끔
        Assert.Equal(["챗1"], two);
    }

    [Fact]
    public async Task Translate_SendMaskOn_AsksAllTheSame()
    {
        // 보내기 전 가리기는 효과음·제목·그림 속 글에만 씀 (사용자 결정 — 전에는 대사를 한 쪽도 안 보내면서 알아보기 어려웠음)
        var t = Make(s => s.SfxSendMask = true);
        Assert.True(t.Asking);

        Assert.Equal(["챗1"], await Ask(t, ["一"]));

        Assert.Equal(1, _starts);
        Assert.Empty(_notes);
        Assert.Equal("대사 번역: ChatGPT 1쪽 · 고른 번역기 0쪽", t.Summary());
        Assert.False(t.NeedsALook);
    }

    [Theory]
    [InlineData("zh", "ko")]
    [InlineData("ja", "en")]
    [InlineData("ja", "ja")]
    public async Task Translate_NotJapaneseToKorean_GoesToTheInner(string source, string target)
    {
        var t = Make();

        var got = await t.TranslateAsync(["一"], source, target, Page(1), CancellationToken.None);

        Assert.Equal(["안:一"], got);
        Assert.Equal(0, _starts);
        Assert.Single(_notes);
        Assert.Equal("대사 번역: ChatGPT 0쪽 · 고른 번역기 1쪽 (일본어 → 한국어만)", t.Summary());
    }

    [Fact]
    public async Task Translate_RegionalLanguageCodes_StillJapaneseToKorean()
    {
        var t = Make();

        var got = await t.TranslateAsync(["一"], "ja-JP", "ko-KR", Page(1), CancellationToken.None);

        Assert.Equal(["챗1"], got);
    }

    [Fact]
    public async Task Translate_SessionStartFails_RestOfTheJobFromTheInner()
    {
        var t = Make(start: (_, _) => Task.FromException<IDialogueCodex>(new CodexException("ChatGPT 로그인이 필요하다냥.")));

        var one = await Ask(t, ["一"]);
        var two = await Ask(t, ["二"]);

        Assert.Equal(["안:一"], one);
        Assert.Equal(["안:二"], two);
        // 다시 띄워 보지 않음
        Assert.Equal(1, _starts);
        Assert.Contains("ChatGPT 로그인이 필요하다냥.", Assert.Single(_notes));
    }

    [Fact]
    public async Task Translate_SessionStartCancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        var t = Make(start: async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return _codex; });

        var asking = Ask(t, ["一"], ct: cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        Assert.Empty(_inner.Calls);
    }

    [Fact]
    public async Task Translate_SecondPage_CarriesTermsVoicesAndScene()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["유키, 안녕"],
            memo: "{\"scene\":\"유키가 교실에 들어온다\",\"terms\":[{\"src\":\"ユキ\",\"ko\":\"유키\",\"note\":\"주인공\"}],\"voices\":[{\"who\":\"유키\",\"voice\":\"반말, 밝음\"}]}")));

        await Ask(t, ["ユキ、おはよう"]);
        await Ask(t, ["うん"]);

        Assert.StartsWith("Glossary (use exactly these Korean forms):\n- ユキ => 유키 (주인공)\n\n"
            + "Voices so far (keep each character speaking the same way):\n- 유키: 반말, 밝음\n\n"
            + "Story so far (earlier pages, oldest first):\n- 유키가 교실에 들어온다\n\n", _codex.Turns[1].User);
    }

    [Fact]
    public async Task Translate_UserGuide_ComesBeforeWhatTheJobLearned()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["유키"], memo: "{\"scene\":\"\",\"terms\":[{\"src\":\"ユキ\",\"ko\":\"유키\",\"note\":\"\"}],\"voices\":[{\"who\":\"유키\",\"voice\":\"반말\"}]}")));
        var o = new TranslateOptions([("魔王", "마왕")], [("おはよう", "안녕")], Sfx: false)
        {
            Guide = new TranslateGuide("Natural", "Natural", "학생 말투로", [("아리", "존댓말")]),
            Scan = [1], ScanSize = (1000, 1500), PageSize = (1000, 1500), Boxes = [new Rect(0, 0, 1, 1)],
        };

        await Ask(t, ["ユキ"], o);
        await Ask(t, ["二"], o);

        Assert.Equal(DialoguePrompt.SystemText(o.Guide), _codex.Turns[1].SystemText);
        Assert.StartsWith("Notes for this work (from the user — follow them):\n학생 말투로\n\n"
            + "Glossary (use exactly these Korean forms):\n- 魔王 => 마왕\n- ユキ => 유키\n\n"
            + "Voices so far (keep each character speaking the same way):\n- 아리: 존댓말\n- 유키: 반말\n\n"
            + "Previous lines, already translated", _codex.Turns[1].User);
        Assert.Contains("\nおはよう => 안녕\n", _codex.Turns[1].User);
    }

    [Fact]
    public async Task Translate_CarryContextOff_SendsNothingLearned()
    {
        var t = Make(s => s.TranslateCarryContext = false);
        _codex.Next.Enqueue(Says(Answer(["유키"], memo: "{\"scene\":\"교실\",\"terms\":[{\"src\":\"ユキ\",\"ko\":\"유키\",\"note\":\"\"}],\"voices\":[{\"who\":\"유키\",\"voice\":\"반말\"}]}")));

        await Ask(t, ["ユキ"]);
        await Ask(t, ["二"]);

        Assert.StartsWith("Lines to translate, in reading order:", _codex.Turns[1].User);
    }

    [Fact]
    public async Task Translate_LargePage_BoxesScaledToTheSentImage()
    {
        var t = Make();
        var o = Page(2) with { PageSize = (2000, 3000) };

        await Ask(t, ["一", "二"], o);

        Assert.EndsWith("[{\"id\":\"1\",\"jp\":\"一\",\"box\":[0,0,25,30]},{\"id\":\"2\",\"jp\":\"二\",\"box\":[50,100,75,130]}]", _codex.Turns[0].User);
    }

    [Fact]
    public async Task Summary_CountsPagesByEngineAndTheReason()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["하나"])));
        _codex.Next.Enqueue(Says(Answer(["둘"])));
        _codex.Next.Enqueue(Throws(new CodexException("한도", usageLimit: true)));

        for (int i = 0; i < 4; i++) await Ask(t, [$"쪽{i}"]);

        Assert.Equal("대사 번역: ChatGPT 2쪽 · 고른 번역기 2쪽 (사용 한도)", t.Summary());
    }

    [Fact]
    public async Task Summary_SamePageAskedTwice_CountedOnce()
    {
        var t = Make();

        await Ask(t, ["一"]);
        await Ask(t, ["一"]);

        Assert.Equal("대사 번역: ChatGPT 1쪽 · 고른 번역기 0쪽", t.Summary());
    }

    [Fact]
    public async Task Summary_InnerHasItsOwn_BothJoined()
    {
        var t = Make();
        _inner.Report = "무료 번역: 가 3줄";

        await Ask(t, ["一"]);

        Assert.Equal("대사 번역: ChatGPT 1쪽 · 고른 번역기 0쪽 · 무료 번역: 가 3줄", t.Summary());
    }

    [Fact]
    public void Summary_NoDialoguePages_OnlyTheInnerOne()
    {
        var t = Make();
        Assert.Null(t.Summary());

        _inner.Report = "무료 번역: 가 3줄";

        Assert.Equal("무료 번역: 가 3줄", t.Summary());
    }

    [Fact]
    public async Task Dispose_ClosesTheSession()
    {
        var t = Make();
        await Ask(t, ["一"]);

        await t.DisposeAsync();

        Assert.True(_codex.Disposed);
    }

    [Fact]
    public async Task Dispose_NeverStarted_DoesNothing()
    {
        var t = Make();

        await t.DisposeAsync();

        Assert.False(_codex.Disposed);
        Assert.Equal(0, _starts);
    }


    [Fact]
    public async Task Translate_AfterDispose_GoesToTheInnerWithoutOpeningASession()
    {
        // 닫은 뒤에 온 요청이 아무도 안 닫을 세션을 열면 안 됨
        var t = Make();
        await t.DisposeAsync();

        var got = await Ask(t, ["一"]);

        Assert.Equal(["안:一"], got);
        Assert.Equal(0, _starts);
        Assert.False(t.Asking);
    }

    [Fact]
    public async Task Dispose_WhileTheSessionIsStillOpening_ClosesItWhenItArrives()
    {
        var opening = new TaskCompletionSource<IDialogueCodex>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = Make(start: (_, _) => opening.Task);
        var asking = Ask(t, ["一"]);

        await t.DisposeAsync();
        opening.SetResult(_codex);

        Assert.Equal(["안:一"], await asking);
        Assert.True(_codex.Disposed);
        Assert.Empty(_codex.Turns);
    }

    [Fact]
    public async Task Asking_TrueUntilTheJobStopsAsking()
    {
        var t = Make();
        Assert.True(t.Asking);
        _codex.Next.Enqueue(Throws(new CodexException("한도", usageLimit: true)));

        await Ask(t, ["一"]);

        Assert.False(t.Asking);
    }

    [Fact]
    public async Task Translate_UserCharacter_WinsOverWhatTheJobLearnedForTheSameName()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["가"], memo: "{\"scene\":\"\",\"terms\":[],\"voices\":[{\"who\":\"유키\",\"voice\":\"반말\"},{\"who\":\"미카\",\"voice\":\"반말\"}]}")));
        var o = Page(1) with { Guide = new TranslateGuide("Keep", "Natural", "", [("유키", "늘 존댓말")]) };

        await Ask(t, ["一"], o);
        await Ask(t, ["二"], o);

        Assert.StartsWith("Voices so far (keep each character speaking the same way):\n- 유키: 늘 존댓말\n- 미카: 반말\n\n", _codex.Turns[1].User);
    }

    [Fact]
    public async Task Translate_SessionStartWarnings_AreNotified()
    {
        var t = Make();
        _codex.StartWarnings = ["고른 모델이 목록에 없다냥"];

        await Ask(t, ["一"]);
        await Ask(t, ["二"]);

        Assert.Equal(["고른 모델이 목록에 없다냥"], _notes);
    }

    [Fact]
    public async Task Summary_APageWithoutItsPicture_CountsForTheInner_AndIsWorthALook()
    {
        var t = Make();
        Assert.False(t.NeedsALook);

        await Ask(t, ["一"], Page(1) with { Scan = null });

        Assert.Equal("대사 번역: ChatGPT 0쪽 · 고른 번역기 1쪽", t.Summary());
        Assert.True(t.NeedsALook);
    }

    [Fact]
    public async Task NeedsALook_FollowsTheInner_EvenWhenChatGptDidEveryPage()
    {
        var t = Make();
        await Ask(t, ["一"]);
        Assert.False(t.NeedsALook);

        _inner.NeedsALook = true;

        Assert.True(t.NeedsALook);
    }

    [Theory]
    [InlineData("no session", true)]     // 로그인이 없음·만료·한도 — 계정 카드에서 고침
    [InlineData("refused", true)]        // ChatGPT가 거절한 쪽
    [InlineData("language", false)]      // 언어는 번역 탭에서 고침
    [InlineData("inner", false)]         // 고른 번역기 쪽의 일
    [InlineData("fine", false)]
    public async Task AtChatGpt_SaysWhoseTroubleItIs(string what, bool atChatGpt)
    {
        ITranslationReport t = Make(start: what == "no session" ? NoSession : null);
        if (what == "refused") _codex.Next.Enqueue(Says("거절한다"));
        _inner.NeedsALook = what == "inner";

        await ((ChatGptTranslator)t).TranslateAsync(["一"], what == "language" ? "zh" : "ja", "ko", Page(1), CancellationToken.None);

        Assert.Equal(what != "fine", t.NeedsALook);
        Assert.Equal(atChatGpt, t.AtChatGpt);
    }

    [Fact]
    public async Task Summary_SessionStartFailed_CarriesTheDetail()
    {
        var t = Make(start: (_, _) => Task.FromException<IDialogueCodex>(new CodexException("ChatGPT 로그인이 필요하다냥.")));

        await Ask(t, ["一"]);

        Assert.Equal("대사 번역: ChatGPT 0쪽 · 고른 번역기 1쪽 (ChatGPT를 못 씀: ChatGPT 로그인이 필요하다냥.)", t.Summary());
    }

    [Fact(Timeout = 20_000)]
    public async Task Translate_TwoTimeoutsInARow_StopAsking_AndTheNoticeSaysTimedOut()
    {
        var t = Make(limit: TimeSpan.FromMilliseconds(50));
        _codex.Next.Enqueue(Hangs());
        _codex.Next.Enqueue(Hangs());

        for (int i = 0; i < 3; i++) await Ask(t, [$"쪽{i}"]);

        Assert.Equal(2, _codex.Turns.Count);
        Assert.Contains("시간 초과", _notes[^1]);
        Assert.Equal("대사 번역: ChatGPT 0쪽 · 고른 번역기 3쪽 (요청 실패: 시간 초과)", t.Summary());
    }

    [Fact(Timeout = 20_000)]
    public async Task Translate_CancelledWhileTheSessionFailsWithSomethingElse_StillThrowsCancelled()
    {
        // 멈춘 뒤에 통로가 끊긴 오류로 끝나도 감싼 번역기로 넘기지 않음
        var t = Make();
        _codex.Next.Enqueue(async ct =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { }
            throw new CodexException("통로가 끊김");
        });
        using var cts = new CancellationTokenSource();

        var asking = Ask(t, ["一"], ct: cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        Assert.Empty(_inner.Calls);
    }

    [Fact]
    public async Task Translate_DumpPathSet_WritesWhatWasSentAndAnswered()
    {
        using var dir = new TempDir();
        var t = Make();
        t.DumpPath = dir.At("dump.txt");
        _codex.Next.Enqueue(Says(Answer(["안녕"])));

        await Ask(t, ["おはよう"]);

        var dump = File.ReadAllText(t.DumpPath);
        Assert.Contains("--- system\n" + DialoguePrompt.SystemText(TranslateGuide.Default), dump);
        Assert.Contains("--- user\nLines to translate, in reading order:", dump);
        Assert.Contains("--- answer\n{\"lines\":[", dump);
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Translate_DumpPathSet_FailedTurn_WritesWhyItFailed(bool limit)
    {
        using var dir = new TempDir();
        var t = Make();
        t.DumpPath = dir.At("dump.txt");
        _codex.Next.Enqueue(Throws(new CodexException("턴이 실패함", usageLimit: limit)));

        await Ask(t, ["おはよう"]);

        Assert.Contains("--- answer\n턴이 실패함\n", File.ReadAllText(t.DumpPath));
    }

    [Fact]
    public void Notify_ReachesARotatingInnerToo()
    {
        var rotating = new RotatingTranslator([]);
        var t = Make(inner: rotating);
        var seen = new List<string>();

        t.Notify = seen.Add;
        rotating.Notify!("서비스를 뺐다냥");

        Assert.Equal(["서비스를 뺐다냥"], seen);
    }

    [Fact]
    public void AnswersVary_True()
    {
        // 걸린 줄이 있으면 있는 길이 쪽을 한 번 더 묻게
        Assert.True(Make().AnswersVary);
    }


    // ── 줄 검사(있는 길)를 거칠 때: 감싼 번역기가 답한 요청은 감싼 번역기만 쓸 때와 같아야 함 ──

    [Fact]
    public async Task Checked_InnerAnswered_NeverVaries_BadLineIsNotAskedAgain()
    {
        // 답이 안 바뀌는 번역기에 같은 쪽을 또 묻지 않음 (걸린 줄은 전처럼 메우기로)
        var t = Make(start: NoSession);
        _inner.Answers = ts => [.. ts.Select((_, i) => i == 1 ? "あ" : "좋아")];
        var fill = new Inner { Answers = ts => [.. ts.Select(_ => "메움")] };

        var got = await EmbeddedTranslator.TranslateCheckedAsync(t, ["一", "二"], Page(2), "ja", "ko", CancellationToken.None, fill);

        Assert.Single(_inner.Calls);
        Assert.Equal(["좋아", "메움"], got);
        Assert.Equal(["二"], Assert.Single(fill.Calls).Texts);
    }

    [Fact]
    public async Task Checked_GoogleInnerAnswered_BadLineIsNotSentToGoogleAgain()
    {
        // Google의 답이 걸린 줄을 Google로 다시 묻거나 메우지 않음 (감싼 번역기가 Google이어도)
        var reply = new GoogleReply("あ");
        var t = Make(start: NoSession, inner: new GoogleTranslator(reply));
        var fill = new Inner();
        var marks = new string[1];

        await EmbeddedTranslator.TranslateCheckedAsync(t, ["一"], Page(1), "ja", "ko", CancellationToken.None, fill, marks);

        Assert.Equal(1, reply.Requests);
        Assert.Empty(fill.Calls);
        Assert.Equal(ReviewMark.Failed, marks[0]);
    }

    [Fact]
    public async Task Checked_ChatGptAnsweredWithABadLine_AsksChatGptOnceMore()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["좋아", "あ"])));
        _codex.Next.Enqueue(Says(Answer(["다른 답", "둘째"])));

        var got = await EmbeddedTranslator.TranslateCheckedAsync(t, ["一", "二"], Page(2), "ja", "ko", CancellationToken.None, new Inner());

        // 통과한 줄은 처음 답 그대로, 걸린 줄만 다시 온 답으로
        Assert.Equal(["좋아", "둘째"], got);
        Assert.Equal(2, _codex.Turns.Count);
        Assert.Empty(_inner.Calls);
    }

    [Fact]
    public async Task Checked_ChatGptDidNotDeliver_TheSecondAskGoesToTheInnerOnly()
    {
        // 방금 답을 못 준 쪽을 ChatGPT에 또 묻지 않음
        var t = Make();
        _codex.Next.Enqueue(Says("거절"));
        _inner.Varies = true;
        int asked = 0;
        _inner.Answers = ts => [.. ts.Select((_, i) => i == 1 && asked++ == 0 ? "あ" : "좋아")];

        var got = await EmbeddedTranslator.TranslateCheckedAsync(t, ["一", "二"], Page(2), "ja", "ko", CancellationToken.None, new Inner());

        Assert.Equal(["좋아", "좋아"], got);
        Assert.Single(_codex.Turns);
        Assert.Equal(2, _inner.Calls.Count);
    }

    [Fact]
    public async Task Checked_SoundLineFromChatGpt_ReachesTheCallersSoundFlags()
    {
        var t = Make();
        _codex.Next.Enqueue(Says(Answer(["안녕", "쾅"], sound: [2])));
        var tags = new bool[2];

        var got = await EmbeddedTranslator.TranslateCheckedAsync(t, ["おはよう", "ドン"], Page(2, markSfx: true), "ja", "ko", CancellationToken.None, new Inner(), sfxTags: tags);

        Assert.Equal(["안녕", "쾅"], got);
        Assert.Equal([false, true], tags);
    }
}
