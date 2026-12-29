using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>늦은 단계를 켜는 조건과 환경변수로 끄기 (전후를 견줄 때 씀). 환경변수를 읽고 바꾸니 Env 묶음</summary>
[Collection(EnvCollection.Name)]
public class LateBlocksEnvTests
{
    [Fact]
    public void On_OnlyWhenOutsideSfxIsKeptAndThePageIsNotColored()
    {
        string? was = Environment.GetEnvironmentVariable("NEKO_LATE");
        try
        {
            Environment.SetEnvironmentVariable("NEKO_LATE", null);
            var s = new AppSettings { EnableAutoColor = false };
            Assert.True(LateBlocks.On(s, llm: true));
            Assert.False(LateBlocks.On(s, llm: false));                                                              // Google·DeepL은 전과 같음 (따로 보내는 요청이 늘면 안 됨)
            Assert.False(LateBlocks.On(new AppSettings(), llm: true));                                               // 채색을 켠 작업은 지운 그림이 채색의 입력
            Assert.True(LateBlocks.On(new AppSettings { EnableAutoColor = false, TextRegen = true }, llm: true));    // 다시 그리기는 정한 자리만 바꾸니 같이 돎 (전에는 꺼져 놓친 글이 원문으로 남았음)
            Assert.False(LateBlocks.On(new AppSettings { EnableAutoColor = false, SfxMode = "Replace" }, llm: true));
            Assert.False(LateBlocks.On(new AppSettings { EnableAutoColor = false, TranslateBubbleOnly = false }, llm: true));
            Assert.False(LateBlocks.On(new AppSettings { EnableAutoColor = false, SfxMode = "Review" }, llm: true));   // Carrot 방식 — 늦은 블록 없음 ('대사처럼'과 같음)
        }
        finally { Environment.SetEnvironmentVariable("NEKO_LATE", was); }
    }

    [Fact]
    public void On_NekoLateZero_TurnsItOff()
    {
        var s = new AppSettings { EnableAutoColor = false };
        string? was = Environment.GetEnvironmentVariable("NEKO_LATE");
        try
        {
            Environment.SetEnvironmentVariable("NEKO_LATE", "0");
            Assert.False(LateBlocks.On(s, llm: true));
            Environment.SetEnvironmentVariable("NEKO_LATE", null);
            Assert.True(LateBlocks.On(s, llm: true));
        }
        finally { Environment.SetEnvironmentVariable("NEKO_LATE", was); }
    }
}
