using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>글 후보 목록(TextPending): (찾은 것 + 손 상자) − 지운 것에 상자·종류 고침을 반영, 끝난 것은 Done, 거절 상자와 겹치면 Refused.
/// 그림 속 글은 대사와 겹치면 숨김 (SfxPending과 같은 규칙 — 사용자가 손댄 것·제목은 안 숨김)</summary>
public class TextPendingTests
{
    private static readonly DateTime At = new(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);

    private static SfxBox Box(double x, double y = 100, double w = 100, double h = 100) => new(x, y, w, h);

    private static TextRegion Region(string id, string kind, SfxBox box, string text = "", bool auto = false) => new(id, kind, box, text, "", auto);

    private static TextSidecar Record(params TextRegion[] regions) => new() { Version = TextSidecar.CurrentVersion, Regions = regions };

    private static IEnumerable<string> Ids(IEnumerable<TextCandidate> list) => list.Select(c => c.RegionId);

    [Fact]
    public void Of_AppliesBoxAndKindOverrides()
    {
        var r = Record(Region("T001", TextKind.Title, Box(100), "題名"), Region("T002", TextKind.Art, Box(300), "文"), Region("T003", TextKind.Art, Box(500))) with
        {
            RegionOverrides = [new("T001", Box(1, 2, 3, 4), At), new("T001", Box(110, 120, 80, 70), At), new("TM002", Box(860), At)],   // 같은 후보를 두 번 고쳤으면 뒤의 것
            KindOverrides = [new("T002", TextKind.Title, At), new("T003", TextKind.Title, At), new("T003", TextKind.Art, At), new("TM001", TextKind.Title, At)],
            ManualRegions = [Region("TM001", TextKind.Art, Box(700), "손"), Region("TM002", TextKind.Art, Box(850), "x")],
        };

        var got = TextPending.Of(r, []);

        Assert.Equal(
        [
            new TextCandidate("T001", TextKind.Title, Box(110, 120, 80, 70), null, true, false, false, false),     // 뒤의 고친 상자, 판독은 버림
            new TextCandidate("T002", TextKind.Title, Box(300), "文", false, false, false, false),                 // 종류만 고침 — 상자를 고친 것은 아님
            new TextCandidate("T003", TextKind.Art, Box(500), "", false, false, false, false),                     // 뒤의 종류
            new TextCandidate("TM001", TextKind.Title, Box(700), "손", true, false, false, false),                  // 손 상자도 종류를 고침
            new TextCandidate("TM002", TextKind.Art, Box(860), null, true, false, false, false),
        ], got);
    }

    [Fact]
    public void Of_CarriesTheTypedTranslation()
    {
        // 손으로 넣은 번역은 그 후보에 실림 — 같은 후보에 둘이면 뒤의 것, 빈 글은 없는 것, 상자를 고쳐도 남음
        var r = Record(Region("T001", TextKind.Title, Box(100)), Region("T002", TextKind.Art, Box(300)), Region("T003", TextKind.Art, Box(500))) with
        {
            ManualRegions = [Region("TM001", TextKind.Art, Box(700))],
            RegionOverrides = [new("T001", Box(110), At)],
            UserTranslations = [new("T001", "옛 번역", At), new("T001", " 새 번역 ", At), new("T002", "   ", At), new("TM001", "손 상자 번역", At), new("T009", "없는 후보", At)],
        };

        var got = TextPending.Of(r, []);

        Assert.Equal([("T001", "새 번역"), ("T002", null), ("T003", null), ("TM001", "손 상자 번역")], got.Select(c => (c.RegionId, c.UserTranslation)));
    }

    [Fact]
    public void Of_DismissedHidden()
    {
        var r = Record(Region("T001", TextKind.Art, Box(100)), Region("T002", TextKind.Title, Box(300)), Region("T003", TextKind.Art, Box(500))) with
        {
            ManualRegions = [Region("TM001", TextKind.Art, Box(700)), Region("TM002", TextKind.Art, Box(850))],
            DismissedRegionIds = ["T001", "TM001", "T009"],
        };

        Assert.Equal(["T002", "T003", "TM002"], Ids(TextPending.Of(r, [])));   // 찾은 것 → 손 상자 차례
    }

