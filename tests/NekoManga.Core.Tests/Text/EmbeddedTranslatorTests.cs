using NekoManga.Core.Engine;
using OpenCvSharp;
using static NekoManga.Core.Tests.TextTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>내장 번역 파이프라인의 정적 판정·뒷손질(EmbeddedTranslator) — 모델 없이 문자열과 합성 조각만으로 본다.</summary>
public class EmbeddedTranslatorTests
{
    private static TextBlockInfo LetteredAt(int x, int y, int w, int h, string source, int late = 0) =>
        new(x, y, x + w, y + h, source, "번역", 20, false, "#000000", Machine: "번역", Late: late);

    [Fact]
    public void LetteredAsFirstLook_ABlockFoundByTheSecondLook_IsNotMatchedByAFirstPassFragment()
    {
        // 다시 감지해 찾았던 글 기둥 안에 첫 감지의 작은 조각(하트 하나)이 있음: 조각이 그 블록의 원문으로 잡히면 기둥은 안 지워짐
        var column = LetteredAt(100, 100, 60, 300, "はいってるっ", LateBlocks.Found);
        var ordinary = LetteredAt(400, 100, 80, 200, "こんにちは");
        var fragment = new Rect(110, 350, 40, 40);

        Assert.Equal(0, EmbeddedTranslator.LetteredAs(fragment, "♡", [column, ordinary]));   // 가르지 않으면 조각이 기둥에 맞음
        Assert.Equal(-1, EmbeddedTranslator.LetteredAsFirstLook(fragment, "♡", [column, ordinary]));
        Assert.Equal(1, EmbeddedTranslator.LetteredAsFirstLook(new Rect(400, 100, 80, 200), "こんにちは", [column, ordinary]));
        // 그런 블록이 없으면 전과 같음
        Assert.Equal(0, EmbeddedTranslator.LetteredAsFirstLook(new Rect(400, 100, 80, 200), "こんにちは", [ordinary]));
    }

    [Fact]
    public void RestoreDrawn_InTwoSteps_EqualsOneStep()
    {
        // 표시된 효과음 둘(K·V)과 식자할 블록 하나(O): 둘 다 한 번에 되돌린 그림 = K를 먼저 되돌리고(V는 식자할 블록으로 보고) 나중에 V를 되돌린 그림
        // 늦은 단계가 목소리 꼴 블록(V)을 안 되돌려 두었다가 버릴 때 되돌려도 전과 같은 그림이 되는 근거
        using var original = SolidPage(400, 200);
        Rect k = new(40, 60, 60, 60), v = new(110, 60, 60, 60), o = new(180, 60, 60, 60);
        foreach (var r in new[] { k, v, o }) Cv2.Rectangle(original, r, Scalar.Black, -1);
        using var erased = original.Clone();
        // 지운 자리는 상자보다 6px 넓게 바뀜 (흰 테·LaMa 번짐)
        foreach (var r in new[] { k, v, o }) Cv2.Rectangle(erased, new Rect(r.X - 6, r.Y - 6, r.Width + 12, r.Height + 12), new Scalar(250, 250, 250), -1);
        using var once = erased.Clone();
        using var twice = erased.Clone();

        EmbeddedTranslator.RestoreDrawn(once, original, [k, v], [o], null);
        EmbeddedTranslator.RestoreDrawn(twice, original, [k], [v, o], null);
        EmbeddedTranslator.RestoreDrawn(twice, original, [v], [o], null);

        using var diff = new Mat();
        Cv2.Absdiff(once, twice, diff);
        using var flat = diff.Reshape(1);
        Assert.Equal(0, Cv2.CountNonZero(flat));
        Assert.Equal(0, once.At<Vec3b>(90, 140).Item0);       // V는 원문으로 돌아옴
        Assert.Equal(250, once.At<Vec3b>(90, 210).Item0);     // 식자할 블록 O는 지운 그대로
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // 늦은 블록 없는 그림도 못 지었을 때
    public void DropLate_PutsTheVoiceBack_AndTakesItOutOfTheRedraw(bool hasToday)
    {
        // 그림 위의 목소리 글(V)은 본 단계에서 지워지며 다시 그릴 자리에 들어감. 늦은 블록을 버려 원문으로 돌아가면 거기서도 빠져야 함
        // (안 빠지면 되돌아온 원문 위에 SDXL이 그림을 그려 글이 번역도 없이 사라짐)
        using var original = SolidPage(400, 200);
        Rect v = new(110, 60, 60, 60), o = new(260, 60, 60, 60);
        foreach (var r in new[] { v, o }) Cv2.Rectangle(original, r, Scalar.Black, -1);
        using var img = original.Clone();
        using var regen = new Mat(200, 400, MatType.CV_8UC1, Scalar.Black);
        foreach (var r in new[] { v, o })
        {
            Cv2.Rectangle(img, r, new Scalar(250, 250, 250), -1);
            Cv2.Rectangle(regen, r, Scalar.White, -1);
        }
        using var today = img.Clone();
        EmbeddedTranslator.RestoreDrawn(today, original, [v], [o], null);
        Cv2.Rectangle(img, new Rect(10, 10, 30, 30), new Scalar(99, 99, 99), -1);   // 늦은 블록이 지운 자리

        EmbeddedTranslator.DropLate(img, hasToday ? today : null, original, [v], [o], regen);

        Assert.Equal(0, img.At<Vec3b>(90, 140).Item0);        // 원문으로 돌아옴
        Assert.Equal(250, img.At<Vec3b>(90, 290).Item0);      // 식자할 블록은 지운 그대로
        if (hasToday) Assert.NotEqual(99, img.At<Vec3b>(20, 20).Item0);
        Assert.Equal(0, regen.At<byte>(90, 140));
        Assert.Equal(255, regen.At<byte>(90, 290));
    }

    /// <summary>부를 때마다 다음 답을 내는 가짜 LLM (다시 물으면 답이 달라질 수 있는 번역기)</summary>
    private sealed class AskedTwice(params IReadOnlyList<string>[] answers) : ITranslator
    {
        public int Calls;
        public bool AnswersVary => true;
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(answers[Math.Min(Calls, answers.Length) - 1]);
        }
    }

