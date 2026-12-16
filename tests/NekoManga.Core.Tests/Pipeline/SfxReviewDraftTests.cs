using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>효과음 창의 초안(SfxReviewDraft): 연 때의 대기 후보로 짓고, 포함·제외·삭제·상자 고침·새 상자를 [시작] 때 한 번에 저장 (Carrot SoundEffectReviewModal + prepare)</summary>
public class SfxReviewDraftTests
{
    private static readonly DateTime At = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    private static SfxRegion Region(string id, double x, string? read = null) => new(id, new SfxBox(x, 100, 50, 60), 0.9, ["F1"], read);

    private static TextBlockInfo Block(int x1, int y1, int x2, int y2) => new(x1, y1, x2, y2, "원문", "번역", 20, false, "#000000");

    /// <summary>원고·기록·식자 정보·식자 전 원고가 있는 쪽을 지음 (쪽 크기 1000×1000이라 블록 좌표 = 0~1000)</summary>
    private static SfxPageRef Page(TempDir dir, string name, Func<SfxSidecar, SfxSidecar>? fill, params TextBlockInfo[] blocks)
    {
        var src = dir.At("src", name + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = new Mat(40, 40, MatType.CV_8UC3, new Scalar(200, 200, 200))) Assert.True(ImgIo.Write(src, img));
        var outPath = dir.At("out", name + ".png");
        Directory.CreateDirectory(dir.At("out", ".neko"));
        if (fill != null) SfxSidecar.Write(outPath, fill(SfxSidecar.For(src)));
        File.WriteAllBytes(LetterSidecar.BasePathFor(outPath), [1, 2, 3]);
        new LetterSidecar(src, 1000, 1000, LetterSidecar.BasePathFor(outPath), [.. blocks], MaskSidecar.LengthOf(src)).Save(outPath);
        File.WriteAllBytes(outPath, [9]);
        return new SfxPageRef(outPath, src, 0);
    }

    private static SfxSidecar Saved(SfxPageRef p) => SfxSidecar.Load(p.OutPath, p.Source)!;

    private static string[] Ids(SfxDraftPage p) => [.. p.Boxes.Select(b => b.RegionId)];