    [Fact]
    public void Of_ResolvedIsDone()
    {
        // 끝난 후보도 목록에 남음 (효과음과 달리 — 창이 ✓로 보이고 되돌릴 수 있게)
        var r = Record(Region("T001", TextKind.Title, Box(100), auto: true), Region("T002", TextKind.Art, Box(300))) with
        {
            ManualRegions = [Region("TM001", TextKind.Art, Box(700))],
            ResolvedRegions = [new("T001", "txt-T001", true, At), new("TM001", "txt-TM001", false, At), new("T009", "txt-T009", false, At)],
        };

        var got = TextPending.Of(r, []);

        Assert.Equal(["T001", "T002", "TM001"], Ids(got));
        Assert.Equal([true, false, true], got.Select(c => c.Done));
        Assert.Equal([true, false, false], got.Select(c => c.Auto));
    }

    [Fact]
    public void Of_AutoFlag_FinishedFollowsResolved()
    {
        // 끝난 후보의 Auto는 자동으로 끝냈는지 (찾은 표시는 작업마다 새로 정함 — 창의 '자동 ✓'), 안 끝난 후보는 이번 작업이 고른 것인지
        var r = Record(Region("T001", TextKind.Title, Box(100), auto: true), Region("T002", TextKind.Title, Box(300)), Region("T003", TextKind.Title, Box(500), auto: true)) with
        {
            ResolvedRegions = [new("T001", "txt-T001", false, At), new("T002", "txt-T002", true, At)],   // 고른 것을 창에서 끝냄 · 앞 작업이 자동으로 끝냄
        };

        Assert.Equal([false, true, true], TextPending.Of(r, []).Select(c => c.Auto));
    }

    [Theory]
    [InlineData("ko", "en", false, true)]    // 한국어로 넣고 영어 작업에서 봄
    [InlineData("ko", "KO", false, false)]   // 같은 언어 (대소문자 무관)
    [InlineData("", "en", false, false)]     // 언어 칸이 없던 옛 기록 — 같은 언어로 봄
    [InlineData("ko", null, false, false)]   // 언어를 안 줌 — 안 봄
    [InlineData("ko", "en", true, false)]    // 번역본 가져오기가 꺼 둔 기록 — 안 얹히니 표시 안 함
    public void Of_FinishedInAnotherLanguage_Marked(string recorded, string? target, bool off, bool other)
    {
        // 지금 목표 언어와 다른 언어로 끝난 결과만 '다른 언어' — 끝난 것은 그대로 Done, 안 끝난 후보는 표시 안 함
        var r = Record(Region("T001", TextKind.Title, Box(100), auto: true), Region("T002", TextKind.Title, Box(300))) with
        {
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
            Target = recorded,
            Off = off,
        };

        var got = TextPending.Of(r, [], target);

        Assert.Equal([(true, other), (false, false)], got.Select(c => (c.Done, c.OtherLanguage)));
    }

    [Theory]
    [InlineData("ko", "en", "en", true)]    // 이 결과는 한국어 — 그 뒤 다른 결과를 영어로 넣어 기록의 언어가 바뀌어도 표시
    [InlineData("en", "ko", "en", false)]   // 이 결과는 영어 — 기록의 언어가 한국어여도 안 표시
    [InlineData("", "ko", "en", true)]      // 언어 칸이 없던 옛 결과 — 기록의 언어를 따름
    [InlineData("", "", "en", false)]       // 둘 다 없는 옛 기록 — 같은 언어로 봄
    public void Of_FinishedInAnotherLanguage_JudgedByEachResult(string result, string recorded, string target, bool other)
    {
        // 결과마다 넣은 언어로 봄 — 한 쪽의 다른 결과를 새 언어로 넣어도 남은 결과의 표시가 안 지워지게
        var r = Record(Region("T001", TextKind.Title, Box(100), auto: true)) with
        {
            ResolvedRegions = [new("T001", "txt-T001", true, At, result)],
            Target = recorded,
        };

        Assert.Equal([other], TextPending.Of(r, [], target).Select(c => c.OtherLanguage));
    }