    [Fact]
    public async Task TranslateLateAsync_ALineThatFailsTheCheck_IsNotFilledByAnotherTranslator()
    {
        // 늦은 블록의 번역은 다른 번역기(Google)로 메우지 않음: 메운 답은 어차피 안 쓰고, 메우는 요청이 늘면 본 요청의 메우기가 막힐 수 있음
        var llm = new AskedTwice(["앗", "んっ"], ["앗", "んっ"]);
        var marks = new string[2];
        var tags = new bool[2];

        var result = await EmbeddedTranslator.TranslateLateAsync(llm, ["あっ", "んっ"], [new Rect(300, 100, 40, 80), new Rect(100, 100, 40, 80)],
            TranslateOptions.None, "ja", "ko", CancellationToken.None, marks, tags);

        Assert.Equal(2, llm.Calls);                       // 걸린 줄은 한 번 다시 물음 (본 요청과 같음)
        Assert.Equal("앗", result[0]);
        Assert.True(string.IsNullOrEmpty(marks[0]));
        Assert.Equal(ReviewMark.Failed, marks[1]);        // 메우지 않고 못 옮긴 줄로 남김
        Assert.False(LateBlocks.Usable(result[1], marks[1]));
    }

    [Fact]
    public void SpokenLines_LeaveOutSfxUntranslatedAndLateBlocks()
    {
        // 앞 쪽 문맥: 효과음·못 옮긴 줄은 전부터 안 넣음, 늦은 블록도 안 넣음 (뒤 쪽의 번역 요청이 전과 같게)
        var said = new TextBlockInfo(0, 0, 10, 10, "こんにちは", "안녕", 20, false, "#000000");
        var sfx = said with { SourceText = "ドン", Translation = "쾅", Sfx = true };
        var failed = said with { SourceText = "さよなら", Translation = "さよなら" };
        var late = said with { SourceText = "あっ", Translation = "앗", Late = LateBlocks.Voice };

        Assert.Equal([("こんにちは", "안녕")], EmbeddedTranslator.SpokenLines([said, sfx, failed, late]));
    }

    // ── 폭주한 번역문 억제 (2026-11-18: DeepSeek가 95자 원문 "あぁ、あぁ......あ、あああ…"를 32,772자 "아아아…"로 — GDI+ 32K 한계에 식자가 던졌다) ──

    [Fact]
    public void TameRunaway_RepeatedCharacterFlood_CollapsesRunsAndCapsLength()
    {
        var source = "あぁ、あぁ......あ、" + new string('あ', 80);   // 95자
        var tr = "'아아, 아아......아, " + new string('아', 32750);

        var tamed = EmbeddedTranslator.TameRunaway(tr, source);

        Assert.True(tamed.Length <= EmbeddedTranslator.RunawayRatio * source.Length, tamed.Length.ToString());
        Assert.StartsWith("'아아, 아아......아, ", tamed);
        Assert.DoesNotContain(new string('아', EmbeddedTranslator.MaxRepeat + 1), tamed);
        Assert.Contains(new string('아', EmbeddedTranslator.MaxRepeat), tamed);   // 늘인 소리는 남긴다 — 통째로 지우지 않는다
    }

