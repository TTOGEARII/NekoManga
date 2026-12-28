using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>번역 작업의 제목 고르기·후보 짓기 (작업 11): 끝난 제목 자리는 늘 비켜 두고, 자동이면 제목 쪽의 묶음을 쪽 차례로 상한 안에서 고름.
/// 거절된 상자·가림·효과음 결과·고친 대사·끝난 자리와 겹치는 묶음은 창 후보로 둠</summary>
public class TitleSendTests
{
    /// <summary>쪽 크기 — 픽셀과 0~1000 값이 같게</summary>
    private const int Side = 1000;

    private static TitleGroup Group(int id, Rect box, bool titlePage = true, string text = "有料少女") =>
        new(id, box, [id], [], [new TitlePart(box, text)], text, titlePage);

    private static PageTitles Page(params TitleGroup[] groups) => new(Side, Side, groups);

    private static TitleChoice Env(bool auto = true, bool maskOk = true, Func<Rect, bool>? touches = null,
        IReadOnlyList<Rect>? sfx = null, IReadOnlyList<Rect>? edited = null, bool skip = false) =>
        new(auto, maskOk, touches ?? (_ => false), sfx ?? [], edited ?? [], skip);

    private static SfxBlock Done(string id, SfxBox box) => new(id, "T" + id, box, "タイトル", "제목");

    private static TextSidecar Record(IReadOnlyList<SfxBlock>? blocks = null, IReadOnlyList<TextRefusal>? refused = null) =>
        new() { Version = TextSidecar.CurrentVersion, Blocks = blocks ?? [], Refused = refused ?? [] };

    private static readonly Rect A = new(100, 100, 100, 100), B = new(600, 100, 100, 100), C = new(600, 600, 100, 100);

    /// <summary>창에서 오른쪽으로 넓힌 후보 상자 (100,100)–(500,200) — 찾은 상자는 A</summary>
    private static readonly SfxBox Widened = new(100, 100, 400, 100);

    /// <summary>A 자리에서 찾은 후보 T001과 그 고친 상자(Widened)가 든 기록</summary>
    private static TextSidecar EditedRecord(IReadOnlyList<SfxBlock>? blocks = null, IReadOnlyList<TextRefusal>? refused = null, string kind = TextKind.Title) =>
        Record(blocks, refused) with
        {
            Regions = [new TextRegion("T001", kind, new SfxBox(100, 100, 100, 100))],
            RegionOverrides = [new SfxRegionOverride("T001", Widened, DateTime.UnixEpoch)],
        };

    [Fact]
    public void Choose_AutoOff_OnlyFinishedRegions()
    {
        // 자동이 아니어도 끝난 결과 자리는 늘 비켜 둠 — 묶음은 안 고름
        var record = Record([Done("1", new SfxBox(100, 700, 300, 125)), Done("2", new SfxBox(500, 800, 200, 100))]);
        var budget = new TitleBudget();

        var keep = TitleSend.Choose(Page(Group(0, A)), record, Env(auto: false), budget);

        Assert.Empty(keep.GroupIds);
        Assert.Equal([new Rect2d(100, 700, 300, 125), new Rect2d(500, 800, 200, 100)], keep.Regions);
        Assert.Equal(6, budget.Left);
        // 자동이면 같은 묶음을 고름 (끝난 자리와 안 겹침)
        Assert.Equal([0], TitleSend.Choose(Page(Group(0, A)), record, Env(), new TitleBudget()).GroupIds);
    }