    [Fact]
    public void Of_ArtUnderDialogue_Hidden()
    {
        // 안 끝난 그림 속 글이 대사 상자 아래에 들면 숨고, 떨어진 것은 보임
        var r = Record(Region("T001", TextKind.Art, Box(100)), Region("T002", TextKind.Art, Box(600)));

        Assert.Equal(["T002"], Ids(TextPending.Of(r, [new SfxBox(80, 80, 140, 140)])));
        Assert.Equal(["T001", "T002"], Ids(TextPending.Of(r, [])));
    }

    [Theory]
    [InlineData(116, true)]      // 교집합 1600 ÷ 후보 10000 = 0.16
    [InlineData(115.99, false)]
    public void Of_ArtUnderDialogue_Hidden_AtRegionRatio(double blockRight, bool hidden)
    {
        var r = Record(Region("T001", TextKind.Art, new SfxBox(100, 100, 100, 100)));
        var blocks = new[] { new SfxBox(0, 100, blockRight, 100) };   // 블록 몫은 0.14쯤이라 후보 몫만 걸림

        Assert.Equal(hidden ? 0 : 1, TextPending.Of(r, blocks).Count);
    }

    [Theory]
    [InlineData(94, true)]       // 교집합 40 ÷ 블록 100 = 0.4
    [InlineData(93.99, false)]
    public void Of_ArtUnderDialogue_Hidden_AtBlockRatio(double blockX, bool hidden)
    {
        var r = Record(Region("T001", TextKind.Art, new SfxBox(100, 100, 400, 400)));
        var blocks = new[] { new SfxBox(blockX, 100, 10, 10) };   // 후보 몫은 0.0003쯤이라 블록 몫만 걸림

        Assert.Equal(hidden ? 0 : 1, TextPending.Of(r, blocks).Count);
    }

    [Fact]
    public void Of_ArtUnderDialogue_Hidden_TouchingEdgesOnlyIsShown()
    {
        var r = Record(Region("T001", TextKind.Art, new SfxBox(100, 100, 100, 100)));

        Assert.Single(TextPending.Of(r, [new SfxBox(200, 100, 5, 5), new SfxBox(100, 200, 5, 5)]));
    }

    [Fact]
    public void Of_ArtUnderDialogue_Hidden_AnyDialogueBoxHides()
    {
        var r = Record(Region("T001", TextKind.Art, Box(100)), Region("T002", TextKind.Art, Box(500)));

        var got = TextPending.Of(r, [new SfxBox(900, 900, 50, 50), new SfxBox(0, 0, 1000, 1000)]);

        Assert.Empty(got);
    }

    [Fact]
    public void Of_TitleUnderDialogue_Shown()
    {
        // 제목은 대사에 덮여도 늘 보임
        var r = Record(Region("T001", TextKind.Title, Box(100)), Region("T002", TextKind.Art, Box(300)));

        Assert.Equal(["T001"], Ids(TextPending.Of(r, [new SfxBox(0, 0, 1000, 1000)])));
    }

    [Fact]
    public void Of_ArtUnderDialogue_UserTouched_NeverHidden()
    {
        var cover = new[] { new SfxBox(0, 0, 1000, 1000) };
        var r = Record(Region("T001", TextKind.Art, Box(100)), Region("T002", TextKind.Art, Box(300)), Region("T003", TextKind.Title, Box(500))) with
        {
            RegionOverrides = [new("T001", Box(110), At)],               // 상자를 고침
            KindOverrides = [new("T003", TextKind.Art, At)],             // 종류를 그림 속 글로 고침
            ManualRegions = [Region("TM001", TextKind.Art, Box(700))],   // 손으로 그림
        };

        var got = TextPending.Of(r, cover);

        Assert.Equal(["T001", "T003", "TM001"], Ids(got));   // 손대지 않은 T002만 숨음
    }

