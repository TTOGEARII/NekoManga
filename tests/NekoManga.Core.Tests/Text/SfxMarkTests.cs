using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>번역기(DeepSeek·Grok)가 소리 글씨 줄에 붙이는 &lt;SFX&gt; 표시 — 풍선 밖이면 원문 그대로 둠 (2026-12-01 사용자 "대사랑 효과음이랑 구별해서 처리해줄수는없나?").
/// 크기·둘레 색·내장 사전으로는 효과음과 말풍선 안 대사(풍선 판정이 놓친 것)를 못 갈라 낱말 뜻을 아는 번역기에 맡김. 네트워크 없이 지시문·답 처리·되돌리기만 봄</summary>
public class SfxMarkTests
{
    /// <summary>가짜 번역기 — answer(보낸 글, 몇 번째 부름)로 답함</summary>
    private sealed class Fake(Func<IReadOnlyList<string>, int, IReadOnlyList<string>> answer, bool vary = false) : ITranslator
    {
        public int Calls;
        public bool AnswersVary => vary;
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct) =>
            Task.FromResult(answer(texts, Calls++));
    }

    private static readonly TranslateOptions Marked = new([], [], false) { MarkSfx = true };
    private static Fake Empty() => new((texts, _) => texts.Select(_ => "").ToList());

    // ── 지시문 ──

    [Fact]
    public void Prompt_MarkSfx_AsksToMarkSoundEffectsButNeverVoices()
    {
        var p = LlmTranslator.BuildSystemPrompt("Japanese", "Korean", Marked);

        Assert.Contains("<SFX>", p);
        Assert.Contains("never <SFX>", p);
    }

    [Fact]
    public void Prompt_WithoutMarkSfx_HasNoMark() =>
        Assert.DoesNotContain("<SFX>", LlmTranslator.BuildSystemPrompt("Japanese", "Korean", new TranslateOptions([], [], false)));

    [Fact]
    public void Prompt_SoundEffectRequest_HasNoMark() =>
        // 효과음 지시문(지우고 덮기)은 따로 — 표시를 안 부탁함
        Assert.DoesNotContain("<SFX>", LlmTranslator.BuildSystemPrompt("Japanese", "Korean", new TranslateOptions([], [], true) { MarkSfx = true }));

    // ── 답의 표시 떼기 ──

    [Theory]
    [InlineData("<SFX> 쾅", "쾅", true)]
    [InlineData("<SFX>쾅", "쾅", true)]
    [InlineData("＜SFX＞ 쾅", "쾅", true)]
    [InlineData("[SFX] 쾅", "쾅", true)]
    [InlineData("【SFX】쾅", "쾅", true)]
    [InlineData("<sfx> 쾅", "쾅", true)]
    [InlineData("<SFX> <12,34> 쾅", "쾅", true)]   // 풍선 자리 꼬리표를 따라 적은 답
    [InlineData("쾅", "쾅", false)]
    [InlineData("SFX라는 말", "SFX라는 말", false)]
    public void StripSfxTag_TakesTheMarkOff(string answer, string text, bool marked)
    {
        Assert.Equal(text, LlmTranslator.StripSfxTag(answer, out bool m));
        Assert.Equal(marked, m);
    }

    // ── 검증·다시 묻기 ──

    [Fact]
    public async Task Checked_MarkedAnswer_IsStrippedAndReported()
    {
        var tags = new bool[2];

        var result = await EmbeddedTranslator.TranslateCheckedAsync(new Fake((_, _) => ["<SFX> 쾅", "가자"]), ["ドン", "行こう"], Marked, "ja", "ko", CancellationToken.None, Empty(), sfxTags: tags);

        Assert.Equal(["쾅", "가자"], result);
        Assert.Equal([true, false], tags);
    }

    [Fact]
    public async Task Checked_NotAskedToMark_LeavesTheAnswerAlone()
    {
        // 표시를 안 부탁했으면 답을 손대지 않음 (지금 동작 그대로)
        var tags = new bool[1];

        var result = await EmbeddedTranslator.TranslateCheckedAsync(new Fake((_, _) => ["<SFX> 쾅"]), ["ドン"], new TranslateOptions([], [], false), "ja", "ko", CancellationToken.None, Empty(), sfxTags: tags);

        Assert.Equal(["<SFX> 쾅"], result);
        Assert.Equal([false], tags);
    }

    [Fact]
    public async Task Checked_ReaskedLine_TakesTheMarkOfTheNewAnswer()
    {
        // 첫 답이 검증에 걸려(가나가 남음) 쪽 전체를 다시 물은 줄은 다시 온 답의 표시를 따름
        var tr = new Fake((_, call) => call == 0 ? ["<SFX> ドン"] : ["쾅"], vary: true);
        var tags = new bool[1];

        var result = await EmbeddedTranslator.TranslateCheckedAsync(tr, ["ドン"], Marked, "ja", "ko", CancellationToken.None, Empty(), sfxTags: tags);

        Assert.Equal(["쾅"], result);
        Assert.Equal([false], tags);
        Assert.Equal(2, tr.Calls);
    }

    // ── 읽는 차례 ──

    [Fact]
    public async Task ReadingOrder_MapsMarksBackToBlocks()
    {
        // 일본어는 오른쪽 블록부터 보냄 — 처음 보낸 줄(오른쪽 블록 1)의 표시가 블록 1로 돌아와야 함
        var tr = new Fake((texts, _) => texts.Select((_, k) => k == 0 ? "<SFX> 쾅" : "가자").ToList());
        var tags = new bool[2];
        Rect[] boxes = [new(0, 0, 50, 50), new(500, 0, 50, 50)];

        var result = await EmbeddedTranslator.TranslateInReadingOrderAsync(tr, ["行こう", "ドン"], boxes, Marked, "ja", "ko", CancellationToken.None, Empty(), sfxTags: tags);

        Assert.Equal(["가자", "쾅"], result);
        Assert.Equal([false, true], tags);
    }

    // ── 설정 ──

    [Theory]
    [InlineData(true, "Keep", true)]
    [InlineData(true, "Replace", false)]   // 지우고 덮기(시험 중)는 효과음을 따로 옮김
    [InlineData(false, "Keep", false)]     // 풍선 밖 글도 대사처럼 번역하는 설정
    public void DialogueOptions_MarkSfx_OnlyWhenOutsideSoundEffectsAreKept(bool bubbleOnly, string sfxMode, bool expected)
    {
        var s = new AppSettings { TranslateBubbleOnly = bubbleOnly, SfxMode = sfxMode };

        Assert.Equal(expected, EmbeddedTranslator.DialogueOptions(s, [], [], [], new Size(10, 10), null).MarkSfx);
    }

    // ── 되돌리기 ──

    /// <summary>두 자리에서 다른 픽셀 수</summary>
    private static int Diff(Mat a, Mat b, Rect at)
    {
        using var x = new Mat(a, at);
        using var y = new Mat(b, at);
        using var d = new Mat();
        Cv2.Absdiff(x, y, d);
        using var g = d.CvtColor(ColorConversionCodes.BGR2GRAY);
        return Cv2.CountNonZero(g);
    }

    /// <summary>흰 바탕에 획 둘(효과음·대사)을 그린 원본과, 둘 다 지운 그림</summary>
    private static (Mat Original, Mat Erased) TwoStrokes(Rect sfxStroke, Rect talkStroke)
    {
        var original = new Mat(100, 220, MatType.CV_8UC3, Scalar.White);
        Cv2.Rectangle(original, sfxStroke, Scalar.Black, -1);
        Cv2.Rectangle(original, talkStroke, Scalar.Black, -1);
        var erased = new Mat(100, 220, MatType.CV_8UC3, Scalar.White);
        return (original, erased);
    }

    [Fact]
    public void RestoreDrawn_PutsBackOnlyTheSoundEffect()
    {
        var (original, img) = TwoStrokes(new Rect(30, 30, 20, 20), new Rect(150, 30, 20, 20));
        using var _o = original; using var _i = img;
        using var regen = new Mat(100, 220, MatType.CV_8UC1, Scalar.All(255));

        EmbeddedTranslator.RestoreDrawn(img, original, [new Rect(20, 20, 40, 40)], [new Rect(140, 20, 40, 40)], regen);

        Assert.Equal(0, Diff(img, original, new Rect(20, 20, 40, 40)));         // 효과음 자리는 원본 그대로
        Assert.Equal(400, Diff(img, original, new Rect(140, 20, 40, 40)));      // 대사 자리는 지운 그대로
        Assert.Equal(0, regen.At<byte>(40, 40));                                // 다시 그릴 자리에서도 빠짐
        Assert.Equal(255, regen.At<byte>(40, 160));
    }

    [Fact]
    public void RestoreDrawn_LeavesAnErasedNeighbourInsideTheMargin()
    {
        // 옆 대사가 효과음 상자 바로 옆(여백 안)이어도 그 대사 자리는 되살리지 않음
        var (original, img) = TwoStrokes(new Rect(30, 30, 20, 20), new Rect(68, 30, 20, 20));
        using var _o = original; using var _i = img;

        EmbeddedTranslator.RestoreDrawn(img, original, [new Rect(20, 20, 40, 40)], [new Rect(64, 20, 40, 40)], null);

        Assert.Equal(0, Diff(img, original, new Rect(20, 20, 40, 40)));
        Assert.Equal(400, Diff(img, original, new Rect(64, 20, 40, 40)));
    }
}