    [Fact]
    public void TameRunaway_CyclingFlood_CappedByLength()
    {
        // 두 글자가 번갈아 되풀이되면 같은 글자 접기로는 안 줄어든다 — 길이 상한이 받는다
        var source = "あっあっ";
        var tr = string.Concat(Enumerable.Repeat("아앗", 20000));

        var tamed = EmbeddedTranslator.TameRunaway(tr, source);

        Assert.Equal(EmbeddedTranslator.RunawayMinChars, tamed.Length);   // 원문이 짧으면 최소 상한
    }

    [Theory]
    [InlineData("결국 해버렸네~", "とうとうしちゃったねぇ")]
    [InlineData("아아아아아아아아아아아아", "あああああ")]     // 상한 안이면 되풀이도 그대로(원문보다 길어도 4배 안)
    [InlineData("", "あ")]
    [InlineData("긴 번역문이지만 원문도 길다", "")]       // 원문이 비면 최소 상한만 — 짧은 글은 그대로
    public void TameRunaway_NormalTranslation_Unchanged(string tr, string source)
    {
        Assert.Equal(tr, EmbeddedTranslator.TameRunaway(tr, source));
    }

    // ── 효과음처럼 생긴 원문 (풍선 밖 판정과 같이 번역에서 뺀다) ──