    [Fact]
    public void Of_ArtUnderDialogue_WithTypedTranslation_Shown()
    {
        // 번역을 손으로 넣은 그림 속 글은 사용자가 손댄 것 — 대사에 덮여도 안 숨음 (빈 글만 넣은 것은 안 넣은 것)
        var r = Record(Region("T001", TextKind.Art, Box(100)), Region("T002", TextKind.Art, Box(300)), Region("T003", TextKind.Art, Box(500))) with
        {
            UserTranslations = [new("T001", "간판", At), new("T002", "  ", At)],
        };

        Assert.Equal(["T001"], Ids(TextPending.Of(r, [new SfxBox(0, 0, 1000, 1000)])));
    }

    [Fact]
    public void Of_DoneArtUnderDialogue_Shown()
    {
        // 끝난 그림 속 글은 대사에 덮여도 보임 — 창에서 되돌리거나 다시 보낼 수 있게 (창에서 보내면 겹친 대사가 숨으므로 숨기면 닿을 수 없음)
        var cover = new[] { new SfxBox(0, 0, 1000, 1000) };
        var r = Record(Region("T001", TextKind.Art, Box(100)), Region("T002", TextKind.Art, Box(300), auto: true), Region("T003", TextKind.Art, Box(500))) with
        {
            ResolvedRegions = [new("T001", "txt-T001", false, At), new("T002", "txt-T002", true, At)],   // 창에서 보낸 것·자동으로 보낸 것
        };

        var got = TextPending.Of(r, cover);

        Assert.Equal(["T001", "T002"], Ids(got));   // 안 끝난 T003만 숨음
        Assert.All(got, c => Assert.True(c.Done));
        Assert.All(got, c => Assert.False(c.UserTouched));   // 손대지 않았어도 끝났으면 보임
    }

    [Fact]
    public void Of_Dismissed_StaysGoneEvenIfTouched()
    {
        var r = Record(Region("T001", TextKind.Art, Box(100))) with { RegionOverrides = [new("T001", Box(110), At)], DismissedRegionIds = ["T001"] };

        Assert.Empty(TextPending.Of(r, []));
    }

    [Theory]
    [InlineData(100, true)]      // 교집합 200 ÷ 합집합 400 = 0.5
    [InlineData(101, false)]
    public void Of_RefusedFlag(double shift, bool refused)
    {
        var r = Record(Region("T001", TextKind.Title, new SfxBox(0, 100, 300, 100))) with
        {
            Refused = [new TextRefusal(new SfxBox(shift, 100, 300, 100), "읽을 글이 없다냥", At)],
        };

        var got = TextPending.Of(r, []);

        Assert.Equal(refused, got.Single().Refused);
        Assert.False(got.Single().Done);   // 거절은 끝난 것이 아님
    }

    [Fact]
    public void Of_RefusedFlag_UsesTheEffectiveBox()
    {
        var refusal = new TextRefusal(new SfxBox(0, 100, 300, 100), "x", At);
        var r = Record(
            Region("T001", TextKind.Title, new SfxBox(0, 100, 300, 100)),        // 찾은 자리는 거절 상자와 같지만 고친 상자는 멀리
            Region("T002", TextKind.Title, new SfxBox(600, 100, 300, 100)),      // 찾은 자리는 멀지만 고친 상자는 거절 상자와 같음
            Region("T003", TextKind.Title, new SfxBox(0, 100, 300, 100))) with   // 안 고침
        {
            RegionOverrides = [new("T001", new SfxBox(600, 100, 300, 100), At), new("T002", new SfxBox(0, 100, 300, 100), At)],
            Refused = [refusal],
        };

        Assert.Equal([false, true, true], TextPending.Of(r, []).Select(c => c.Refused));
    }

    [Fact]
    public void Of_NoRefusal_NotRefused()
    {
        var r = Record(Region("T001", TextKind.Title, Box(100)));

        Assert.False(TextPending.Of(r, []).Single().Refused);
    }

    [Fact]
    public void Of_EmptyRecord_IsEmpty()
    {
        Assert.Empty(TextPending.Of(new TextSidecar(), []));
        Assert.Empty(TextPending.Of(new TextSidecar(), [new SfxBox(0, 0, 1000, 1000)]));
    }
}