    [Fact]
    public void Choose_NotTitlePage_Skipped()
    {
        var keep = TitleSend.Choose(Page(Group(0, A, titlePage: false), Group(1, B)), null, Env(), new TitleBudget());

        Assert.Equal([1], keep.GroupIds);
        Assert.Empty(keep.Regions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Choose_SkipTitlePage_WholePage_WithOrWithoutAuto(bool auto)
    {
        // 앞쪽의 제목 쪽은 통째로 비켜 둠 — 자동이 아니어도 (보낼 묶음은 자동일 때만)
        var keep = TitleSend.Choose(Page(Group(0, A)), null, Env(auto: auto, skip: true), new TitleBudget());

        Assert.True(keep.WholePage);
        Assert.Equal(auto ? [0] : [], keep.GroupIds);
    }

    [Fact]
    public void Choose_SkipTitlePage_NotATitlePage_NotWhole()
    {
        Assert.False(TitleSend.Choose(Page(Group(0, A, titlePage: false)), null, Env(skip: true), new TitleBudget()).WholePage);
        Assert.False(TitleSend.Choose(Page(), null, Env(skip: true), new TitleBudget()).WholePage);
    }

    [Fact]
    public void Choose_SkipOff_NotWhole() =>
        Assert.False(TitleSend.Choose(Page(Group(0, A)), null, Env(), new TitleBudget()).WholePage);

    [Fact]
    public void Choose_SkipTitlePage_EditedDialogueOnThePage_NotWhole() =>
        // 고치거나 넣은 대사가 있는 쪽은 전처럼 번역함 (고친 글을 잃지 않게)
        Assert.False(TitleSend.Choose(Page(Group(0, A)), null, Env(skip: true, edited: [C]), new TitleBudget()).WholePage);

    [Fact]
    public void Choose_Refused_Skipped()
    {
        // 거절·실패한 상자와 IoU 0.5 이상이면 다시 안 보냄 (정확히 0.5도), 그 아래는 보냄
        var at = new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);
        var record = Record(refused:
        [
            new TextRefusal(new SfxBox(100, 100, 100, 100), "거절", at),   // A와 같은 상자
            new TextRefusal(new SfxBox(600, 100, 100, 50), "실패", at),    // B의 위 절반 — IoU 0.5
            new TextRefusal(new SfxBox(600, 600, 100, 49), "실패", at),    // C의 위 49% — IoU 0.49
        ]);

        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B), Group(2, C)), record, Env(), new TitleBudget());

        Assert.Equal([2], keep.GroupIds);
    }

    [Fact]
    public void Choose_MaskUnconfirmed_Skipped()
    {
        // 가리기를 켰는데 가림을 확인 안 한 쪽은 아무것도 자동으로 안 보냄 — 끝난 자리는 그대로 비켜 둠
        var record = Record([Done("1", new SfxBox(100, 700, 300, 125))]);
        var budget = new TitleBudget();

        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B)), record, Env(maskOk: false), budget);

        Assert.Empty(keep.GroupIds);
        Assert.Equal([new Rect2d(100, 700, 300, 125)], keep.Regions);
        Assert.Equal(6, budget.Left);
    }

    [Fact]
    public void Choose_TouchesMask_Skipped()
    {
        var asked = new List<Rect>();
        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B)), null, Env(touches: r => { asked.Add(r); return r == A; }), new TitleBudget());

        Assert.Equal([1], keep.GroupIds);
        Assert.Contains(A, asked);   // 묶음 상자(쪽 픽셀)로 물음
    }

    [Fact]
    public void Choose_OverlapsSfxResult_Skipped()
    {
        // A: 묶음의 20%를 덮는 큰 효과음 결과 (결과 쪽에선 5%) → 안 보냄. C: 서로 10%씩만 겹침 → 보냄. B: 안 겹침
        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B), Group(2, C)), null,
            Env(sfx: [new Rect(180, 100, 200, 200), new Rect(690, 600, 100, 100)]), new TitleBudget());

        Assert.Equal([1, 2], keep.GroupIds);
    }

    [Fact]
    public void Choose_OverlapsEditedDialogue_Skipped()
    {
        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B), Group(2, C)), null,
            Env(edited: [new Rect(180, 100, 200, 200), new Rect(690, 600, 100, 100)]), new TitleBudget());

        Assert.Equal([1, 2], keep.GroupIds);
    }

    [Fact]
    public void Choose_OverlapsFinishedRegion_Skipped()
    {
        // 끝난 제목 자리와 겹치는 묶음은 다시 안 보냄 (그 자리는 비켜 둠)
        var record = Record([Done("1", new SfxBox(180, 100, 200, 200))]);

        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B)), record, Env(), new TitleBudget());

        Assert.Equal([1], keep.GroupIds);
        Assert.Equal([new Rect2d(180, 100, 200, 200)], keep.Regions);
    }

    [Fact]
    public void Choose_FinishedRegionIsTheSourceBox_NotTheWidenedCanvas()
    {
        // 그림을 받으며 넓힌 캔버스의 빈 띠로 대사·묶음을 덮지 않게 끝난 자리는 원문 상자 — 띠에만 걸친 묶음은 고름
        var record = Record([Done("1", new SfxBox(100, 100, 400, 300)) with { SourceBox = new SfxBox(100, 150, 400, 200) }]);

        var keep = TitleSend.Choose(Page(Group(0, new Rect(150, 360, 100, 40))), record, Env(), new TitleBudget());

        Assert.Equal([new Rect2d(100, 150, 400, 200)], keep.Regions);
        Assert.Equal([0], keep.GroupIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choose_HiddenDialogue_TranslatedUnderFinished(bool auto)
    {
        // 창에서 보낸 끝난 결과가 숨긴 대사는 끝난 자리 아래여도 번역함 (러너가 다시 숨김) — 원문이 같고 상자가 거의 같을 때만, 결과가 없어진 숨김은 안 봄
        var record = Record([Done("1", new SfxBox(100, 100, 400, 200))]) with
        {
            HiddenDialogue = [new TextHiddenDialogue("1", new SfxBox(150, 150, 100, 50), "あ"), new TextHiddenDialogue("9", new SfxBox(300, 150, 100, 50), "い")],
        };

        var keep = TitleSend.Choose(Page(), record, Env(auto: auto), new TitleBudget());

        var px = EmbeddedTranslator.KeepRegionsPx(keep, Side, Side);
        Assert.False(EmbeddedTranslator.UnderFinished(new Rect(150, 150, 100, 50), "あ", px, keep));   // 숨긴 대사 — 번역
        Assert.False(EmbeddedTranslator.UnderFinished(new Rect(152, 150, 100, 50), "あ", px, keep));   // 조금 어긋나도 (IoU 0.96) 같은 대사
        Assert.True(EmbeddedTranslator.UnderFinished(new Rect(165, 150, 100, 50), "あ", px, keep));    // 많이 어긋나면 (IoU 0.74) 원문 그대로
        Assert.True(EmbeddedTranslator.UnderFinished(new Rect(150, 150, 100, 50), "う", px, keep));    // 원문이 다르면 원문 그대로
        Assert.True(EmbeddedTranslator.UnderFinished(new Rect(300, 150, 100, 50), "い", px, keep));    // 결과가 없는 숨김은 안 봄
    }

    [Fact]
    public void Choose_Dismissed_Skipped()
    {
        // 창에서 뺀 후보(찾은 것·손 상자)와 같은 자리(IoU 0.5 이상)의 묶음은 자동으로 다시 안 보냄 — 안 뺀 후보 자리·덜 겹친 자리는 보냄
        var d = new Rect(100, 600, 100, 100);
        var e = new Rect(350, 350, 100, 100);
        var record = Record() with
        {
            Regions =
            [
                new TextRegion("T001", TextKind.Title, new SfxBox(100, 100, 100, 100)),   // A
                new TextRegion("T002", TextKind.Title, new SfxBox(600, 600, 100, 100)),   // C — 안 뺌
                new TextRegion("T003", TextKind.Title, new SfxBox(100, 600, 100, 49)),    // D의 위 49% — IoU 0.49
                new TextRegion("T004", TextKind.Title, new SfxBox(350, 350, 100, 50)),    // E의 위 절반 — IoU 0.5
            ],
            ManualRegions = [new TextRegion("TM001", TextKind.Title, new SfxBox(600, 100, 100, 100))],   // B
            DismissedRegionIds = ["T001", "TM001", "T003", "T004"],
        };

        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B), Group(2, C), Group(3, d), Group(4, e)), record, Env(), new TitleBudget());

        Assert.Equal([2, 3], keep.GroupIds);
    }

    [Fact]
    public void Choose_KindChangedToArt_Skipped()
    {
        // 사용자가 그림 속 글로 바꾼 후보(찾은 것·손 상자, 뒤의 고침이 이김)와 같은 자리의 묶음은 자동으로 안 보냄
        var at = new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);
        var d = new Rect(100, 600, 100, 100);
        var record = Record() with
        {
            Regions =
            [
                new TextRegion("T001", TextKind.Title, new SfxBox(100, 100, 100, 100)),   // A — 그림 속 글로 바꿈
                new TextRegion("T002", TextKind.Title, new SfxBox(600, 100, 100, 100)),   // B — 바꿨다가 다시 제목으로
            ],
            ManualRegions = [new TextRegion("TM001", TextKind.Title, new SfxBox(600, 600, 100, 100))],   // C — 손 상자를 그림 속 글로 바꿈
            KindOverrides =
            [
                new TextKindOverride("T001", TextKind.Art, at),
                new TextKindOverride("T002", TextKind.Art, at),
                new TextKindOverride("T002", TextKind.Title, at.AddMinutes(1)),
                new TextKindOverride("TM001", TextKind.Art, at),
            ],
        };

        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B), Group(2, C), Group(3, d)), record, Env(), new TitleBudget());

        Assert.Equal([1, 3], keep.GroupIds);
    }

    [Fact]
    public void Choose_StoredArtWithoutOverride_NotBlocked()
    {
        // 고침 없이 그림 속 글로 기록된 후보(지난 작업이 제목 쪽이 아니라고 본 쪽 — 찾은 것·손 상자)는 막지 않음, 사용자가 한 일만 막음
        var record = Record() with
        {
            Regions = [new TextRegion("T001", TextKind.Art, new SfxBox(100, 100, 100, 100))],         // A
            ManualRegions = [new TextRegion("TM001", TextKind.Art, new SfxBox(600, 100, 100, 100))],  // B
        };

        var keep = TitleSend.Choose(Page(Group(0, A), Group(1, B)), record, Env(), new TitleBudget());

        Assert.Equal([0, 1], keep.GroupIds);
    }

    [Fact]
    public void Choose_DismissedArtFoundAgainAsTitle_StaysSkipped()
    {
        // 그림 속 글로 찾고 창에서 뺀 후보가 제목 쪽 판정이 바뀌어 제목으로 찾혀도 기록에 뺀 표시가 남아 다음 작업도 자동으로 안 보냄
        using var t = new TempDir();
        var src = PipelineTestHelpers.WriteImageFile(t.At("p.png"), seed: 1);
        var old = TextSidecar.For(src) with { Regions = [new TextRegion("T001", TextKind.Art, new SfxBox(100, 100, 100, 100))], DismissedRegionIds = ["T001"] };
        var page = Page(Group(0, A));
        var first = TitleSend.Choose(page, old, Env(), new TitleBudget());
        var next = TextSidecar.WithFound(old, src, TitleSend.Found(new PageTexts(page, [], []), first, [], null));

        var keep = TitleSend.Choose(page, next, Env(), new TitleBudget());

        Assert.Empty(first.GroupIds);   // 판정이 바뀐 작업은 옛 기록으로 막힘
        Assert.Equal(["T001"], next.DismissedRegionIds);
        Assert.Equal(TextKind.Title, Assert.Single(next.Regions).Kind);
        Assert.Empty(keep.GroupIds);
    }

    [Theory]
    [InlineData("sfx")]
    [InlineData("edited")]
    [InlineData("finished")]
    [InlineData("refused")]
    [InlineData("mask")]
    public void Choose_EditedBox_JudgedByTheBoxItWillSend(string what)
    {
        // 고친 상자가 있는 후보의 묶음은 작업 끝에 그 상자로 보내니 그 상자로 봄 — 찾은 상자(A)와는 안 겹치는 것이 고친 상자와 겹치면 안 고름
        var spot = new Rect(400, 100, 100, 100);
        var record = EditedRecord(
            blocks: what == "finished" ? [Done("2", new SfxBox(400, 100, 100, 100))] : null,
            refused: what == "refused" ? [new TextRefusal(Widened, "거절", DateTime.UnixEpoch)] : null);
        var env = Env(touches: what == "mask" ? r => r == new Rect(100, 100, 400, 100) : null,
            sfx: what == "sfx" ? [spot] : null, edited: what == "edited" ? [spot] : null);

        var keep = TitleSend.Choose(Page(Group(0, A)), record, env, new TitleBudget());
        var plain = TitleSend.Choose(Page(Group(0, A)), record with { RegionOverrides = [] }, env, new TitleBudget());

        Assert.Empty(keep.GroupIds);
        Assert.Equal([0], plain.GroupIds);   // 고친 상자가 없으면 찾은 상자로 봐 고름
    }

    [Fact]
    public void Choose_EditedBoxAwayFromARefusal_Chosen()
    {
        // 찾은 상자가 거절 상자와 같아도 고친 상자로는 다른 요청이라 고름 (창의 거절 표시도 고친 상자로 봄)
        var record = EditedRecord(refused: [new TextRefusal(new SfxBox(100, 100, 100, 100), "거절", DateTime.UnixEpoch)]);

        Assert.Equal([0], TitleSend.Choose(Page(Group(0, A)), record, Env(), new TitleBudget()).GroupIds);
    }

    [Fact]
    public void Choose_EditedBoxOfALesserMatch_NotUsed()
    {
        // 묶음은 기록처럼 가장 잘 맞는 후보를 이어받음 — 덜 겹친 후보의 고친 상자는 안 씀
        var record = Record() with
        {
            Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(100, 120, 100, 100)), new TextRegion("T002", TextKind.Title, new SfxBox(100, 100, 100, 100))],
            RegionOverrides = [new SfxRegionOverride("T001", Widened, DateTime.UnixEpoch)],
        };

        var keep = TitleSend.Choose(Page(Group(0, A)), record, Env(sfx: [new Rect(400, 100, 100, 100)]), new TitleBudget());

        Assert.Equal([0], keep.GroupIds);
    }

    [Fact]
    public void Choose_EditedBoxOfAnArtCandidateFoundAsTitle_JudgedByTheEditedBox()
    {
        // 그림 속 글로 찾고 상자를 고친 후보가 제목으로 찾혀도 기록처럼 그 후보를 이어받아 고친 상자로 봄
        var record = EditedRecord(kind: TextKind.Art);

        var keep = TitleSend.Choose(Page(Group(0, A)), record, Env(sfx: [new Rect(400, 100, 100, 100)]), new TitleBudget());

        Assert.Empty(keep.GroupIds);
    }

    [Fact]
    public void Choose_EditedBoxEmptyInPixels_NotChosen()
    {
        // 고친 상자가 쪽 픽셀로 비면 가림에 닿는지 못 보니 안 고름
        var page = new PageTitles(200, 200, [Group(0, new Rect(20, 20, 20, 20))]);
        var record = Record() with
        {
            Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(100, 100, 100, 100))],
            RegionOverrides = [new SfxRegionOverride("T001", new SfxBox(500, 500, 1, 1), DateTime.UnixEpoch)],
        };

        Assert.Empty(TitleSend.Choose(page, record, Env(), new TitleBudget()).GroupIds);
    }

    [Fact]
    public void Choose_EditedTwice_TheLastBoxCounts()
    {
        // 같은 후보를 두 번 고쳤으면 창처럼 뒤의 상자로 봄 — 넓혔다가 되돌린 상자는 효과음 결과와 안 겹쳐 고름
        var record = EditedRecord() with
        {
            RegionOverrides = [new SfxRegionOverride("T001", Widened, DateTime.UnixEpoch), new SfxRegionOverride("T001", new SfxBox(100, 100, 120, 100), DateTime.UnixEpoch)],
        };

        var keep = TitleSend.Choose(Page(Group(0, A)), record, Env(sfx: [new Rect(400, 100, 100, 100)]), new TitleBudget());

        Assert.Equal([0], keep.GroupIds);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("sfx")]
    [InlineData("finished")]
    public void Choose_EditedBoxShrunkAwayFromAnOverlap_StillSkipped(string what)
    {
        // 고른 묶음의 구성원은 원문으로 남으니 겹침은 찾은 상자로도 봄 — 상자를 줄여 겹친 것을 피해도 안 고름 (줄인 상자 밖 구성원의 고친 대사가 원문으로 덮이지 않게)
        var found = new Rect(100, 100, 400, 100);
        var spot = new Rect(400, 100, 100, 100);
        var record = Record(blocks: what == "finished" ? [Done("2", new SfxBox(400, 100, 100, 100))] : null) with
        {
            Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(100, 100, 400, 100))],
            RegionOverrides = [new SfxRegionOverride("T001", new SfxBox(100, 100, 100, 100), DateTime.UnixEpoch)],
        };
        var env = Env(sfx: what == "sfx" ? [spot] : null, edited: what == "edited" ? [spot] : null);

        var keep = TitleSend.Choose(Page(Group(0, found)), record, env, new TitleBudget());
        var clear = TitleSend.Choose(Page(Group(0, found)), record with { Blocks = [] }, Env(), new TitleBudget());

        Assert.Empty(keep.GroupIds);
        Assert.Equal([0], clear.GroupIds);   // 겹칠 것이 없으면 줄인 상자로 고름
    }

    [Fact]
    public void Choose_BudgetSharedAcrossPages()
    {
        // 한 작업에 6개까지 — 쪽 차례대로 셈
        var budget = new TitleBudget();
        static PageTitles Four() => Page(Group(0, new Rect(0, 0, 100, 100)), Group(1, new Rect(200, 0, 100, 100)),
            Group(2, new Rect(400, 0, 100, 100)), Group(3, new Rect(600, 0, 100, 100)));

        var first = TitleSend.Choose(Four(), null, Env(), budget);
        var second = TitleSend.Choose(Four(), null, Env(), budget);
        var third = TitleSend.Choose(Four(), null, Env(), budget);

        Assert.Equal([0, 1, 2, 3], first.GroupIds);
        Assert.Equal([0, 1], second.GroupIds);
        Assert.Empty(third.GroupIds);
        Assert.Equal(0, budget.Left);
    }

    // ── 보내기 전 가리기의 확인 ──

    private static SfxMaskStroke Box(double x1, double y1, double x2, double y2) =>
        new(SfxMask.Rectangle, [new SfxMaskPoint(x1, y1), new SfxMaskPoint(x2, y2)]);

    [Fact]
    public void MaskConfirmed_ConfirmedSameFile_True()
    {
        using var t = new TempDir();
        var src = PipelineTestHelpers.WriteImageFile(t.At("p.png"), seed: 1);
        var store = new SfxMaskStore();
        store.SetConfirmed(src, SfxMaskStore.Fingerprint(src), []);   // 가릴 곳이 없다고 확인한 쪽도 확인한 것

        Assert.True(TitleSend.MaskConfirmed(store, src));
        Assert.Empty(TitleSend.ConfirmedStrokes(store, src)!);
    }

    [Fact]
    public void MaskConfirmed_DraftPending_False()
    {
        using var t = new TempDir();
        var src = PipelineTestHelpers.WriteImageFile(t.At("p.png"), seed: 1);
        var store = new SfxMaskStore();
        var fp = SfxMaskStore.Fingerprint(src);
        store.SetConfirmed(src, fp, [Box(0, 0, 10, 10)]);
        store.SetDraft(src, fp, [Box(0, 0, 20, 20)]);   // 확인한 뒤 다시 고치는 중

        Assert.False(TitleSend.MaskConfirmed(store, src));
        Assert.Null(TitleSend.ConfirmedStrokes(store, src));
    }

    [Fact]
    public void MaskConfirmed_FingerprintChanged_False()
    {
        using var t = new TempDir();
        var src = PipelineTestHelpers.WriteImageFile(t.At("p.png"), seed: 1);
        var store = new SfxMaskStore();
        store.SetConfirmed(src, SfxMaskStore.Fingerprint(src), [Box(0, 0, 10, 10)]);
        PipelineTestHelpers.WriteImageFile(src, seed: 2);   // 같은 자리에 다른 그림

        Assert.False(TitleSend.MaskConfirmed(store, src));
    }

    [Fact]
    public void MaskConfirmed_NoStoreOrNoEntry_False()
    {
        using var t = new TempDir();
        var src = PipelineTestHelpers.WriteImageFile(t.At("p.png"), seed: 1);
        var other = PipelineTestHelpers.WriteImageFile(t.At("q.png"), seed: 2);
        var store = new SfxMaskStore();
        store.SetConfirmed(other, SfxMaskStore.Fingerprint(other), []);

        Assert.False(TitleSend.MaskConfirmed(null, src));
        Assert.False(TitleSend.MaskConfirmed(store, src));
        Assert.Equal([Box(1, 2, 3, 4)], TitleSend.ConfirmedStrokes(Confirmed(store, src, [Box(1, 2, 3, 4)]), src)!);
    }

    private static SfxMaskStore Confirmed(SfxMaskStore store, string src, IReadOnlyList<SfxMaskStroke> strokes)
    {
        store.SetConfirmed(src, SfxMaskStore.Fingerprint(src), strokes);
        return store;
    }

    // ── 기록할 후보 ──

    [Fact]
    public void Found_TitleGroups_ToRegions()
    {
        // 쪽 2000×1000 — 상자·힌트는 0~1000으로, 고른 묶음은 Auto
        var logo = new TitlePart(new Rect(200, 100, 400, 200), "有料少女");
        var credit = new TitlePart(new Rect(300, 320, 200, 40), "presented by どじろー");
        var titles = new PageTitles(2000, 1000,
        [
            new TitleGroup(0, new Rect(200, 100, 400, 260), [0], [3], [logo, credit], "有料少女 presented by どじろー", true),
            new TitleGroup(1, new Rect(1200, 800, 400, 100), [1], [], [new TitlePart(new Rect(1200, 800, 400, 100), "完全版")], "完全版", true),
        ]);

        var found = TitleSend.Found(new PageTexts(titles, [0], []), new TitleKeep([0], []), [], null);

        Assert.Equal(2, found.Count);
        var first = found[0];
        Assert.Equal((TextKind.Title, "有料少女 presented by どじろー", true, true), (first.Kind, first.RecognizedText, first.Auto, first.TitlePage));
        Assert.Equal(new SfxBox(100, 100, 200, 260), first.Box);
        Assert.Equal([new TextRegionHint(new SfxBox(100, 100, 200, 200), "有料少女"), new TextRegionHint(new SfxBox(150, 320, 100, 40), "presented by どじろー")],
            first.Hints!);
        var second = found[1];
        Assert.Equal((TextKind.Title, false, new SfxBox(600, 800, 200, 100)), (second.Kind, second.Auto, second.Box));
    }

    [Fact]
    public void Found_NotTitlePage_IsArt()
    {
        // 제목 쪽이 아닌 쪽의 큰 글은 그림 속 글 후보로 (자동은 안 감)
        var titles = new PageTitles(Side, Side, [Group(0, A, titlePage: false, text: "看板")]);

        var region = Assert.Single(TitleSend.Found(new PageTexts(titles, [], []), TitleKeep.None, [], null));

        Assert.Equal((TextKind.Art, "看板", false, false), (region.Kind, region.RecognizedText, region.Auto, region.TitlePage));
        Assert.Equal(new SfxBox(100, 100, 100, 100), region.Box);
    }

    // ── 그림 속 글 후보 ──

    private static ArtBlock ArtAt(Rect box, string text = "看板", string reason = ArtBlock.TitleKept) => new(box, text, reason);

    /// <summary>번역한 블록 (쪽 픽셀 상자)</summary>
    private static TextBlockInfo Lettered(Rect box, bool hidden = false, bool sfx = false) =>
        new(box.X, box.Y, box.Right, box.Bottom, "あ", "아", 12, false, "#000000", Hidden: hidden, Sfx: sfx);

    /// <summary>쪽 1000×1000에서 이 그림 속 글들의 후보 (고른 묶음 없음)</summary>
    private static IReadOnlyList<TextRegion> FoundArt(IReadOnlyList<ArtBlock> art, IReadOnlyList<TextBlockInfo>? lettered = null, IReadOnlyList<Rect2d>? sfx = null,
        params TitleGroup[] groups) => TitleSend.Found(new PageTexts(Page(groups), [], art), TitleKeep.None, lettered ?? [], sfx);

    [Fact]
    public void Found_ArtBlocks_ToRegions()
    {
        // 쪽 2000×1000 — 묶음 뒤에 그림 속 글이 이어지고, 상자·힌트는 0~1000으로, 까닭은 Origin에
        var logo = new Rect(200, 100, 400, 200);
        var titles = new PageTitles(2000, 1000, [new TitleGroup(0, logo, [0], [], [new TitlePart(logo, "有料少女")], "有料少女", true)]);
        var art = new[] { ArtAt(new Rect(1200, 800, 400, 100), "看板"), ArtAt(new Rect(100, 600, 200, 50), "STUDIO", ArtBlock.NotSource) };

        var found = TitleSend.Found(new PageTexts(titles, [0], art), new TitleKeep([0], []), [], null);

        Assert.Equal([TextKind.Title, TextKind.Art, TextKind.Art], found.Select(r => r.Kind));
        var sign = found[1];
        Assert.Equal(("看板", "title-kept", false, false), (sign.RecognizedText, sign.Origin, sign.Auto, sign.TitlePage));
        Assert.Equal(new SfxBox(600, 800, 200, 100), sign.Box);
        Assert.Equal([new TextRegionHint(new SfxBox(600, 800, 200, 100), "看板")], sign.Hints!);
        var credit = found[2];
        Assert.Equal(("STUDIO", "not-source", new SfxBox(50, 600, 100, 50)), (credit.RecognizedText, credit.Origin, credit.Box));
        Assert.Equal([new TextRegionHint(credit.Box, "STUDIO")], credit.Hints!);
    }

    [Fact]
    public void Found_DropArt_Skipped()
    {
        // 풍선 밖 효과음 꼴로 빠진 글(drop)은 후보가 아님 — 제목 글씨꼴·원문 언어가 아니라 그대로 둔 글만
        var found = FoundArt([ArtAt(A, "ドドド", ArtBlock.Drop), ArtAt(B, "看板"), ArtAt(C, "STUDIO", ArtBlock.NotSource)]);

        Assert.Equal(["看板", "STUDIO"], found.Select(r => r.RecognizedText));
    }

    [Fact]
    public void Found_ArtOverlappingLettered_FollowsSfxPendingRule()
    {
        // 번역한 블록과의 겹침은 SfxPending 규칙 — 후보 넓이의 0.16 이상이거나 블록 넓이의 0.4 이상일 때만 빼고, 그 아래는 남음
        var art = new[]
        {
            ArtAt(new Rect(0, 0, 100, 100), "후보 몫"),     // 블록 (80,0,400,100)과 겹침 2000 — 후보의 0.2, 블록의 0.05
            ArtAt(new Rect(0, 300, 400, 100), "블록 몫"),   // 블록 (350,300,100,100)과 겹침 5000 — 후보의 0.125, 블록의 0.5
            ArtAt(new Rect(0, 600, 100, 100), "남음"),      // 블록 (88,600,40,100)과 겹침 1200 — 후보의 0.12, 블록의 0.3
        };
        var lettered = new[] { Lettered(new Rect(80, 0, 400, 100)), Lettered(new Rect(350, 300, 100, 100)), Lettered(new Rect(88, 600, 40, 100)) };

        Assert.Equal(["남음"], FoundArt(art, lettered).Select(r => r.RecognizedText));
        Assert.Equal(["후보 몫", "블록 몫", "남음"], FoundArt(art, []).Select(r => r.RecognizedText));
    }

    [Fact]
    public void Found_ArtOverLetteredSoundBlock_Skipped_HiddenBlockIgnored()
    {
        // 효과음 역할 블록도 그려지는 글이라 가리고, 숨긴 블록은 안 그려지니 안 가림
        var art = new[] { ArtAt(new Rect(110, 110, 50, 50), "소리"), ArtAt(new Rect(610, 110, 50, 50), "숨김") };
        var lettered = new[] { Lettered(A, sfx: true), Lettered(B, hidden: true) };

        Assert.Equal(["숨김"], FoundArt(art, lettered).Select(r => r.RecognizedText));
    }

    [Fact]
    public void Found_ArtOverlapsGroup_Skipped()
    {
        // 제목 묶음 자리의 글은 후보로 안 남김 — 고른 묶음이든 제목 쪽이 아닌 묶음이든 (묶음이 이미 후보라 같은 글이 둘이 되지 않게)
        var texts = new PageTexts(Page(Group(0, A), Group(1, B, titlePage: false, text: "看板")), [0],
            [ArtAt(new Rect(110, 110, 50, 50), "副題"), ArtAt(new Rect(610, 110, 50, 50), "掲示"), ArtAt(C, "STUDIO")]);

        var found = TitleSend.Found(texts, new TitleKeep([0], []), [], null);

        Assert.Equal([(TextKind.Title, "有料少女"), (TextKind.Art, "看板"), (TextKind.Art, "STUDIO")], found.Select(r => (r.Kind, r.RecognizedText)));
    }

    [Fact]
    public void Found_ArtUnderSfxRegion_Skipped()
    {
        // 효과음 자리(0~1000)에 70% 넘게 덮인 글만 뺌 — 영역 하나로 재고(합치지 않음), 효과음 자리가 없는 쪽(null·빈 목록)은 그대로
        var art = new[] { ArtAt(new Rect(100, 100, 100, 100), "A"), ArtAt(new Rect(100, 300, 100, 100), "B"), ArtAt(new Rect(100, 500, 100, 100), "C") };
        var sfx = new[]
        {
            new Rect2d(100, 100, 70, 100),                                  // A의 70% — 뺌
            new Rect2d(100, 300, 69, 100),                                  // B의 69% — 남음
            new Rect2d(100, 500, 40, 100), new Rect2d(140, 500, 40, 100),   // C의 40%씩 둘 (합치면 80%) — 남음
        };

        Assert.Equal(["B", "C"], FoundArt(art, sfx: sfx).Select(r => r.RecognizedText));
        Assert.Equal(["A", "B", "C"], FoundArt(art, sfx: null).Select(r => r.RecognizedText));
        Assert.Equal(["A", "B", "C"], FoundArt(art, sfx: []).Select(r => r.RecognizedText));
    }

    [Fact]
    public void Found_ArtOverlappingLettered_OnANonSquarePage()
    {
        // 쪽 2000×1000 — 식자할 블록의 상자도 가로·세로를 따로 0~1000으로 바꿈 (둘을 맞바꾸면 겹침이 어긋남)
        var titles = new PageTitles(2000, 1000, []);
        var art = new[] { ArtAt(new Rect(1100, 150, 200, 100), "블록 안"), ArtAt(new Rect(100, 700, 200, 100), "남음") };

        var found = TitleSend.Found(new PageTexts(titles, [], art), TitleKeep.None, [Lettered(new Rect(1000, 100, 400, 200))], null);

        Assert.Equal(["남음"], found.Select(r => r.RecognizedText));
    }

    [Fact]
    public void Found_ArtUnderSfxRegion_OnANonSquarePage()
    {
        // 쪽 2000×1000 — 효과음 자리(0~1000)도 쪽의 가로·세로로 따로 쪽 픽셀로 바꿈 (둘을 맞바꾸면 덮임이 어긋남)
        var titles = new PageTitles(2000, 1000, []);
        var art = new[] { ArtAt(new Rect(1100, 150, 200, 100), "자리 안"), ArtAt(new Rect(100, 700, 200, 100), "남음") };

        var found = TitleSend.Found(new PageTexts(titles, [], art), TitleKeep.None, [], [new Rect2d(500, 100, 200, 200)]);

        Assert.Equal(["남음"], found.Select(r => r.RecognizedText));
    }
}