    [Theory]
    [InlineData("あぁ、あぁ......あ、あああああああ", true)]   // 35p — 폭주한 원문(같은 글자 셋 넘게)
    [InlineData("はーーーーーー", true)]
    [InlineData("あ", true)]
    [InlineData("ぐっっ", true)]
    [InlineData("はーっ...", true)]
    [InlineData("〜〜〜〜〜〜", true)]
    [InlineData("", true)]
    [InlineData("はい", false)]            // 짧은 대사는 남긴다
    [InlineData("それを", false)]
    [InlineData("...じゃあ", false)]
    [InlineData("いや、", false)]          // 문장부호 = 대사
    [InlineData("どんなこと想像して?", false)]   // 한자 = 대사
    [InlineData("だめっこれムリっ", false)]
    [InlineData("キュンッキュンッ", false)]   // 알맹이가 셋 — 효과음이지만 번역해도 해롭지 않다
    // 늘인 소리가 섞인 대사(검수 2026-11-19): 문장부호가 있고 되풀이·채움 글자를 뺀 알맹이가 둘 이상이면 대사다 — 전에는 되풀이 셋에서 효과음으로 가 풍선 판정이 어긋나면 빠졌다
    [InlineData("いやだあああ！", false)]
    [InlineData("うわあああ！", false)]
    [InlineData("やめてえええ、お願い", false)]
    [InlineData("いやああああ…やめて！", false)]
    [InlineData("いやああああ", true)]       // 문장부호가 없는 늘인 소리는 그대로 효과음
    // 원문이 일본어가 아닐 때(설정의 원본 언어 ko·en): 한 글자 규칙은 가나에만 — 한 음절 대사 "네"·"I"는 효과음이 아니다. 같은 글자 되풀이는 언어와 상관없이 효과음
    [InlineData("네", false)]
    [InlineData("응…", false)]
    [InlineData("I", false)]
    [InlineData("아아아", true)]
    [InlineData("aaaaah", true)]
    public void LooksLikeSfx_RepeatsAndSingleSoundsOnly(string source, bool expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.LooksLikeSfx(source));
    }

    // 효과음 식자(시험 중, 2026-11-26): 풍선 밖 + 효과음 꼴인 블록만 SfxMode를 따른다 — Replace면 지우고 덮을 효과음, Keep이면 전처럼 뺀다
    [Theory]
    [InlineData(true, false, "Replace", true, BlockRole.Sfx)]
    [InlineData(true, false, "Keep", true, BlockRole.Drop)]
    [InlineData(true, true, "Replace", true, BlockRole.Dialogue)]    // 풍선 안이면 대사
    [InlineData(false, false, "Replace", true, BlockRole.Dialogue)]  // 효과음 꼴이 아니면 대사
    [InlineData(true, false, "Replace", false, BlockRole.Dialogue)]  // '전부 대사로'(TranslateBubbleOnly 끔)
    public void Decide_SfxOnlyWhenOutsideBubbleAndSoundLike_ModeChoosesReplaceOrDrop(bool looksSfx, bool inBubble, string mode, bool bubbleOnly, BlockRole expected)
    {
        var s = new AppSettings { SfxMode = mode, TranslateBubbleOnly = bubbleOnly };
        Assert.Equal(expected, EmbeddedTranslator.Decide(looksSfx, inBubble, s));
    }

    // 가시 풍선 속 신음(2026-12-01): 풍선 판정이 못 잡아도 흰 바탕 위면 번역기(효과음 표시)에 맡겨 대사로 — 번역기가 표시를 못 하면 전처럼 뺀다
    [Theory]
    [InlineData(true, "Keep", BlockRole.Dialogue)]
    [InlineData(false, "Keep", BlockRole.Drop)]
    [InlineData(true, "Replace", BlockRole.Sfx)]   // 효과음 식자는 그대로
    public void Decide_SoundLikeTextOnWhitePaper_GoesToTheTranslatorWhenItMarksSoundEffects(bool asksTranslator, string mode, BlockRole expected)
    {
        var s = new AppSettings { SfxMode = mode, TranslateBubbleOnly = true };
        Assert.Equal(expected, EmbeddedTranslator.Decide(true, false, s, asksTranslator));
    }

    // 번역기에 효과음 표시를 부탁하는 조건(marking)과 흰 바탕 글을 번역기에 맡기는 조건(asksSfx)은 한 곳에서 정함
    [Theory]
    [InlineData(true, "Keep", true, true)]
    [InlineData(true, "Keep", false, false)]     // Google·DeepL은 표시를 못 함
    [InlineData(true, "Replace", true, false)]   // 효과음 식자
    [InlineData(false, "Keep", true, false)]     // 풍선 밖도 대사처럼
    [InlineData(true, "Review", true, false)]    // Carrot 방식 — 번역기는 '대사처럼' 사본으로 돌아 표시를 안 부탁함
    public void MarksSfx_OnlyForLlmWhenOutsideSoundEffectsAreKept(bool bubbleOnly, string mode, bool llm, bool expected)
    {
        var s = new AppSettings { SfxMode = mode, TranslateBubbleOnly = bubbleOnly };
        Assert.Equal(expected, EmbeddedTranslator.MarksSfx(s, llm));
    }

    // 042쪽: 쪽 절반만 한 장식 글씨를 번역기에 맡겨 지우고 식자함 — 가시 풍선 속 신음 블록은 짧은 변이 쪽 짧은 변의 1할 안팎
    [Theory]
    [InlineData(168, 739, 67, 112, true)]
    [InlineData(1404, 1995, 572, 754, false)]
    [InlineData(407, 94, 1108, 1486, false)]
    public void SizedToAsk_OnlyBubbleSizedTextGoesToTheTranslator(int x, int y, int w, int h, bool expected) =>
        Assert.Equal(expected, EmbeddedTranslator.SizedToAsk(new Rect(x, y, w, h), 1970, 2880));

    // 톤 위 숨소리(049·088쪽 "ふー…"·"はー…"): 장음 기둥을 한 블록으로 합치자 글자 읽기가 한 글자만 읽어 효과음 꼴 + 풍선 밖이 됨 — 히라가나 한 소리는 숨소리
    [Theory]
    [InlineData("は", true)]
    [InlineData("ふー…", true)]
    [InlineData("はぁっ♡", true)]
    [InlineData("す〜♡", true)]
    [InlineData("ド", false)]       // 가타카나 한 소리는 효과음 조각
    [InlineData("ドキ", false)]
    [InlineData("あん", false)]     // 두 소리 (흰 바탕 규칙이 맡음)
    [InlineData("…", false)]
    public void BreathLike_OneHiraganaSoundOnly(string text, bool expected) =>
        Assert.Equal(expected, EmbeddedTranslator.BreathLike(text));

    [Theory]
    [InlineData("ふー…", 60, false, true)]     // 톤 위 작은 숨소리
    [InlineData("ふー…", 300, false, false)]   // 큰 글씨는 숨소리 규칙 밖 (효과음 조각일 수 있음)
    [InlineData("ドキ", 60, false, false)]
    [InlineData("ドキ", 60, true, true)]       // 흰 바탕 위 글은 전처럼 맡김
    [InlineData("ドキ", 900, true, false)]     // 쪽만 한 글씨는 안 맡김
    public void AsksTranslator_SmallBreathOrTextOnWhitePaper(string text, int side, bool onPaper, bool expected) =>
        Assert.Equal(expected, EmbeddedTranslator.AsksTranslator(text, new Rect(100, 100, side, side * 3), 1970, 2880, () => onPaper));

    [Fact]
    public void TameRunaway_DoesNotSplitSurrogatePair()
    {
        // 되풀이가 없는 글이어야 접기 단계를 지나 자르기 단계까지 온다(검수 2026-11-19: 'a'×59는 8자로 접혀 자르기를 타지 않았다) — 상한 자리(60째)가 서로게이트 쌍의 앞 글자
        var head = string.Concat(Enumerable.Range(0, EmbeddedTranslator.RunawayMinChars - 1).Select(i => (char)('a' + i % 26)));
        var tail = string.Concat(Enumerable.Range(0, 500).Select(i => (char)('A' + i % 26)));
        var tr = head + "😀" + tail;

        var tamed = EmbeddedTranslator.TameRunaway(tr, "");

        Assert.Equal(EmbeddedTranslator.RunawayMinChars - 1, tamed.Length);   // 쌍을 가르지 않으려고 한 글자 앞에서 잘랐다
        Assert.Equal(head, tamed);
        Assert.False(char.IsHighSurrogate(tamed[^1]));
    }

    [Theory]
    // 장음 기호·물결표는 가로 식자에서 긴 막대로 그려지므로 ~로 바꾼다
    [InlineData("또ー!?", "ko", "또~!?")]
    [InlineData("에〜", "ko", "에~")]
    [InlineData("에～", "en", "에~")]
    // 전각 느낌표·물음표는 반각으로
    [InlineData("뭐！？", "ko", "뭐!?")]
    // 가운뎃점·두 점 말줄임은 마침표로 — 가로 식자에서 점이 띄엄띄엄 그려진다
    [InlineData("그건・・・", "ko", "그건...")]
    [InlineData("음‥", "ko", "음..")]
    // 목표 언어가 비었거나 없어도 일본어가 아니므로 다듬는다
    [InlineData("또ー！", "", "또~!")]
    [InlineData("또ー！", null, "또~!")]
    // 다듬을 것이 없는 글·빈 글은 그대로
    [InlineData("안녕하세요. 반가워요!", "ko", "안녕하세요. 반가워요!")]
    [InlineData("", "ko", "")]
    public void PolishTranslation_NonJapaneseTarget_ReplacesMarksMeantForJapanese(string text, string? target, string expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.PolishTranslation(text, target!));
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("JA")]
    public void PolishTranslation_JapaneseTarget_LeavesTextAsIs(string target)
    {
        // 일본어로 옮길 때는 ー·！·・・・가 맞는 표기다 — 언어 코드의 대소문자와 상관없이 손대지 않는다
        const string text = "またー！？そう・・・〜‥";
        Assert.Equal(text, EmbeddedTranslator.PolishTranslation(text, target));
    }

    [Theory]
    [InlineData("그건・・・・")]
    [InlineData("그건・・・・・")]
    public void PolishTranslation_MiddleDotEllipsisLongerThanThree_LeavesNoMiddleDot(string text)
    {
        // 가운뎃점 말줄임은 가로 식자에서 점이 띄엄띄엄 그려진다 — 세 개보다 길게 이어져도 가운뎃점이 하나라도 남으면 같은 문제가 생긴다
        Assert.DoesNotContain("・", EmbeddedTranslator.PolishTranslation(text, "ko"));
    }

    [Theory]
    // 셋 이상 이어진 가운뎃점은 개수만큼 마침표로 — 세 개·여섯 개는 예전 결과 그대로다
    [InlineData("그건・・・", "그건...")]
    [InlineData("그건・・・・", "그건....")]
    [InlineData("그건・・・・・", "그건.....")]
    [InlineData("그건・・・・・・", "그건......")]
    [InlineData("음・・・・・・・ 그래・・・・", "음....... 그래....")]
    // 하나는 말줄임이 아니다 (열거의 가운뎃점)
    [InlineData("빨강・파랑", "빨강・파랑")]
    public void PolishTranslation_MiddleDotRun_BecomesSameNumberOfPeriods(string text, string expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.PolishTranslation(text, "ko"));
    }

    [Theory]
    // 중국어 조판은 전각 느낌표·물음표가 표준이다 — 목표 언어 코드가 어떤 꼴이든 그대로 둔다
    [InlineData("什么！？", "zh", "什么！？")]
    [InlineData("什么！？", "ZH", "什么！？")]
    [InlineData("什么！？", "zh-CN", "什么！？")]
    [InlineData("什么！？", "zh-TW", "什么！？")]
    [InlineData("什么！？", "zh-Hant", "什么！？")]
    // 일본어 장음 기호·가운뎃점 말줄임은 중국어로 옮길 때도 바꾼다 — 다만 반각 ~·마침표가 아니라 중국어의 전각 물결표·줄임표로
    [InlineData("又ー！？", "zh", "又～！？")]
    [InlineData("那个・・・・", "zh", "那个……")]
    // 한국어·영어는 예전처럼 반각으로
    [InlineData("什么！？", "ko", "什么!?")]
    [InlineData("What！？", "en", "What!?")]
    public void PolishTranslation_ChineseTarget_KeepsFullWidthExclamationAndQuestionMarks(string text, string target, string expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.PolishTranslation(text, target));
    }

    [Theory]
    // 바꾸기마다 중국어 목표에서 어떻게 되는지 — 중국어 조판은 전각 부호가 표준이다
    // ① 장음 기호 ー: 중국어 글자가 아니다 → 전각 물결표
    [InlineData("啊ー", "啊～")]
    // ② 일본어 물결표 〜(U+301C) → 중국어가 쓰는 ～(U+FF5E)로 모은다
    [InlineData("诶〜", "诶～")]
    // ③ 전각 물결표 ～(U+FF5E)는 맞는 표기 — 반각 ~로 바꾸지 않는다
    [InlineData("好～", "好～")]
    // ④ 전각 느낌표·물음표는 그대로
    [InlineData("真的！？", "真的！？")]
    // ⑤ 가운뎃점 말줄임 → 여섯 점 줄임표 ……(U+2026 둘). 여섯 개까지는 하나, 그보다 길면 여섯 개마다 하나 더
    [InlineData("那个・・・", "那个……")]
    [InlineData("那个・・・・・・", "那个……")]
    [InlineData("那个・・・・・・・", "那个…………")]
    [InlineData("嗯・・・ 是吗・・・・", "嗯…… 是吗……")]
    // 가운뎃점 하나·둘은 말줄임이 아니다 (한국어와 같은 기준 — 열거의 가운뎃점일 수 있다)
    [InlineData("红・蓝", "红・蓝")]
    // ⑥ 두 점 줄임표 ‥ → … (둘이 이어지면 표준 줄임표 ……)
    [InlineData("嗯‥", "嗯…")]
    [InlineData("嗯‥‥", "嗯……")]
    // 이 함수가 원래 손대지 않는 전각 부호·전각 공백·줄임표·반각 부호는 중국어에서도 그대로다 (반각 물결표 ~만 아래 시험대로 ～가 된다)
    [InlineData("你好，世界。「真的」：（是）；『对』、嗯　好……", "你好，世界。「真的」：（是）；『对』、嗯　好……")]
    [InlineData("OK 好的!?...", "OK 好的!?...")]
    [InlineData("", "")]
    public void PolishTranslation_ChineseTarget_EachReplacementFollowsChineseTypography(string text, string expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.PolishTranslation(text, "zh"));
    }

    [Theory]
    // LLM 프롬프트는 늘인 소리를 반각 ~로 쓰라고 하고 뒷손질은 ー·〜를 전각 ～로 바꾼다 — 반각을 그대로 두면 한 쪽에 두 표기가 섞였다
    [InlineData("啊~ 啊ー 啊〜 啊～", "啊～ 啊～ 啊～ 啊～")]
    [InlineData("啊~", "啊～")]
    [InlineData("啊~~~", "啊～～～")]
    [InlineData("好~!", "好～!")]
    [InlineData("~啊", "～啊")]
    [InlineData("~", "～")]
    [InlineData("诶~ー", "诶～～")]
    // 로마자 뒤라도 글 끝·공백·문장부호 앞이면 늘인 소리다
    [InlineData("OK~ 好的", "OK～ 好的")]
    [InlineData("Hi~", "Hi～")]
    [InlineData("3~", "3～")]
    // 한자 뒤에 로마자가 오는 것은 범위가 아니다
    [InlineData("啊~OK", "啊～OK")]
    // 이어진 ~~는 숫자 사이라도 범위 표시가 아니다
    [InlineData("1~~2", "1～～2")]
    // 띄어 쓴 범위는 ～가 된다(중국어에서는 범위도 ～로 쓴다)
    [InlineData("1 ~ 2", "1 ～ 2")]
    public void PolishTranslation_ChineseTarget_HalfWidthTildeForStretchedSound_BecomesFullWidth(string text, string expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.PolishTranslation(text, "zh"));
        Assert.Equal(expected, EmbeddedTranslator.PolishTranslation(expected, "zh"));   // 한 번 더 해도 같다
    }

    [Theory]
    // 늘인 소리가 아닌 것이 분명한 ~는 그대로 둔다: 하나짜리 ~ 바로 뒤가 숫자(범위·어림), 또는 앞뒤가 모두 로마자·숫자
    [InlineData("1~2")]
    [InlineData("10~20个")]
    [InlineData("~10")]
    [InlineData("约~10个")]
    [InlineData("１~２")]
    [InlineData("A~Z")]
    [InlineData("v1~v2")]
    [InlineData("3~A")]
    public void PolishTranslation_ChineseTarget_HalfWidthTildeAsRangeOrApproximation_IsKept(string text)
    {
        Assert.Equal(text, EmbeddedTranslator.PolishTranslation(text, "zh"));
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("")]
    public void PolishTranslation_NonChineseTarget_HalfWidthTildeStaysHalfWidth(string target)
    {
        // 한국어·영어는 예전 그대로 반각 ~다 — 중국어용 바꾸기가 새어 나오지 않는다
        Assert.Equal("아~ OK~ 1~2 ~10 또~~", EmbeddedTranslator.PolishTranslation("아~ OK~ 1~2 ~10 또ー～", target));
    }

    [Theory]
    // 중국어를 가리키는 코드는 어떤 꼴이든 같은 결과를 낸다 — 구분자 -·_, 지역·문자 꼬리표, 대소문자, ISO 639-2/3 세 글자 코드
    [InlineData("zh")]
    [InlineData("ZH")]
    [InlineData("zh-CN")]
    [InlineData("zh-cn")]
    [InlineData("ZH-CN")]
    [InlineData("zh_CN")]
    [InlineData("zh_cn")]
    [InlineData("zh-TW")]
    [InlineData("zh_TW")]
    [InlineData("zh-HK")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("zh-Hans-CN")]
    [InlineData("zh_Hant_TW")]
    [InlineData("zho")]
    [InlineData("ZHO")]
    [InlineData("chi")]
    [InlineData("cmn")]
    [InlineData("cmn-Hans")]
    [InlineData(" zh ")]
    public void PolishTranslation_AnyChineseCode_PolishesAsChinese(string target)
    {
        Assert.Equal("又～！？那个…… 嗯…", EmbeddedTranslator.PolishTranslation("又ー！？那个・・・ 嗯‥", target));
    }

    [Theory]
    // 한국어·영어·그 밖의 언어·빈 코드는 예전 그대로 반각으로 — 중국어처럼 보이지만 아닌 코드(zha 좡어, zu 줄루어)도 여기다
    [InlineData("ko")]
    [InlineData("KO")]
    [InlineData("ko-KR")]
    [InlineData("kor")]
    [InlineData("en")]
    [InlineData("en-US")]
    [InlineData("en_GB")]
    [InlineData("eng")]
    [InlineData("fr")]
    [InlineData("zha")]
    [InlineData("zu")]
    [InlineData("z")]
    [InlineData("chinese")]
    [InlineData("")]
    [InlineData(null)]
    public void PolishTranslation_NonChineseNonJapaneseCode_PolishesToHalfWidthAsBefore(string? target)
    {
        Assert.Equal("또~~~!? 그건.... 음..", EmbeddedTranslator.PolishTranslation("또ー〜～！？ 그건・・・・ 음‥", target!));
    }

    [Theory]
    // 일본어를 가리키는 코드는 꼴이 달라도 손대지 않는다 — ja-JP를 일본어로 못 알아보면 "ラーメン"이 "ラ~メン"이 된다
    [InlineData("ja-JP")]
    [InlineData("ja_JP")]
    [InlineData("JA-jp")]
    [InlineData("jpn")]
    [InlineData("JPN")]
    public void PolishTranslation_JapaneseCodeVariants_LeaveTextAsIs(string target)
    {
        const string text = "ラーメン！？そう・・・〜‥";
        Assert.Equal(text, EmbeddedTranslator.PolishTranslation(text, target));
    }

    [Theory]
    // 글자가 있을 수 없는 조각: 비었거나, 한 가지 색이거나, 검은 쪽의 옅은 노이즈뿐
    [InlineData("empty", true)]
    [InlineData("white", true)]
    [InlineData("black-with-faint-noise", true)]
    [InlineData("gray-single-channel", true)]
    // 획이 있는 조각은 밝기가 크게 흩어진다 — 흰 바탕의 검은 글자, 검은 바탕의 흰 글자, 회색조(1채널) 조각 모두
    [InlineData("black-glyphs-on-white", false)]
    [InlineData("white-glyphs-on-black", false)]
    [InlineData("glyphs-single-channel", false)]
    public void IsFlatCrop_UniformOrStrokedCrop_FlatOnlyWithoutStrokes(string kind, bool expectedFlat)
    {
        using var crop = MakeCrop(kind);
        Assert.Equal(expectedFlat, EmbeddedTranslator.IsFlatCrop(crop));
    }

    private static Mat MakeCrop(string kind)
    {
        switch (kind)
        {
            case "empty":
                return new Mat();
            case "white":
                return new Mat(60, 80, MatType.CV_8UC3, Scalar.White);
            case "black-with-faint-noise":
            {
                // 밝기 0과 4가 바둑판으로 섞인 검은 조각 (표준편차 2)
                var m = new Mat(60, 80, MatType.CV_8UC3, Scalar.Black);
                for (int y = 0; y < 60; y++)
                    for (int x = y % 2; x < 80; x += 2)
                        m.Set(y, x, new Vec3b(4, 4, 4));
                return m;
            }
            case "gray-single-channel":
                return new Mat(60, 80, MatType.CV_8UC1, new Scalar(128));
            case "black-glyphs-on-white":
            {
                var m = new Mat(60, 80, MatType.CV_8UC3, Scalar.White);
                DrawGlyphs(m, null, 8, 10, 3, 2);
                return m;
            }
            case "white-glyphs-on-black":
            {
                var m = new Mat(60, 80, MatType.CV_8UC3, Scalar.Black);
                DrawGlyphs(m, null, 8, 10, 3, 2, ink: 255);
                return m;
            }
            case "glyphs-single-channel":
            {
                var m = new Mat(60, 80, MatType.CV_8UC1, new Scalar(255));
                DrawGlyphs(m, null, 8, 10, 3, 2);
                return m;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    [Theory]
    // 일본어: 가나(반각 가타카나 포함)·한자
    [InlineData("こんにちは", "ja", true)]
    [InlineData("カタカナ", "ja", true)]
    [InlineData("ｶﾀｶﾅ", "ja", true)]
    [InlineData("漢字", "ja", true)]
    [InlineData("ええっ!?", "JA", true)]
    // 영문 손글씨·환각: 가나가 한 글자 섞여도 절반이 안 되면 원문이 아니다 (문서 주석의 'Ekゅ')
    [InlineData("END", "ja", false)]
    [InlineData("Ekゅ", "ja", false)]
    [InlineData("あEND", "ja", false)]
    // 정확히 절반이면 받아들인다 ("절반 이상")
    [InlineData("あいEN", "ja", true)]
    // 문장부호·공백·숫자만 있으면 번역할 글이 없다
    [InlineData("！？…　", "ja", false)]
    [InlineData("123", "ja", false)]
    [InlineData("", "ja", false)]
    // 한국어는 한글·한자, 중국어는 한자만
    [InlineData("안녕하세요", "ko", true)]
    [InlineData("漢字", "ko", true)]
    [InlineData("こんにちは", "ko", false)]
    [InlineData("你好", "zh", true)]
    [InlineData("你好", "zh-TW", true)]
    [InlineData("こんにちは", "zh", false)]
    // 언어 코드의 꼴이 달라도 같은 판정이다 (번역문 뒷손질과 같은 LangCode) — 예전에는 zh·zh-cn·zh-tw 말고는 '그 밖의 언어'로 떨어져 가나도 받았다
    [InlineData("你好", "ZH-CN", true)]
    [InlineData("你好", "zh_CN", true)]
    [InlineData("你好", "zh-Hant", true)]
    [InlineData("你好", "zho", true)]
    [InlineData("こんにちは", "zh-Hant", false)]
    [InlineData("こんにちは", "zh_CN", false)]
    [InlineData("こんにちは", "chi", false)]
    [InlineData("こんにちは", "ja-JP", true)]
    [InlineData("END", "ja-JP", false)]
    [InlineData("END", "jpn", false)]
    [InlineData("안녕하세요", "ko-KR", true)]
    [InlineData("こんにちは", "ko_KR", false)]
    // 그 밖의 언어(또는 언어 코드 없음)는 문자(Letter)면 된다
    [InlineData("Hello", "en", true)]
    [InlineData("12345", "en", false)]
    [InlineData("Hello", null, true)]
    public void LooksLikeSource_MixedScripts_TrueWhenHalfOrMoreLettersAreSourceScript(string text, string? lang, bool expected)
    {
        Assert.Equal(expected, EmbeddedTranslator.LooksLikeSource(text, lang!));
    }
}
