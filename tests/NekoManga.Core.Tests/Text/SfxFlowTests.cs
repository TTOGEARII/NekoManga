using System.Text.Json;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>효과음 Carrot 방식(SfxMode Review)의 판정 (2026-12-12 사용자 "효과음 역식만 캐럿과 동일한 형태로… 기존방식도 쓸수있게").
/// 작업의 대사 길은 '대사처럼'(풍선 밖 글도 대사)에서 효과음 자리와 겹친 블록만 뺀 것 (사용자 결정 Q1)</summary>
public class SfxFlowTests
{
    [Theory]
    [InlineData(true, true, "Review", "", false, true)]
    [InlineData(true, false, "Review", "", false, false)]   // '대사처럼'에 남은 옛 값
    [InlineData(false, true, "Review", "", false, false)]   // 번역 끔
    [InlineData(true, true, "Review", @"C:\edition", false, false)]   // 번역본에서 말풍선 가져오기
    [InlineData(true, true, "Review", "  ", false, true)]   // 공백만은 번역본이 아님
    [InlineData(true, true, "Review", "", true, true)]      // 채색 작업도 (detect-18)
    [InlineData(true, true, "Keep", "", false, false)]
    [InlineData(true, true, "Replace", "", false, false)]
    public void SfxFlowInUse_OnlyReviewWithBubbleOnlyTranslation_NoEdition(bool translate, bool bubbleOnly, string mode, string edition, bool color, bool expected) =>
        Assert.Equal(expected, new AppSettings { EnableTranslate = translate, TranslateBubbleOnly = bubbleOnly, SfxMode = mode, TranslatedEditionDir = edition, EnableAutoColor = color }.SfxFlowInUse);

    [Fact]
    public void SfxPredicatesAndJobValues_AreNotWrittenToJson()
    {
        // 설정 파일엔 고른 값만 — 계산한 판정·이 작업만의 값은 안 적음
        var json = JsonSerializer.Serialize(new AppSettings { SfxMode = "Review", SfxRefind = true });
        Assert.DoesNotContain(nameof(AppSettings.SfxFlowInUse), json);
        Assert.DoesNotContain(nameof(AppSettings.SfxRefind), json);
    }

    private static AppSettings Review(bool llm) => new()
    {
        EnableTranslate = true, TranslateBubbleOnly = true, SfxMode = "Review", EnableAutoColor = false,
        TranslateEngine = llm ? "DeepSeek" : "Google", TranslateGlossary = "ドン=쾅", TranslateNotes = "메모",
    };

    [Fact]
    public void TranslatorSettings_InFlow_IsACopyInDialogueMode()
    {
        var review = Review(llm: true);
        var t = PipelineRunner.TranslatorSettings(review);
        Assert.NotSame(review, t);
        Assert.False(t.TranslateBubbleOnly);
        Assert.True(review.TranslateBubbleOnly);   // 원래 설정은 그대로
        // 나머지 칸은 같음
        var back = t.ShallowClone();
        back.TranslateBubbleOnly = true;
        Assert.Equal(JsonSerializer.Serialize(review), JsonSerializer.Serialize(back));
    }

    [Fact]
    public void TranslatorSettings_InFlow_DialoguePathEqualsDialogueMode_ForEveryCombination()
    {
        // 번역기가 보는 것(역할·효과음 표시 부탁·흰 바탕 글 맡기기·늦은 블록·지시문)이 '대사처럼' 설정과 같아야 함
        foreach (bool llm in new[] { true, false })
        {
            var t = PipelineRunner.TranslatorSettings(Review(llm));
            var dialogue = Review(llm);
            dialogue.TranslateBubbleOnly = false;
            Assert.Equal(EmbeddedTranslator.MarksSfx(dialogue, llm), EmbeddedTranslator.MarksSfx(t, llm));
            Assert.False(EmbeddedTranslator.MarksSfx(t, llm));
            Assert.Equal(LateBlocks.On(dialogue, llm), LateBlocks.On(t, llm));
            var d = EmbeddedTranslator.DialogueOptions(dialogue, [], [], [], new Size(10, 10), null);
            var o = EmbeddedTranslator.DialogueOptions(t, [], [], [], new Size(10, 10), null);
            Assert.Equal(d.MarkSfx, o.MarkSfx);
            Assert.Equal(LlmTranslator.BuildSystemPrompt("Japanese", "Korean", d), LlmTranslator.BuildSystemPrompt("Japanese", "Korean", o));
            foreach (bool looks in new[] { true, false })
                foreach (bool inBubble in new[] { true, false })
                    foreach (bool asks in new[] { true, false })
                        Assert.Equal(EmbeddedTranslator.Decide(looks, inBubble, dialogue, asks), EmbeddedTranslator.Decide(looks, inBubble, t, asks));
        }
    }

    [Theory]
    [InlineData("Keep", true, true, "")]
    [InlineData("Replace", true, true, "")]
    [InlineData("Review", false, true, "")]               // 대사처럼
    [InlineData("Review", true, false, "")]               // 번역 끔
    [InlineData("Review", true, true, @"C:\edition")]     // 번역본 가져오기
    public void TranslatorSettings_OtherModes_AreTheSameObject(string mode, bool bubbleOnly, bool translate, string edition)
    {
        var s = new AppSettings { SfxMode = mode, TranslateBubbleOnly = bubbleOnly, EnableTranslate = translate, TranslatedEditionDir = edition };
        Assert.Same(s, PipelineRunner.TranslatorSettings(s));
    }
}