    [Fact]
    public void Build_PendingCandidates_AllIncluded()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with
        {
            Regions = [Region("FX001", 10, "ドン"), Region("FX002", 300), Region("FX003", 600), Region("FX004", 800)],
            ManualRegions = [new("manual-1a2b3c4d", new SfxBox(700, 700, 100, 50), At)],
            DismissedRegionIds = ["FX003"],
            ResolvedRegions = [new("FX004", "sfx-FX004", At)],
        }, Block(300, 100, 350, 160));   // FX002를 덮는 대사
        var b = Page(dir, "b", null) with { PageIndex = 1 };

        var draft = SfxReviewDraft.Build([a, b]);

        Assert.Equal(["FX001", "manual-1a2b3c4d"], Ids(draft.Pages[0]));
        Assert.All(draft.Pages[0].Boxes, x => Assert.True(x is { Included: true, Deleted: false, New: false } && x.Box == x.OriginalBox));
        Assert.Equal("ドン", draft.Pages[0].Boxes[0].RecognizedText);
        Assert.True(draft.Pages[0].Boxes[1].Manual);
        Assert.Equal(SfxPending.Revision(a.OutPath), draft.Pages[0].Revision);
        Assert.True(draft.Pages[0].Ready);
        Assert.Empty(draft.Pages[1].Boxes);
        Assert.True(draft.Pages[1].Ready);   // 기록이 없어도 결과가 있으면 상자를 그릴 수 있음
        Assert.Equal((2, 2), (draft.CandidateCount, draft.SelectedCount));
        Assert.True(draft.CanReset);         // 저장된 삭제 FX003을 되살릴 수 있음
    }

    [Fact]
    public void Build_PageWithoutLetterOrBase_NotReady()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] });
        File.Delete(LetterSidecar.BasePathFor(a.OutPath));
        var none = new SfxPageRef(dir.At("out", "none.png"), a.Source, 1);

        var draft = SfxReviewDraft.Build([a, none]);

        Assert.False(draft.Pages[0].Ready);
        Assert.False(draft.Pages[1].Ready);
        Assert.Null(draft.AddBox(0, new SfxBox(10, 10, 50, 50)));   // 준비 안 된 쪽에는 못 그림
        Assert.Equal(0, draft.SendablePageCount);
    }

    [Fact]
    public void Toggle_FlipsIncluded_AndCounts()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10), Region("FX002", 300)] });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.Toggle(0, "FX001"));

        Assert.False(draft.Pages[0].Boxes[0].Included);
        Assert.Equal((2, 1), (draft.CandidateCount, draft.SelectedCount));
        Assert.True(draft.CanReset);
        Assert.True(draft.Toggle(0, "FX001"));
        Assert.True(draft.Pages[0].Boxes[0].Included);
        Assert.False(draft.Toggle(0, "nope"));
    }

    [Fact]
    public void Delete_ExistingCandidate_DismissedOnCommit()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10), Region("FX002", 300)] });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.Delete(0, "FX001"));
        Assert.Equal((1, 1), (draft.CandidateCount, draft.SelectedCount));
        Assert.False(draft.Toggle(0, "FX001"));   // 지운 것은 못 바꿈
        Assert.Empty(Saved(a).DismissedRegionIds);   // [시작] 전에는 안 씀

        var commit = draft.Commit();

        Assert.True(commit.Ok);
        Assert.Equal(["FX001"], Saved(a).DismissedRegionIds);
        Assert.Equal(["FX002"], commit.Selected.Single().Targets.Select(t => t.RegionId));
    }

    [Fact]
    public void Delete_NewBox_LeavesNoTrace()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] });
        var before = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));
        var draft = SfxReviewDraft.Build([a]);
        var id = draft.AddBox(0, new SfxBox(500, 500, 40, 40))!;

        Assert.True(draft.Delete(0, id));
        draft.Toggle(0, "FX001");
        var commit = draft.Commit();

        Assert.True(commit.Ok);
        Assert.Empty(commit.Selected);
        Assert.Equal(before, File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)));   // 바뀐 것이 없으면 다시 안 씀
    }

    [Fact]
    public void MoveBox_DetectedRegion_SavedAsOverride_ReadingDropped()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10, "ドン")] });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.MoveBox(0, "FX001", new SfxBox(20, 110, 60, 70)));
        Assert.True(draft.Pages[0].Boxes[0].Edited);
        var commit = draft.Commit();

        var saved = Saved(a);
        Assert.Equal(new SfxBox(10, 100, 50, 60), saved.Regions.Single().Box);   // 감지 영역은 그대로
        var o = Assert.Single(saved.RegionOverrides);
        Assert.Equal(("FX001", new SfxBox(20, 110, 60, 70)), (o.RegionId, o.Box));
        Assert.Equal(new SfxCandidate("FX001", new SfxBox(20, 110, 60, 70), 0.9, null, true), commit.Selected.Single().Targets.Single());
    }

    [Fact]
    public void MoveBox_SavedManualRegion_ChangesItsBox()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { ManualRegions = [new("manual-1a2b3c4d", new SfxBox(700, 700, 100, 50), At)] });
        var draft = SfxReviewDraft.Build([a]);

        draft.MoveBox(0, "manual-1a2b3c4d", new SfxBox(710, 700, 100, 50));
        draft.Commit();

        var saved = Saved(a);
        Assert.Empty(saved.RegionOverrides);
        Assert.Equal(new SfxBox(710, 700, 100, 50), saved.ManualRegions.Single().Box);
        Assert.Equal(At, saved.ManualRegions.Single().CreatedAt);
    }

    [Fact]
    public void MoveBox_ClampsIntoThePage_KeepsMinimumSize()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] });
        var draft = SfxReviewDraft.Build([a]);

        draft.MoveBox(0, "FX001", new SfxBox(990, -5, 50, 0.5));

        Assert.Equal(new SfxBox(950, 0, 50, 2), draft.Pages[0].Boxes[0].Box);
    }

    [Fact]
    public void AddBox_ExcludedStillSaved_AsManualRegion()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] });
        var draft = SfxReviewDraft.Build([a]);

        var id = draft.AddBox(0, new SfxBox(500, 500, 40, 40));

        Assert.Matches("^manual-[0-9a-f]{8}$", id);
        var added = draft.Pages[0].Boxes[^1];
        Assert.True(added is { New: true, Manual: true, Included: true, Confidence: 1, RecognizedText: null });
        draft.Toggle(0, id!);
        var commit = draft.Commit();

        var m = Assert.Single(Saved(a).ManualRegions);
        Assert.Equal((id, new SfxBox(500, 500, 40, 40)), (m.Id, m.Box));
        Assert.Equal(["FX001"], commit.Selected.Single().Targets.Select(t => t.RegionId));
    }

    [Fact]
    public void AddBox_OnPageWithoutRecord_CreatesTheRecord()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null);
        var draft = SfxReviewDraft.Build([a]);

        var id = draft.AddBox(0, new SfxBox(500, 500, 40, 40))!;
        var commit = draft.Commit();

        Assert.Equal(id, Saved(a).ManualRegions.Single().Id);
        Assert.False(Saved(a).EffectsFound);   // 효과음 자리를 찾은 적 없는 기록 — 다음 Carrot 방식 번역이 찾음
        Assert.Equal(new SfxCandidate(id, new SfxBox(500, 500, 40, 40), 1, null, true), commit.Selected.Single().Targets.Single());
    }

    [Theory]
    [InlineData(3.9, 40)]
    [InlineData(40, 3.9)]
    public void AddBox_TooSmall_Refused(double w, double h)
    {
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] })]);

        Assert.Null(draft.AddBox(0, new SfxBox(500, 500, w, h)));
        Assert.NotNull(draft.AddBox(0, new SfxBox(500, 500, 4, 4)));
    }

    [Fact]
    public void SetAll_CoversTheWholeChapter_ButNotDeleted()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10), Region("FX002", 300)] });
        var b = Page(dir, "b", r => r with { Regions = [Region("FX001", 10)] }) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, b]);
        draft.Delete(0, "FX002");

        draft.SetAll(false);
        Assert.Equal((2, 0), (draft.CandidateCount, draft.SelectedCount));
        Assert.Equal(2, draft.SendablePageCount);   // 0개여도 [검토 완료]로 보낼 쪽

        draft.SetAll(true);
        Assert.Equal((2, 2), (draft.CandidateCount, draft.SelectedCount));
        Assert.True(draft.Pages[0].Boxes[1].Deleted);
    }

    [Fact]
    public void RestoreDismissed_WritesAtOnce_SkipsResolvedAndUnknown_KeepsDraftEdits()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with
        {
            Regions = [Region("FX001", 10), Region("FX002", 300), Region("FX003", 600)],
            DismissedRegionIds = ["FX001", "FX002", "ghost"],
            ResolvedRegions = [new("FX002", "sfx-FX002", At)],
        });
        var draft = SfxReviewDraft.Build([a]);
        Assert.True(draft.CanReset);   // 저장된 삭제 FX001
        draft.MoveBox(0, "FX003", new SfxBox(610, 100, 50, 60));
        draft.Toggle(0, "FX003");
        var added = draft.AddBox(0, new SfxBox(500, 500, 40, 40))!;
        draft.Delete(0, added);

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.Equal(3, restore.Count);   // 뒤 후보 3 − 앞의 '포함이고 삭제 아닌' 0
        Assert.Equal(["FX002", "ghost"], Saved(a).DismissedRegionIds);   // 곧바로 씀
        Assert.Equal(["FX001", "FX003", added], Ids(draft.Pages[0]));
        Assert.All(draft.Pages[0].Boxes, x => Assert.True(x is { Included: true, Deleted: false }));
        Assert.Equal(new SfxBox(610, 100, 50, 60), draft.Pages[0].Boxes[1].Box);   // 고친 상자는 남음
        Assert.True(draft.Pages[0].Boxes[1].Edited);
        Assert.Equal(SfxPending.Revision(a.OutPath), draft.Pages[0].Revision);
        Assert.False(draft.CanReset);
        Assert.True(draft.Commit().Ok);
    }

    [Fact]
    public void RestoreDismissed_UnreadableRecord_WritesNoPage_ThenWorksOnceReadable()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)], DismissedRegionIds = ["FX001"] });
        var b = Page(dir, "b", r => r with { Regions = [Region("FX001", 10)], DismissedRegionIds = ["FX001"] }) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, b]);

        // 둘째 쪽의 기록을 다른 프로그램이 쥠
        using (new FileStream(SfxSidecar.JsonPathFor(b.OutPath), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => draft.RestoreDismissed());

        Assert.Equal(["FX001"], Saved(a).DismissedRegionIds);                      // 첫 쪽도 안 씀 (몇 쪽만 되살리지 않음)
        Assert.Equal(SfxPending.Revision(a.OutPath), draft.Pages[0].Revision);
        Assert.True(draft.RestoreDismissed().Ok);                                  // 풀린 뒤 다시 하면 둘 다
        Assert.Empty(Saved(a).DismissedRegionIds);
        Assert.Empty(Saved(b).DismissedRegionIds);
        Assert.Equal(2, draft.CandidateCount);
        Assert.True(draft.Commit().Ok);
    }

    [Fact]
    public void RestoreDismissed_NothingStored_OnlyResetsTheDraft()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10), Region("FX002", 300)] });
        var before = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));
        var draft = SfxReviewDraft.Build([a]);
        draft.Delete(0, "FX001");

        var restore = draft.RestoreDismissed();

        Assert.Equal((true, 1), (restore.Ok, restore.Count));
        Assert.Equal(before, File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)));
        Assert.Equal((2, 2), (draft.CandidateCount, draft.SelectedCount));
    }

    [Fact]
    public void RestoreDismissed_RevisionChanged_WritesNothing()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)], DismissedRegionIds = ["FX001"] });
        var draft = SfxReviewDraft.Build([a]);
        new LetterSidecar(a.Source, 1000, 1000, LetterSidecar.BasePathFor(a.OutPath), [Block(1, 1, 5, 5)], MaskSidecar.LengthOf(a.Source)).Save(a.OutPath);

        var restore = draft.RestoreDismissed();

        Assert.False(restore.Ok);
        Assert.Equal([0], restore.StalePages);
        Assert.Equal(["FX001"], Saved(a).DismissedRegionIds);
    }

    [Fact]
    public void Commit_RevisionChanged_WritesNothing()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10), Region("FX002", 300)] });
        var b = Page(dir, "b", r => r with { Regions = [Region("FX001", 10)] }) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, b]);
        draft.Delete(0, "FX001");
        var before = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));
        // 창이 열린 동안 둘째 쪽의 식자가 바뀜
        new LetterSidecar(b.Source, 1000, 1000, LetterSidecar.BasePathFor(b.OutPath), [Block(1, 1, 5, 5)], MaskSidecar.LengthOf(b.Source)).Save(b.OutPath);

        var commit = draft.Commit();

        Assert.False(commit.Ok);
        Assert.Equal([1], commit.StalePages);
        Assert.Empty(commit.Selected);
        Assert.Equal(before, File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)));   // 멀쩡한 쪽도 안 씀
        Assert.True(draft.Pages[0].Boxes[0].Deleted);   // 편집은 그대로
    }

    [Fact]
    public void Commit_PageWithNothingToSend_IsNotChecked()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] });
        var b = Page(dir, "b", null) with { PageIndex = 1 };   // 후보도 새 상자도 없는 쪽
        var draft = SfxReviewDraft.Build([a, b]);
        new LetterSidecar(b.Source, 1000, 1000, LetterSidecar.BasePathFor(b.OutPath), [Block(1, 1, 5, 5)], MaskSidecar.LengthOf(b.Source)).Save(b.OutPath);

        Assert.True(draft.Commit().Ok);
    }

    [Fact]
    public void Commit_UpdatesRevision_SoASecondCommitPasses()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10), Region("FX002", 300)] });
        var draft = SfxReviewDraft.Build([a]);
        draft.Delete(0, "FX001");

        var first = draft.Commit();
        var second = draft.Commit();

        Assert.True(first.Ok && second.Ok);
        Assert.Equal(SfxPending.Revision(a.OutPath), first.Selected.Single().Revision);
        Assert.Equal(["FX001"], Saved(a).DismissedRegionIds);   // 두 번 더하지 않음
    }

    [Fact]
    public void Commit_EditedRegion_StaysTouched_OnALaterCommit()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10, "ドン")] });
        var draft = SfxReviewDraft.Build([a]);
        draft.MoveBox(0, "FX001", new SfxBox(20, 110, 60, 70));
        draft.Commit();

        var again = draft.Commit();   // 저장한 뒤에는 고친 상자가 기준이지만 판독은 돌아오지 않음

        Assert.Equal(new SfxCandidate("FX001", new SfxBox(20, 110, 60, 70), 0.9, null, true), again.Selected.Single().Targets.Single());
        Assert.Single(Saved(a).RegionOverrides);
    }

    [Fact]
    public void Commit_SelectedCarriesPageOrderAndPaths()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Region("FX001", 10)] }) with { PageIndex = 3 };
        var b = Page(dir, "b", r => r with { Regions = [Region("FX001", 10)] }) with { PageIndex = 7 };
        var draft = SfxReviewDraft.Build([a, b]);
        draft.Toggle(0, "FX001");

        var page = Assert.Single(draft.Commit().Selected);

        Assert.Equal((b.OutPath, b.Source, 7), (page.OutPath, page.Source, page.PageIndex));
    }
}
