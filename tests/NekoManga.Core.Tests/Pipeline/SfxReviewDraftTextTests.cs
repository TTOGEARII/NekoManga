using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>효과음 창의 초안에 든 제목·그림 속 글(SfxReviewDraft): 글 기록의 후보를 종류와 함께 올리고, 종류를 바꾸면 [시작] 때 두 기록 사이로 옮기며,
/// 고른 글 상자는 Texts로 돌려줌. 쪽 판은 글 기록이 있을 때만 그 바이트를 셈</summary>
public class SfxReviewDraftTextTests
{
    private static readonly DateTime At = new(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>효과음 감지 영역 (y 100, 50×60)</summary>
    private static SfxRegion Fx(string id, double x, string? read = null) => new(id, new SfxBox(x, 100, 50, 60), 0.9, ["F1"], read);

    /// <summary>글 후보 (상자는 Spot)</summary>
    private static TextRegion Txt(string id, string kind, double x, string read = "", string origin = "", bool auto = false) =>
        new(id, kind, Spot(x), read, origin, auto);

    /// <summary>글 후보의 상자 (y 500, 80×40)</summary>
    private static SfxBox Spot(double x) => new(x, 500, 80, 40);

    private static TextBlockInfo Block(int x1, int y1, int x2, int y2, bool hidden = false) =>
        new(x1, y1, x2, y2, "원문", "번역", 20, false, "#000000", Hidden: hidden);

    /// <summary>번역이 끝난 쪽: 원고·결과물·식자 정보·식자 전 원고 + 효과음 기록·글 기록 (쪽 1000×1000이라 블록 좌표 = 0~1000)</summary>
    /// <param name="sfx">효과음 기록을 지음, 없으면 기록 없음</param>
    /// <param name="text">글 기록을 지음, 없으면 기록 없음</param>
    private static SfxPageRef Page(TempDir dir, string name, Func<SfxSidecar, SfxSidecar>? sfx, Func<TextSidecar, TextSidecar>? text, params TextBlockInfo[] blocks)
    {
        var src = Source(dir, name + ".png");
        var outPath = dir.At("out", name + ".png");
        Directory.CreateDirectory(dir.At("out", ".neko"));
        if (sfx != null) SfxSidecar.Write(outPath, sfx(SfxSidecar.For(src)));
        if (text != null) TextSidecar.Write(outPath, text(TextSidecar.For(src)));
        File.WriteAllBytes(LetterSidecar.BasePathFor(outPath), [1, 2, 3]);
        new LetterSidecar(src, 1000, 1000, LetterSidecar.BasePathFor(outPath), [.. blocks], MaskSidecar.LengthOf(src)).Save(outPath);
        File.WriteAllBytes(outPath, [9]);
        return new SfxPageRef(outPath, src, 0);
    }

    /// <summary>글을 하나도 안 지워 '원본 그대로' 복사본뿐인 쪽 (식자 정보 없음) + 효과음 기록·글 기록</summary>
    /// <param name="copy">복사본을 둘지 (false면 결과가 아직 없는 쪽)</param>
    private static SfxPageRef AsIsPage(TempDir dir, string name, Func<SfxSidecar, SfxSidecar>? sfx, Func<TextSidecar, TextSidecar> text, bool copy = true)
    {
        var src = Source(dir, name + ".jpg");
        var outPath = dir.At("out", name + ".png");
        Directory.CreateDirectory(dir.At("out", ".neko"));
        if (copy) File.Copy(src, PipelineRunner.AsIsPathFor(outPath, src));
        if (sfx != null) SfxSidecar.Write(outPath, sfx(SfxSidecar.For(src)));
        TextSidecar.Write(outPath, text(TextSidecar.For(src)));
        return new SfxPageRef(outPath, src, 0);
    }

    /// <summary>원고 그림을 씀</summary>
    private static string Source(TempDir dir, string file)
    {
        var src = dir.At("src", file);
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = new Mat(40, 40, MatType.CV_8UC3, new Scalar(200, 200, 200))) Assert.True(ImgIo.Write(src, img));
        return src;
    }

    private static SfxSidecar SfxOf(SfxPageRef p) => SfxSidecar.Load(p.OutPath, p.Source)!;

    private static TextSidecar TextOf(SfxPageRef p) => TextSidecar.Load(p.OutPath, p.Source)!;

    private static SfxDraftBox BoxOf(SfxReviewDraft draft, string id) => draft.Pages[0].Boxes.Single(b => b.RegionId == id);

    private static string[] Ids(SfxDraftPage p) => [.. p.Boxes.Select(b => b.RegionId)];

    private static string[] Kinds(SfxDraftPage p) => [.. p.Boxes.Select(b => b.Kind)];

    /// <summary>상자마다 id + 고름 (+ 고름 · - 안 고름)</summary>
    private static string[] Picks(SfxDraftPage p) => [.. p.Boxes.Select(b => b.RegionId + (b.Included ? "+" : "-"))];

    // ── 짓기 ──

    [Fact]
    public void Build_TextCandidatesWithKind()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10, "ドン")] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, "題名"), Txt("T002", TextKind.Art, 300, "看板")],
            ManualRegions = [Txt("TM001", TextKind.Art, 600)],
            KindOverrides = [new("T002", TextKind.Title, At)],
        });

        var draft = SfxReviewDraft.Build([a]);

        Assert.Equal(["FX001", "T001", "T002", "TM001"], Ids(draft.Pages[0]));   // 효과음 → 찾은 글 → 글 손 상자
        Assert.Equal([SfxKind.Sfx, TextKind.Title, TextKind.Title, TextKind.Art], Kinds(draft.Pages[0]));   // 고친 종류로
        Assert.Equal(new SfxDraftBox("T001", Spot(100), Spot(100), 1, "題名", false, false, false, false, false, TextKind.Title), BoxOf(draft, "T001"));
        Assert.True(BoxOf(draft, "TM001") is { Manual: true, Touched: true, RecognizedText: null, Included: false });
        Assert.Equal((1, 2, 1), (draft.CountOf(0, SfxKind.Sfx), draft.CountOf(0, TextKind.Title), draft.CountOf(0, TextKind.Art)));
        Assert.Equal((1, 1, 3), (draft.CandidateCount, draft.SelectedCount, draft.TextCandidateCount));   // 효과음 수와 글 수는 따로
        Assert.False(draft.CanReset);
    }

    [Fact]
    public void Build_TextUnderHiddenDialogue_Shown()
    {
        // 숨긴 대사는 그림 속 글을 가리지 않음 (창에서 보낸 글이 숨긴 대사) — 효과음 후보는 지금처럼 숨긴 대사에도 숨음
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 300)] }, r => r with { Regions = [Txt("T001", TextKind.Art, 100), Txt("T002", TextKind.Art, 300)] },
            Block(100, 500, 180, 540, hidden: true),    // T001 위의 숨긴 대사
            Block(300, 500, 380, 540),                  // T002 위의 보이는 대사
            Block(300, 100, 350, 160, hidden: true));   // FX001 위의 숨긴 대사

        var draft = SfxReviewDraft.Build([a]);

        Assert.Equal(["T001"], Ids(draft.Pages[0]));
    }

    [Fact]
    public void Build_NonReview_NoSfxBoxes()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        File.WriteAllText(sfxJson, "{ broken");
        Assert.NotNull(SfxReviewDraft.Build([a]).Pages[0].Problem);   // Review 창이면 이 기록의 까닭을 알림

        var draft = SfxReviewDraft.Build([a], sfxKinds: false);

        Assert.True(draft.Pages[0] is { Ready: true, Problem: null });   // 다른 방식에서는 효과음 기록을 읽지도 않음
        Assert.Equal(["T001"], Ids(draft.Pages[0]));
        Assert.Equal(TextKind.Art, draft.AddKind);                       // 손 상자는 그림 속 글로 시작
        draft.SetKind(0, "T001", SfxKind.Sfx);
        Assert.Equal(TextKind.Title, BoxOf(draft, "T001").Kind);         // 효과음으로 못 옮김
        draft.AddKind = SfxKind.Sfx;
        Assert.Null(draft.AddBox(0, new SfxBox(500, 500, 40, 40)));      // 효과음 상자는 못 그림
        Assert.True(draft.Delete(0, "T001"));
        Assert.True(draft.Commit().Ok);
        Assert.Equal(["T001"], TextOf(a).DismissedRegionIds);
        Assert.Equal("{ broken", File.ReadAllText(sfxJson));             // 효과음 기록은 안 건드림
    }

    [Fact]
    public void Build_TextOnlyPageWithoutLetter_IsReady()
    {
        using var dir = new TempDir();
        var a = AsIsPage(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var none = AsIsPage(dir, "b", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] }, copy: false) with { PageIndex = 1 };

        var draft = SfxReviewDraft.Build([a, none]);

        Assert.True(draft.Pages[0].Ready);                               // 글은 결과 그림만 있으면 됨 (식자 정보는 보낼 때 지음)
        Assert.Equal(["T001"], Ids(draft.Pages[0]));                     // 효과음 후보는 식자 정보가 있어야 (지금 규칙)
        Assert.Null(draft.AddBox(0, new SfxBox(500, 500, 40, 40)));      // 효과음 손 상자도 못 그림
        draft.SetKind(0, "T001", SfxKind.Sfx);
        Assert.Equal(TextKind.Title, BoxOf(draft, "T001").Kind);
        draft.AddKind = TextKind.Art;
        Assert.NotNull(draft.AddBox(0, new SfxBox(500, 500, 40, 40)));   // 글 손 상자는 그림
        Assert.True(draft.Pages[1] is { Ready: false, Problem: null });  // 결과가 아직 없는 쪽
        Assert.Empty(draft.Pages[1].Boxes);
    }

    [Fact]
    public void TakesText_PageWithOnlyAResultPicture_FollowsCodexReady()
    {
        // 글을 하나도 못 찾은 화도 손으로 상자를 그릴 쪽이 있으면 창을 열 수 있어야 함 (런처가 이 값으로 보임)
        using var dir = new TempDir();
        var src = Source(dir, "a.jpg");
        var outPath = dir.At("out", "a_jpg.png");
        Directory.CreateDirectory(dir.At("out", ".neko"));
        File.Copy(src, PipelineRunner.AsIsPathFor(outPath, src));
        var a = new SfxPageRef(outPath, src, 0);
        var none = new SfxPageRef(dir.At("out", "b_jpg.png"), Source(dir, "b.jpg"), 1);   // 결과가 아직 없는 쪽

        Assert.True(SfxReviewDraft.Build([none, a], sfxKinds: false, codexReady: true).TakesText);
        Assert.False(SfxReviewDraft.Build([none, a], sfxKinds: false).TakesText);
        Assert.False(SfxReviewDraft.Build([none], sfxKinds: false, codexReady: true).TakesText);
    }

    [Fact]
    public void Build_AsIsPageWithoutRecord_CodexReady_TakesATitleBox()
    {
        // 글을 하나도 못 찾아 글 기록도 식자 정보도 없는 '원본 그대로' 쪽도 Codex가 준비됐으면 손으로 제목 상자를 그림 (감지기가 놓친 로고) — 준비 안 됐으면 지금처럼 못 그림
        using var dir = new TempDir();
        var src = Source(dir, "a.jpg");
        var outPath = dir.At("out", "a_jpg.png");
        Directory.CreateDirectory(dir.At("out", ".neko"));
        File.Copy(src, PipelineRunner.AsIsPathFor(outPath, src));
        var a = new SfxPageRef(outPath, src, 0);
        Assert.False(SfxReviewDraft.Build([a], sfxKinds: false).Pages[0].Ready);
        Assert.True(SfxReviewDraft.Build([a], codexReady: true).Pages[0].Ready);   // 효과음 창도 글 상자는 받음

        var draft = SfxReviewDraft.Build([a], sfxKinds: false, codexReady: true);
        draft.AddKind = TextKind.Title;
        var id = draft.AddBox(0, new SfxBox(100, 100, 600, 200));

        Assert.NotNull(id);
        var commit = draft.Commit();
        Assert.True(commit.Ok);
        Assert.Equal([new TextTarget("TM001", TextKind.Title, new SfxBox(100, 100, 600, 200), null, false)], commit.Selected.Single().Texts!);
        Assert.Equal("TM001", TextOf(a).ManualRegions.Single().Id);
        Assert.False(File.Exists(SfxSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public void Build_DoneTitle_NotIncluded()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, auto: true), Txt("T002", TextKind.Title, 300)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });

        var draft = SfxReviewDraft.Build([a], sfxKinds: false);   // 제목을 처음에 고르는 창

        Assert.True(BoxOf(draft, "T001") is { Done: true, Auto: true, Included: false });
        Assert.True(BoxOf(draft, "T002") is { Done: false, Auto: false, Included: true });
        Assert.Equal(1, draft.TextCandidateCount);   // 끝난 글은 대기 수에 안 듦
        Assert.False(draft.CanReset);   // 처음부터 안 고른 끝난 글은 [초기화]할 것이 아님
    }

    [Fact]
    public void Build_RefusedText_NotIncluded()
    {
        // 거절·실패했거나 원문으로 되돌린 글은 처음에 안 고름 (손으로 골라 다시 보냄)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Title, 300)],
            Refused = [new TextRefusal(Spot(100), "되돌림", At)],
        });

        var draft = SfxReviewDraft.Build([a], sfxKinds: false);   // 제목을 처음에 고르는 창

        Assert.False(BoxOf(draft, "T001").Included);
        Assert.True(BoxOf(draft, "T002").Included);
        Assert.False(draft.CanReset);                 // 처음부터 안 고른 거절된 글은 [초기화]할 것이 아님
        draft.Toggle(0, "T002");
        Assert.True(draft.CanReset);
        Assert.True(draft.RestoreDismissed().Ok);
        Assert.True(BoxOf(draft, "T002").Included);
        Assert.False(BoxOf(draft, "T001").Included);  // [초기화]도 거절된 글은 안 고름
    }

    [Fact]
    public void Build_ReviewWindow_TextStartsUnselected()
    {
        // 효과음 창(Review)의 제목·그림 속 글은 처음에 안 고름 — 효과음은 지금처럼 고름 (늘 하던 효과음 번역이 글까지 넓어지지 않게)
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 700)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, auto: true), Txt("T002", TextKind.Art, 300)],
            ManualRegions = [Txt("TM001", TextKind.Title, 600)],
        });

        var draft = SfxReviewDraft.Build([a]);

        Assert.Equal(["FX001+", "FX002+", "T001-", "T002-", "TM001-"], Picks(draft.Pages[0]));
        Assert.Equal((2, 2, 3), (draft.CandidateCount, draft.SelectedCount, draft.TextCandidateCount));
        Assert.False(draft.CanReset);   // 처음 고르기 그대로
        draft.SetAll(true);
        Assert.Equal(["FX001+", "FX002+", "T001+", "T002+", "TM001+"], Picks(draft.Pages[0]));   // 전체 선택은 다 고름
    }

    [Fact]
    public void Build_KeepWindow_TitlesSelected_ArtNot()
    {
        // 제목·글 창(다른 방식)은 제목만 처음에 고름 — 그림 속 글·끝난 글·거절된 글은 안 고름 (고친 종류로 셈)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 200), Txt("T003", TextKind.Art, 300), Txt("T004", TextKind.Title, 400),
                Txt("T005", TextKind.Title, 500), Txt("T006", TextKind.Title, 600)],
            ManualRegions = [Txt("TM001", TextKind.Title, 700), Txt("TM002", TextKind.Art, 800)],
            KindOverrides = [new("T003", TextKind.Title, At), new("T004", TextKind.Art, At)],
            ResolvedRegions = [new("T005", "txt-T005", true, At)],
            Refused = [new TextRefusal(Spot(600), "되돌림", At)],
        });

        var draft = SfxReviewDraft.Build([a], sfxKinds: false);

        Assert.Equal(["T001+", "T002-", "T003+", "T004-", "T005-", "T006-", "TM001+", "TM002-"], Picks(draft.Pages[0]));
        Assert.False(draft.CanReset);
    }

    [Fact]
    public void Build_FinishedInAnotherLanguage_PickedAndCounted()
    {
        // 지금 목표 언어와 다른 언어로 끝난 글은 끝나지 않은 것처럼 처음에 고르고 대기 수에 셈 — 보내면 다시 보내기로 감 (언어를 안 주면 전과 같음)
        using var dir = new TempDir();
        static TextSidecar FinishedIn(TextSidecar r, string target) => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, "題名", auto: true)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
            Target = target,
        };
        var ko = Page(dir, "a", null, r => FinishedIn(r, "ko"));
        var en = Page(dir, "b", null, r => FinishedIn(r, "en")) with { PageIndex = 1 };

        var plain = SfxReviewDraft.Build([ko, en], sfxKinds: false);
        var draft = SfxReviewDraft.Build([ko, en], sfxKinds: false, target: "en");

        Assert.True(draft.Pages[0].Boxes.Single() is { Done: true, OtherLanguage: true, Included: true });
        Assert.True(draft.Pages[1].Boxes.Single() is { Done: true, OtherLanguage: false, Included: false });
        Assert.Equal(1, draft.TextCandidateCount);
        Assert.True(plain.Pages[0].Boxes.Single() is { OtherLanguage: false, Included: false });
        Assert.Equal(0, plain.TextCandidateCount);
        Assert.Equal([new TextTarget("T001", TextKind.Title, Spot(100), "題名", true)], draft.Commit().Selected.Single().Texts!);
    }

    [Fact]
    public void RebuildPage_OtherLanguage_StaysUntilResentInTheTargetLanguage()
    {
        // 다시 지어도 다른 언어 표시는 남고, 지금 언어로 다시 넣은 뒤에는 고른 표시를 풂 (또 보내지 않게)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, "題名", auto: true)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
            Target = "ko",
        });
        var draft = SfxReviewDraft.Build([a], sfxKinds: false, target: "en");
        Assert.True(draft.RebuildPage(0));
        Assert.True(BoxOf(draft, "T001") is { OtherLanguage: true, Included: true });
        TextSidecar.Write(a.OutPath, TextOf(a) with { Target = "en" });   // 창에서 영어로 다시 넣음

        Assert.True(draft.RebuildPage(0));

        Assert.True(BoxOf(draft, "T001") is { Done: true, OtherLanguage: false, Included: false });
    }

    [Theory]
    [InlineData(false)]   // 제목·글 창
    [InlineData(true)]    // 효과음 창
    public void Reset_BackToTheFirstPicks(bool sfxKinds)
    {
        // [초기화]는 창을 처음 연 때의 고르기로 — 뺀 제목은 다시 고르고, 골라 둔 그림 속 글은 다시 안 고르고, 이 창에서 그린 글 상자는 고른 채. 처음부터 안 고른 글을 고르기만 한 것은 [초기화]할 것이 아님
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)] });
        var draft = SfxReviewDraft.Build([a], sfxKinds);
        var first = Picks(draft.Pages[0]);
        Assert.Equal(sfxKinds ? ["T001-", "T002-"] : ["T001+", "T002-"], first);
        draft.AddKind = TextKind.Art;
        var drawn = draft.AddBox(0, new SfxBox(500, 700, 80, 40))!;
        draft.Toggle(0, "T002");
        Assert.False(draft.CanReset);
        if (!sfxKinds)
        {
            draft.Toggle(0, "T001");
            Assert.True(draft.CanReset);
        }

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.Equal(sfxKinds ? 0 : 1, restore.Count);   // 다시 고른 수 = 뺐던 제목
        Assert.Equal([.. first, drawn + "+"], Picks(draft.Pages[0]));
        Assert.False(draft.CanReset);
    }

    [Fact]
    public void Build_BrokenTextRecord_BlocksOnlyTexts()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var json = TextSidecar.JsonPathFor(a.OutPath);
        File.WriteAllText(json, "{ broken");

        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.Pages[0] is { Ready: true, Problem: not null });   // 글 기록의 까닭은 알리고
        Assert.Equal(["FX001", "FX002"], Ids(draft.Pages[0]));               // 효과음 상자는 그대로
        draft.SetKind(0, "FX001", TextKind.Title);
        Assert.Equal(SfxKind.Sfx, BoxOf(draft, "FX001").Kind);               // 글로는 못 옮김 (깨진 기록을 덮게 됨)
        draft.AddKind = TextKind.Art;
        Assert.Null(draft.AddBox(0, new SfxBox(500, 500, 40, 40)));
        draft.AddKind = SfxKind.Sfx;
        var added = draft.AddBox(0, new SfxBox(500, 500, 40, 40));
        Assert.NotNull(added);                                               // 효과음 손 상자는 그림
        Assert.True(draft.Delete(0, "FX002"));
        var commit = draft.Commit();
        Assert.True(commit.Ok);
        Assert.Equal(["FX002"], SfxOf(a).DismissedRegionIds);                 // 효과음 편집은 저장
        Assert.Equal(["FX001", added], commit.Selected.Single().Targets.Select(c => c.RegionId));
        Assert.Equal("{ broken", File.ReadAllText(json));                     // 깨진 기록은 안 덮음
    }

    [Fact]
    public void Build_LockedTextRecord_BlocksOnlyTexts()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });

        // 다른 프로그램이 글 기록을 쥔 채
        using (new FileStream(TextSidecar.JsonPathFor(a.OutPath), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var draft = SfxReviewDraft.Build([a]);

            Assert.True(draft.Pages[0] is { Ready: true, Problem: not null });
            Assert.Equal(["FX001", "FX002"], Ids(draft.Pages[0]));
            Assert.True(draft.Delete(0, "FX002"));
            Assert.True(draft.Commit().Ok);   // 쥔 채로도 효과음 편집은 저장 (글 기록은 안 읽음)
        }

        Assert.Equal(["FX002"], SfxOf(a).DismissedRegionIds);
    }


    // 효과음 기록이 깨졌으면 효과음 상자만 뺌 — 끝난 제목은 그대로 보여 되돌리기·다시 보내기에 닿음
    [Fact]
    public void Build_BrokenSfxRecord_BlocksOnlySfx()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, auto: true), Txt("T002", TextKind.Art, 300)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });
        var json = SfxSidecar.JsonPathFor(a.OutPath);
        File.WriteAllText(json, "{ broken");

        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.Pages[0] is { Ready: true, SfxReady: false, TextReady: true, Problem: not null });   // 효과음 기록의 까닭은 알리고
        Assert.Equal(["T001", "T002"], Ids(draft.Pages[0]));                                                     // 글 상자는 그대로
        Assert.True(BoxOf(draft, "T001").Done);
        draft.SetKind(0, "T002", SfxKind.Sfx);
        Assert.Equal(TextKind.Art, BoxOf(draft, "T002").Kind);                 // 효과음으로는 못 옮김 (깨진 기록을 덮게 됨)
        draft.AddKind = SfxKind.Sfx;
        Assert.Null(draft.AddBox(0, new SfxBox(500, 700, 40, 40)));
        draft.AddKind = TextKind.Art;
        Assert.NotNull(draft.AddBox(0, new SfxBox(500, 700, 40, 40)));         // 글 손 상자는 그림
        Assert.True(draft.Delete(0, "T002"));
        Assert.True(draft.Commit().Ok);
        Assert.Equal(["T002"], TextOf(a).DismissedRegionIds);                  // 글 편집은 저장
        Assert.Equal("{ broken", File.ReadAllText(json));                      // 깨진 기록은 안 덮음
    }

    [Fact]
    public void Build_LockedSfxRecord_BlocksOnlySfx()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, auto: true)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });

        // 다른 프로그램이 효과음 기록을 쥔 채
        using (new FileStream(SfxSidecar.JsonPathFor(a.OutPath), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var draft = SfxReviewDraft.Build([a]);

            Assert.True(draft.Pages[0] is { Ready: true, SfxReady: false, Problem: not null });
            Assert.Equal(["T001"], Ids(draft.Pages[0]));
        }
    }

    // 두 기록을 다 못 읽으면 상자 없이 두 까닭을 다 보임
    [Fact]
    public void Build_BothRecordsBroken_ShowsBothReasons()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        File.WriteAllText(SfxSidecar.JsonPathFor(a.OutPath), "{ broken");
        File.WriteAllText(TextSidecar.JsonPathFor(a.OutPath), "{ broken");
        string textWhy = Assert.Throws<InvalidDataException>(() => TextSidecar.Load(a.OutPath, a.Source)).Message;
        string sfxWhy = Assert.Throws<InvalidDataException>(() => SfxSidecar.Load(a.OutPath, a.Source)).Message;

        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.Pages[0] is { Ready: false, Boxes.Count: 0 });
        Assert.Equal(textWhy + "\n" + sfxWhy, draft.Pages[0].Problem);
    }

    // ── 종류 바꾸기 ──

    [Fact]
    public void SetKind_SfxToTitle_MovesOnCommit()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10, "ドン"), Fx("FX002", 300)] }, null);   // 글 기록이 없는 쪽
        var draft = SfxReviewDraft.Build([a]);

        draft.SetKind(0, "FX001", TextKind.Title);

        Assert.Equal(TextKind.Title, BoxOf(draft, "FX001").Kind);
        Assert.False(File.Exists(TextSidecar.JsonPathFor(a.OutPath)));   // [시작] 전에는 안 씀
        var commit = draft.Commit();
        Assert.True(commit.Ok);
        Assert.Equal(["FX001"], SfxOf(a).DismissedRegionIds);
        Assert.Equal(new TextRegion("TM001", TextKind.Title, new SfxBox(10, 100, 50, 60), "", "sfx:FX001"), Assert.Single(TextOf(a).ManualRegions));
        var page = Assert.Single(commit.Selected);
        Assert.Equal(["FX002"], page.Targets.Select(t => t.RegionId));
        Assert.Equal([new TextTarget("TM001", TextKind.Title, new SfxBox(10, 100, 50, 60), null, false)], page.Texts!);
        Assert.True(BoxOf(draft, "TM001") is { Kind: TextKind.Title, Manual: true, Touched: true, New: false });   // 저장한 뒤에는 글 손 상자
        var sfx = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));
        var text = File.ReadAllText(TextSidecar.JsonPathFor(a.OutPath));
        Assert.True(draft.Commit().Ok);                                   // 다시 저장해도 두 번 안 옮김
        Assert.Equal((sfx, text), (File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)), File.ReadAllText(TextSidecar.JsonPathFor(a.OutPath))));
    }

    [Fact]
    public void SetKind_TitleToSfx_MovesOnCommit()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100, "題名"), Txt("T002", TextKind.Art, 300)] });   // 효과음 기록이 없는 쪽
        var draft = SfxReviewDraft.Build([a]);
        draft.SetAll(true);   // 효과음 창의 글은 처음에 안 고름

        draft.SetKind(0, "T001", SfxKind.Sfx);
        var commit = draft.Commit();

        Assert.Equal(["T001"], TextOf(a).DismissedRegionIds);
        var m = Assert.Single(SfxOf(a).ManualRegions);
        Assert.Matches("^manual-[0-9a-f]{8}$", m.Id);
        Assert.Equal([new TextSfxMove("T001", m.Id)], TextOf(a).SfxMoves);   // 글 기록에 옮긴 자리를 적음 ([초기화]가 되돌림)
        Assert.Equal(Spot(100), m.Box);
        Assert.False(SfxOf(a).EffectsFound);   // 상자만 담은 기록 — 다음 Carrot 방식 번역이 찾음
        var page = Assert.Single(commit.Selected);
        Assert.Equal([new SfxCandidate(m.Id, Spot(100), 1, null, true)], page.Targets);
        Assert.Equal(["T002"], page.Texts!.Select(t => t.RegionId));
        Assert.True(BoxOf(draft, m.Id) is { Kind: SfxKind.Sfx, Manual: true, New: false });
    }

    [Fact]
    public void SetKind_TitleToArt_Override()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100)],
            ManualRegions = [Txt("TM001", TextKind.Art, 600)],
            KindOverrides = [new("T001", TextKind.Title, At)],
        });
        var draft = SfxReviewDraft.Build([a]);
        draft.SetAll(true);   // 효과음 창의 글은 처음에 안 고름

        draft.SetKind(0, "T001", TextKind.Art);
        draft.SetKind(0, "TM001", TextKind.Title);
        var commit = draft.Commit();

        var saved = TextOf(a);
        Assert.Equal([("T001", TextKind.Art), ("TM001", TextKind.Title)], saved.KindOverrides.Select(k => (k.RegionId, k.Kind)));   // 그 후보의 앞 고침은 갈아 끼움
        Assert.Equal(TextKind.Art, saved.ManualRegions.Single().Kind);   // 손 상자도 종류 고침으로 (자동 고르기가 사용자의 손짓을 봄)
        Assert.Equal(TextKind.Title, saved.Regions.Single().Kind);
        Assert.Empty(saved.DismissedRegionIds);
        Assert.False(File.Exists(SfxSidecar.JsonPathFor(a.OutPath)));
        Assert.Equal([("T001", TextKind.Art), ("TM001", TextKind.Title)], commit.Selected.Single().Texts!.Select(t => (t.RegionId, t.Kind)));
    }

    [Fact]
    public void SetKind_CountsAsEdit()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var json = TextSidecar.JsonPathFor(a.OutPath);
        var before = File.ReadAllText(json);

        // 바꿨다 되돌리면 고친 것이 아님
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "T001", TextKind.Art);
        draft.SetKind(0, "T001", TextKind.Title);
        Assert.True(draft.Commit().Ok);
        Assert.Equal(before, File.ReadAllText(json));

        // 종류만 바꿔도 저장함
        draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "T001", TextKind.Art);
        Assert.True(draft.Commit().Ok);
        var after = File.ReadAllText(json);
        Assert.NotEqual(before, after);
        Assert.True(draft.Commit().Ok);   // 저장한 종류가 다음 저장의 기준
        Assert.Equal(after, File.ReadAllText(json));
    }

    [Fact]
    public void SetKind_DoneText_StaysAText()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });
        var draft = SfxReviewDraft.Build([a]);

        draft.SetKind(0, "T001", SfxKind.Sfx);
        Assert.Equal(TextKind.Title, BoxOf(draft, "T001").Kind);   // 끝난 글은 효과음으로 못 옮김 (결과가 기록에서 떨어짐)
        draft.SetKind(0, "T001", TextKind.Art);
        Assert.Equal(TextKind.Art, BoxOf(draft, "T001").Kind);     // 제목 ↔ 그림 속 글은 됨
        draft.SetKind(0, "FX001", "logo");
        Assert.Equal(SfxKind.Sfx, BoxOf(draft, "FX001").Kind);    // 모르는 종류는 안 받음
    }

    [Fact]
    public void Reset_UndoesMoves()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] },
            r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 600)] });
        var first = SfxReviewDraft.Build([a]);
        first.SetKind(0, "FX001", TextKind.Title);
        first.SetKind(0, "T002", SfxKind.Sfx);
        Assert.True(first.Commit().Ok);
        var moved = SfxOf(a).ManualRegions.Single().Id;   // T002에서 옮긴 효과음 손 상자
        var draft = SfxReviewDraft.Build([a]);
        Assert.Equal(["FX002", moved, "T001", "TM001"], Ids(draft.Pages[0]));
        Assert.True(draft.CanReset);
        draft.SetKind(0, "FX002", TextKind.Art);           // 저장 안 한 종류 바꿈은 남음

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.Equal(1, restore.Count);                    // 다시 고른 후보 = FX001 (효과음 창의 글 T002는 다시 보이기만 함)
        Assert.Empty(SfxOf(a).DismissedRegionIds);         // 효과음 지운 표시를 되살림
        Assert.Empty(SfxOf(a).ManualRegions);              // 글에서 옮겨 지은 효과음 손 상자는 거둠
        Assert.Empty(TextOf(a).DismissedRegionIds);        // 글 지운 표시를 되살림
        Assert.Empty(TextOf(a).ManualRegions);             // 효과음에서 옮긴 글 손 상자는 거둠
        Assert.Empty(TextOf(a).SfxMoves);
        Assert.Equal(["FX001", "FX002", "T001", "T002"], Ids(draft.Pages[0]));
        Assert.Equal([SfxKind.Sfx, TextKind.Art, TextKind.Title, TextKind.Art], Kinds(draft.Pages[0]));
        Assert.False(draft.CanReset);
    }

    [Fact]
    public void Reset_RoundTrip_LeavesTheOriginalRecords()
    {
        // 옮김 → 저장 → [초기화] → 저장 = 두 기록이 처음과 바이트까지 같음
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] },
            r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 600)] });
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        var textJson = TextSidecar.JsonPathFor(a.OutPath);
        var (sfxBefore, textBefore) = (File.ReadAllBytes(sfxJson), File.ReadAllBytes(textJson));
        var first = SfxReviewDraft.Build([a]);
        first.SetKind(0, "FX001", TextKind.Title);
        first.SetKind(0, "T002", SfxKind.Sfx);
        Assert.True(first.Commit().Ok);
        Assert.NotEqual(sfxBefore, File.ReadAllBytes(sfxJson));
        Assert.NotEqual(textBefore, File.ReadAllBytes(textJson));

        var draft = SfxReviewDraft.Build([a]);
        Assert.True(draft.RestoreDismissed().Ok);
        Assert.True(draft.Commit().Ok);

        Assert.Equal(sfxBefore, File.ReadAllBytes(sfxJson));
        Assert.Equal(textBefore, File.ReadAllBytes(textJson));
        Assert.Equal(["FX001", "FX002", "T001", "T002"], Ids(draft.Pages[0]));
        Assert.Equal([SfxKind.Sfx, SfxKind.Sfx, TextKind.Title, TextKind.Art], Kinds(draft.Pages[0]));
    }

    [Fact]
    public void Reset_RoundTrip_OneWayMoves()
    {
        // 한쪽으로만 옮긴 쪽들 — 효과음 → 글만(a), 글 → 효과음만(b)
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var b = Page(dir, "b", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 600)] }) with { PageIndex = 1 };
        string[] files = [SfxSidecar.JsonPathFor(a.OutPath), TextSidecar.JsonPathFor(a.OutPath), SfxSidecar.JsonPathFor(b.OutPath), TextSidecar.JsonPathFor(b.OutPath)];
        var before = files.Select(File.ReadAllBytes).ToList();
        var first = SfxReviewDraft.Build([a, b]);
        first.SetKind(0, "FX002", TextKind.Art);
        first.SetKind(1, "T002", SfxKind.Sfx);
        Assert.True(first.Commit().Ok);

        var draft = SfxReviewDraft.Build([a, b]);
        Assert.True(draft.RestoreDismissed().Ok);

        Assert.All(Enumerable.Range(0, files.Length), i => Assert.Equal(before[i], File.ReadAllBytes(files[i])));
        Assert.Equal(["FX001", "FX002", "T001"], Ids(draft.Pages[0]));
        Assert.Equal(["FX001", "T001", "T002"], Ids(draft.Pages[1]));
    }

    [Fact]
    public void Reset_RoundTrip_ChainedMoves()
    {
        // 글 → 효과음 → (다음 창에서) 글로 다시 옮긴 것도 [초기화] 한 번이면 처음 그대로
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 600)] });
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        var textJson = TextSidecar.JsonPathFor(a.OutPath);
        var (sfxBefore, textBefore) = (File.ReadAllBytes(sfxJson), File.ReadAllBytes(textJson));
        var first = SfxReviewDraft.Build([a]);
        first.SetKind(0, "T002", SfxKind.Sfx);
        Assert.True(first.Commit().Ok);
        var second = SfxReviewDraft.Build([a]);
        second.SetKind(0, SfxOf(a).ManualRegions.Single().Id, TextKind.Title);
        Assert.True(second.Commit().Ok);

        var draft = SfxReviewDraft.Build([a]);
        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Equal(sfxBefore, File.ReadAllBytes(sfxJson));
        Assert.Equal(textBefore, File.ReadAllBytes(textJson));
        Assert.Equal(["FX001", "T001", "T002"], Ids(draft.Pages[0]));
    }

    [Fact]
    public void Reset_KeepsMovesItCannotUndo()
    {
        // 옮긴 것이 끝났으면 둘 다 남김 (그림이 두 번 얹히지 않게): 효과음 → 끝난 글(TM001)이면 FX001을, 글 → 끝난 효과음(manual-aaaaaaaa)이면 T003을,
        // 글 → 효과음 → 끝난 글(TM003)이면 T004를 안 되살림. 온 곳이 없어진 글(TM002)도 남김
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with
        {
            Regions = [Fx("FX001", 10), Fx("FX002", 300)],
            ManualRegions = [new("manual-aaaaaaaa", Spot(300), At), new("manual-bbbbbbbb", Spot(700), At)],
            DismissedRegionIds = ["FX001", "FX002", "manual-bbbbbbbb"],
            ResolvedRegions = [new("manual-aaaaaaaa", "sfx-manual-aaaaaaaa", At)],
        }, r => r with
        {
            Regions = [Txt("T003", TextKind.Title, 300), Txt("T004", TextKind.Art, 700)],
            ManualRegions = [Txt("TM001", TextKind.Title, 10, origin: "sfx:FX001"), Txt("TM002", TextKind.Art, 300, origin: "sfx:FX009"),
                Txt("TM003", TextKind.Title, 700, origin: "sfx:manual-bbbbbbbb")],
            DismissedRegionIds = ["T003", "T004"],
            ResolvedRegions = [new("TM001", "txt-TM001", false, At), new("TM003", "txt-TM003", false, At)],
            SfxMoves = [new("T003", "manual-aaaaaaaa"), new("T004", "manual-bbbbbbbb")],
        });
        // 두 걸음: FX001 → 제목(TM001) → 효과음(manual-cccccccc, 끝남) — 되돌리면 FX001이 끝난 그림 위에 올라옴
        var b = Page(dir, "b", r => r with
        {
            Regions = [Fx("FX001", 10)],
            ManualRegions = [new("manual-cccccccc", new SfxBox(10, 100, 50, 60), At)],
            DismissedRegionIds = ["FX001"],
            ResolvedRegions = [new("manual-cccccccc", "sfx-manual-cccccccc", At)],
        }, r => r with
        {
            ManualRegions = [Txt("TM001", TextKind.Title, 10, origin: "sfx:FX001")],
            DismissedRegionIds = ["TM001"],
            SfxMoves = [new("TM001", "manual-cccccccc")],
        }) with { PageIndex = 1 };
        // 세 걸음: FX001 → 제목(TM001) → 효과음(manual-dddddddd) → 제목(TM002, 끝남 — 결과는 떨어진 자리라 겹침 규칙과 따로 봄)
        var c = Page(dir, "c", r => r with
        {
            Regions = [Fx("FX001", 10)],
            ManualRegions = [new("manual-dddddddd", new SfxBox(10, 100, 50, 60), At)],
            DismissedRegionIds = ["FX001", "manual-dddddddd"],
        }, r => r with
        {
            ManualRegions = [Txt("TM001", TextKind.Title, 10, origin: "sfx:FX001"), Txt("TM002", TextKind.Title, 10, origin: "sfx:manual-dddddddd")],
            DismissedRegionIds = ["TM001"],
            ResolvedRegions = [new("TM002", "txt-TM002", false, At)],
            Blocks = [new SfxBlock("txt-TM002", "TM002", Spot(800))],
            SfxMoves = [new("TM001", "manual-dddddddd")],
        }) with { PageIndex = 2 };
        // 네 걸음: FX001 → TM001 → manual-eeeeeeee → TM002 → manual-ffffffff(끝남) — 끝난 것이 사슬 끝이라 몇 번을 거슬러야 다 앎
        var e = Page(dir, "e", r => r with
        {
            Regions = [Fx("FX001", 10)],
            ManualRegions = [new("manual-eeeeeeee", new SfxBox(10, 100, 50, 60), At), new("manual-ffffffff", new SfxBox(10, 100, 50, 60), At)],
            DismissedRegionIds = ["FX001", "manual-eeeeeeee"],
            ResolvedRegions = [new("manual-ffffffff", "sfx-manual-ffffffff", At)],
        }, r => r with
        {
            ManualRegions = [Txt("TM001", TextKind.Title, 10, origin: "sfx:FX001"), Txt("TM002", TextKind.Title, 10, origin: "sfx:manual-eeeeeeee")],
            DismissedRegionIds = ["TM001", "TM002"],
            SfxMoves = [new("TM001", "manual-eeeeeeee"), new("TM002", "manual-ffffffff")],
        }) with { PageIndex = 3 };
        string[] chains = [SfxSidecar.JsonPathFor(b.OutPath), TextSidecar.JsonPathFor(b.OutPath), SfxSidecar.JsonPathFor(c.OutPath), TextSidecar.JsonPathFor(c.OutPath),
            SfxSidecar.JsonPathFor(e.OutPath), TextSidecar.JsonPathFor(e.OutPath)];
        var chainsBefore = chains.Select(File.ReadAllBytes).ToList();
        var draft = SfxReviewDraft.Build([a, b, c, e]);

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.All(Enumerable.Range(0, chains.Length), i => Assert.Equal(chainsBefore[i], File.ReadAllBytes(chains[i])));   // 사슬은 두 기록 다 그대로
        Assert.Empty(draft.Pages[1].Boxes);
        Assert.Equal(["TM002"], Ids(draft.Pages[2]));
        Assert.Equal(["FX001", "manual-bbbbbbbb"], SfxOf(a).DismissedRegionIds);   // FX002만 되살림
        Assert.Equal(["manual-aaaaaaaa", "manual-bbbbbbbb"], SfxOf(a).ManualRegions.Select(m => m.Id));
        Assert.Equal(["T003", "T004"], TextOf(a).DismissedRegionIds);
        Assert.Equal(["TM001", "TM002", "TM003"], TextOf(a).ManualRegions.Select(m => m.Id));
        Assert.Equal(2, TextOf(a).SfxMoves.Count);
        Assert.Equal(["FX002", "TM001", "TM002", "TM003"], Ids(draft.Pages[0]));
        Assert.False(BoxOf(draft, "TM001").Included);   // 다시 지어도 끝난 글은 안 고름
    }

    [Fact]
    public void Reset_NonReview_StaysWithoutSfx()
    {
        // 다른 방식의 창은 [초기화]도 효과음 기록을 안 건드리고, 다시 지어도 효과음 상자가 안 생김
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)], ManualRegions = [new("manual-cccccccc", Spot(500), At)], DismissedRegionIds = ["FX002"] },
            r => r with
            {
                Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300), Txt("T003", TextKind.Art, 500)],
                DismissedRegionIds = ["T002", "T003"],
                SfxMoves = [new("T003", "manual-cccccccc")],   // 효과음으로 옮긴 것은 효과음 기록을 못 건드리니 그대로 둠
            });
        var sfxJson = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));
        var draft = SfxReviewDraft.Build([a], sfxKinds: false);

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Equal(["T001", "T002"], Ids(draft.Pages[0]));
        Assert.Equal(["T003"], TextOf(a).DismissedRegionIds);
        Assert.Single(TextOf(a).SfxMoves);
        Assert.Equal(sfxJson, File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)));
    }

    [Fact]
    public void Reset_KeepsSfxUnderAFinishedText()
    {
        // 글을 보낼 때 겹쳐 뺀 효과음은 [초기화]로도 안 되살림 (효과음 보내기는 끝난 글과의 겹침을 안 봐 그림이 두 번 얹힘) — 글 기록이 없는 쪽은 전처럼
        using var dir = new TempDir();
        Func<SfxSidecar, SfxSidecar> sfx = r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)], DismissedRegionIds = ["FX001", "FX002"] };
        var a = Page(dir, "a", sfx, r => r with
        {
            Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(0, 90, 80, 80))],
            ResolvedRegions = [new("T001", "txt-T001", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", new SfxBox(0, 90, 80, 80))],
        });
        var plain = Page(dir, "b", sfx, null) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, plain]);

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Equal(["FX001"], SfxOf(a).DismissedRegionIds);   // 끝난 제목 밑의 FX001은 둠
        Assert.Empty(SfxOf(plain).DismissedRegionIds);
    }

    [Fact]
    public void Reset_KeepsSfxUnderTheSentBoxOfAFinishedText()
    {
        // 그린 글자가 보낸 상자보다 작게 놓여도 보낼 때 뺀 효과음(보낸 상자와 겹침)은 안 되살림
        using var dir = new TempDir();
        Func<SfxSidecar, SfxSidecar> sfx = r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)], DismissedRegionIds = ["FX001", "FX002"] };
        var a = Page(dir, "a", sfx, r => r with
        {
            Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(0, 90, 80, 80))],
            ResolvedRegions = [new("T001", "txt-T001", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", new SfxBox(62, 92, 16, 16), SourceBox: new SfxBox(0, 90, 80, 80))],
        });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Equal(["FX001"], SfxOf(a).DismissedRegionIds);   // 그린 글자 밖이어도 보낸 상자 밑이라 둠
    }

    [Fact]
    public void Reset_KeepsSfxUnderTheDrawnLetteringOutsideTheSentBox()
    {
        // 그린 글자가 보낸 상자 밖으로 삐져나온 자리의 효과음도 안 되살림 (그 위에 그림이 얹혀 있음)
        using var dir = new TempDir();
        Func<SfxSidecar, SfxSidecar> sfx = r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)], DismissedRegionIds = ["FX001", "FX002"] };
        var a = Page(dir, "a", sfx, r => r with
        {
            Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(62, 92, 16, 16))],
            ResolvedRegions = [new("T001", "txt-T001", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", new SfxBox(0, 90, 80, 80), SourceBox: new SfxBox(62, 92, 16, 16))],
        });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Equal(["FX001"], SfxOf(a).DismissedRegionIds);   // 보낸 상자 밖이어도 그린 글자 밑이라 둠
    }

    [Fact]
    public void Build_OffTextRecord_NoTextBoxes()
    {
        // 번역본 작업이 끈 글 기록은 없는 셈 — 글 상자도, 글로 옮기기·글 손 상자도 없음 (창에서 보내면 기록이 다시 켜짐)
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] },
            r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 500)], DismissedRegionIds = ["T002"], Off = true });
        var textJson = TextSidecar.JsonPathFor(a.OutPath);
        var before = File.ReadAllText(textJson);

        var draft = SfxReviewDraft.Build([a]);

        Assert.Equal(["FX001", "FX002"], Ids(draft.Pages[0]));
        Assert.Equal(0, draft.TextCandidateCount);
        draft.SetKind(0, "FX001", TextKind.Title);
        Assert.Equal(SfxKind.Sfx, BoxOf(draft, "FX001").Kind);
        draft.AddKind = TextKind.Art;
        Assert.Null(draft.AddBox(0, new SfxBox(500, 500, 40, 40)));
        draft.Delete(0, "FX002");
        Assert.True(draft.Commit().Ok);
        Assert.True(draft.RestoreDismissed().Ok);                // 효과음만 되살리고 글 기록은 안 건드림
        Assert.Empty(SfxOf(a).DismissedRegionIds);
        Assert.Equal(before, File.ReadAllText(textJson));
    }

    [Fact]
    public void Reset_RevivesTextDismissals()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)],
            DismissedRegionIds = ["T002", "T009"],
        });
        var draft = SfxReviewDraft.Build([a]);
        Assert.True(draft.CanReset);   // 글 기록의 삭제만 있어도 되살릴 것이 있음

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.Equal(0, restore.Count);                         // 효과음 창의 글은 되살려도 안 고름
        Assert.Equal(["T009"], TextOf(a).DismissedRegionIds);   // 모르는 후보의 삭제는 둠
        Assert.Equal(["T001", "T002"], Ids(draft.Pages[0]));
        Assert.False(draft.CanReset);
    }

    [Fact]
    public void Reset_UnchangedPageWithNothingToRevive_NotReadAgain()
    {
        // [초기화]는 기록을 쓴 쪽만 디스크에서 다시 짓고, 지은 뒤로 판이 그대로이고 되살릴 것이 없던 쪽은 기록을 다시 안 읽고(원고 지문을 다시 안 냄) 초안에서 처음 고르기로 되돌림
        // — b의 원고를 바꿔 둔 것은 다시 읽었는지 보려는 것 (원고는 판에 안 들어 판은 그대로, 다시 읽으면 남의 기록이 되어 글 상자가 빠짐)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Title, 300)], DismissedRegionIds = ["T002"] });
        var b = Page(dir, "b", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)] }) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, b], sfxKinds: false);
        draft.Toggle(1, "T001");
        draft.Toggle(1, "T002");
        string revision = draft.Pages[1].Revision;
        using (var img = new Mat(40, 40, MatType.CV_8UC3, new Scalar(10, 20, 30))) Assert.True(ImgIo.Write(b.Source, img));
        Assert.Equal(revision, SfxPending.Revision(b.OutPath));   // 전제: 원고는 판에 안 듦

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.Equal(2, restore.Count);                              // 되살린 a의 T002 + 다시 고른 b의 T001
        Assert.Empty(TextOf(a).DismissedRegionIds);
        Assert.Equal(["T001+", "T002+"], Picks(draft.Pages[0]));     // 쓴 쪽은 디스크에서 다시 지음
        Assert.Equal(["T001+", "T002-"], Picks(draft.Pages[1]));     // 안 쓴 쪽은 초안에서 처음 고르기로
        Assert.Equal(revision, draft.Pages[1].Revision);
    }

    [Fact]
    public void Reset_PageChangedOutside_RebuiltFromDisk()
    {
        // 창이 열린 동안 바뀐 쪽은 되살릴 것이 없어도 전처럼 디스크에서 다시 지음 (새 판·새 후보)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var draft = SfxReviewDraft.Build([a], sfxKinds: false);
        draft.Toggle(0, "T001");
        TextSidecar.Write(a.OutPath, TextOf(a) with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Title, 300)] });

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Equal(["T001+", "T002+"], Picks(draft.Pages[0]));
        Assert.Equal(SfxPending.Revision(a.OutPath), draft.Pages[0].Revision);
    }

    [Fact]
    public void Reset_PageThatBecameReady_RebuiltFromDisk()
    {
        // 상자를 못 두던 쪽은 [초기화] 때 전처럼 디스크에서 다시 지음 — 그사이 결과 그림이 생겼으면 상자가 보임 (결과 그림은 판에 안 듦)
        using var dir = new TempDir();
        var a = AsIsPage(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] }, copy: false);
        var draft = SfxReviewDraft.Build([a], sfxKinds: false);
        Assert.False(draft.Pages[0].Ready);
        File.Copy(a.Source, PipelineRunner.AsIsPathFor(a.OutPath, a.Source));

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.True(draft.Pages[0].Ready);
        Assert.Equal(["T001+"], Picks(draft.Pages[0]));
    }

    // ── 저장과 낡음 ──

    [Fact]
    public void Commit_ReturnsTextTargets()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, "題名", auto: true), Txt("T002", TextKind.Art, 300, "看板"), Txt("T003", TextKind.Art, 600, "x")],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });
        var b = Page(dir, "b", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100, "題")] }) with { PageIndex = 1 };
        var c = Page(dir, "c", r => r with { Regions = [Fx("FX001", 10)] }, null) with { PageIndex = 2 };
        var draft = SfxReviewDraft.Build([a, b, c]);
        draft.SetAll(true);                                        // 효과음 창의 글은 처음에 안 고름
        draft.Toggle(0, "T001");                                   // 끝난 제목을 골라 다시 보냄
        draft.MoveBox(0, "T002", new SfxBox(310, 510, 80, 40));   // 고친 상자는 판독 없음
        draft.Toggle(0, "T003");                                   // 뺀 것은 안 보냄
        draft.Toggle(0, "FX001");

        var commit = draft.Commit();

        Assert.True(commit.Ok);
        Assert.Equal([0, 1, 2], commit.Selected.Select(p => p.PageIndex));
        var p0 = commit.Selected[0];
        Assert.Empty(p0.Targets);
        Assert.Equal(
        [
            new TextTarget("T001", TextKind.Title, Spot(100), "題名", true),
            new TextTarget("T002", TextKind.Art, new SfxBox(310, 510, 80, 40), null, false),
        ], p0.Texts!);
        Assert.Equal(SfxPending.Revision(a.OutPath), p0.Revision);
        Assert.Equal("T002", TextOf(a).RegionOverrides.Single().RegionId);   // 찾은 글의 상자 고침은 고친 상자로
        Assert.Equal([new TextTarget("T001", TextKind.Title, Spot(100), "題", false)], commit.Selected[1].Texts!);
        Assert.Null(commit.Selected[2].Texts);                               // 효과음뿐인 쪽은 전과 같음
        Assert.Equal(["FX001"], commit.Selected[2].Targets.Select(t => t.RegionId));
    }

    [Fact]
    public void Commit_NewTextIds_ContinueAfterUsed()
    {
        // 글 손 상자 id는 기록에 남은 id(지운 것·끝난 것 포함) 다음 번호 — 효과음 id(FX…·manual-…)와 머리말이 달라 안 겹침
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
        {
            ManualRegions = [Txt("TM001", TextKind.Art, 600)],
            DismissedRegionIds = ["TM003"],
            ResolvedRegions = [new("TM002", "txt-TM002", false, At)],
        });
        var draft = SfxReviewDraft.Build([a]);
        draft.SetAll(true);   // 효과음 창의 글은 처음에 안 고름
        draft.AddKind = TextKind.Art;
        Assert.Matches("^manual-[0-9a-f]{8}$", draft.AddBox(0, new SfxBox(500, 300, 40, 40)));   // 초안의 새 상자는 종류와 상관없이 같은 꼴
        draft.SetKind(0, "FX001", TextKind.Title);

        var commit = draft.Commit();

        Assert.Equal(["TM001", "TM004", "TM005"], TextOf(a).ManualRegions.Select(m => m.Id));
        Assert.Equal(["TM004", "TM001", "TM005"], commit.Selected.Single().Texts!.Select(t => t.RegionId));
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("box")]
    [InlineData("kind")]
    [InlineData("dismissed")]
    [InlineData("resolved")]
    [InlineData("block")]
    [InlineData("typed")]
    public void Commit_NewTextId_SkipsIdsTheRecordStillNames(string where)
    {
        // 기록이 아직 가리키는 id를 새 손 상자에 주면 그 상자가 곧바로 지운 것·끝난 것·고친 것으로 보임
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => where switch
        {
            "manual" => r with { ManualRegions = [Txt("TM007", TextKind.Art, 600)] },
            "box" => r with { RegionOverrides = [new("TM007", Spot(600), At)] },
            "kind" => r with { KindOverrides = [new("TM007", TextKind.Title, At)] },
            "dismissed" => r with { DismissedRegionIds = ["TM007"] },
            "resolved" => r with { ResolvedRegions = [new("TM007", "txt-TM007", false, At)] },
            "typed" => r with { UserTranslations = [new("TM007", "번역", At)] },
            _ => r with { Blocks = [new SfxBlock("txt-TM007", "TM007", Spot(600))] },
        });
        var draft = SfxReviewDraft.Build([a]);
        draft.AddKind = TextKind.Art;
        draft.AddBox(0, new SfxBox(500, 300, 40, 40));

        var commit = draft.Commit();

        Assert.Equal("TM008", commit.Selected.Single().Texts!.Last().RegionId);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);

    [Fact]
    public void Commit_TextWriteFails_RestoreReplacesTheFile()
    {
        // 효과음 기록은 임시 파일 뒤 바꿔치기로 되돌림 — 제자리에 덮어쓰면 저장했던 파일에 걸어 둔 이름도 옛 내용이 됨
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, null);
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        var before = File.ReadAllBytes(sfxJson);
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "FX001", TextKind.Title);
        Directory.CreateDirectory(TextSidecar.JsonPathFor(a.OutPath));   // 글 기록 자리를 폴더가 막음
        var saved = dir.At("saved.json");
        draft.RestoreOverride = (path, old) =>
        {
            Assert.True(CreateHardLink(saved, path, IntPtr.Zero), "전제: 임시 폴더가 하드 링크를 지원한다(NTFS)");
            SfxReviewDraft.PutBack(path, old);
        };

        Assert.ThrowsAny<Exception>(() => draft.Commit());

        Assert.Equal(before, File.ReadAllBytes(sfxJson));
        Assert.NotEqual(before, File.ReadAllBytes(saved));   // 저장했던 파일은 그대로 남음 = 바꿔치기
    }

    [Fact]
    public void Commit_TextWriteFails_NewSfxRecordRemoved()
    {
        // 효과음 기록이 없던 쪽 — 글 기록을 못 쓰면 새로 지은 효과음 기록을 지움
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)] });
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        var textJson = TextSidecar.JsonPathFor(a.OutPath);
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "T001", SfxKind.Sfx);

        // 다른 프로그램이 글 기록을 읽기로만 쥠 (읽기는 되고 쓰기는 안 됨)
        using (new FileStream(textJson, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => draft.Commit());

        Assert.False(File.Exists(sfxJson));
        Assert.True(draft.Commit().Ok);   // 풀린 뒤 다시 하면 됨
        Assert.Matches("^manual-[0-9a-f]{8}$", SfxOf(a).ManualRegions.Single().Id);
        Assert.Equal(["T001"], TextOf(a).DismissedRegionIds);
    }

    [Fact]
    public void Commit_TextOnlyWriteFails_SfxRecordUntouched()
    {
        // 글 기록만 쓰는 저장이 실패하면 효과음 기록은 건드리지 않음 (되돌릴 것이 없음)
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        var before = File.ReadAllBytes(sfxJson);
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "T001", TextKind.Art);

        using (new FileStream(TextSidecar.JsonPathFor(a.OutPath), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => draft.Commit());

        Assert.Equal(before, File.ReadAllBytes(sfxJson));
    }

    [Fact]
    public void Commit_RestoreFails_IsReported()
    {
        // 글 기록을 못 쓰고 효과음 기록도 못 되돌리면 그 까닭을 알림 (말없이 넘기지 않음)
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, null);
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "FX001", TextKind.Title);
        Directory.CreateDirectory(TextSidecar.JsonPathFor(a.OutPath));
        draft.RestoreOverride = (_, _) => throw new IOException("되돌리기 막힘");

        var ex = Assert.Throws<IOException>(() => draft.Commit());

        Assert.Contains("되돌리려 했지만", ex.Message);
        Assert.Contains("되돌리기 막힘", ex.Message);
        Assert.NotNull(ex.InnerException);   // 글 기록을 못 쓴 까닭
    }

    [Fact]
    public void Commit_TextWriteFails_SfxRecordUnchanged()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, null);
        var sfxJson = SfxSidecar.JsonPathFor(a.OutPath);
        var before = File.ReadAllBytes(sfxJson);
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "FX001", TextKind.Title);
        Directory.CreateDirectory(TextSidecar.JsonPathFor(a.OutPath));   // 글 기록 자리를 폴더가 막음 (읽기는 '없음', 쓰기는 실패)

        Assert.ThrowsAny<Exception>(() => draft.Commit());

        Assert.Equal(before, File.ReadAllBytes(sfxJson));   // 효과음 기록도 전 그대로 (옮긴 상자가 두 기록에서 다 사라지지 않게)
        Directory.Delete(TextSidecar.JsonPathFor(a.OutPath));
        Assert.True(draft.Commit().Ok);                     // 초안은 그대로라 다시 하면 됨
        Assert.Equal(["FX001"], SfxOf(a).DismissedRegionIds);
        Assert.Equal("sfx:FX001", TextOf(a).ManualRegions.Single().Origin);
    }

    [Fact]
    public void Revision_ChangesWithTextRecord()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, null);
        var r0 = SfxPending.Revision(a.OutPath);
        var draft = SfxReviewDraft.Build([a]);
        draft.Delete(0, "FX001");

        // 창이 열린 동안 작업 끝 제목 걸음이 글 기록을 씀
        TextSidecar.Write(a.OutPath, TextSidecar.For(a.Source) with { Regions = [Txt("T001", TextKind.Title, 100)] });
        var r1 = SfxPending.Revision(a.OutPath);
        TextSidecar.Write(a.OutPath, TextOf(a) with { ResolvedRegions = [new("T001", "txt-T001", true, At)] });
        var r2 = SfxPending.Revision(a.OutPath);

        Assert.NotEqual(r0, r1);
        Assert.NotEqual(r1, r2);
        var commit = draft.Commit();
        Assert.False(commit.Ok);
        Assert.Equal([0], commit.StalePages);
        Assert.Empty(SfxOf(a).DismissedRegionIds);   // 낡은 창은 아무것도 안 씀
    }

    [Fact]
    public void Revision_NoTextRecord_SameAsBefore()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)], Revision = "x" }, null);
        TextSidecar.Write(a.OutPath, TextSidecar.For(a.Source));   // 글 기록이 생겼다 지워져도
        File.Delete(TextSidecar.JsonPathFor(a.OutPath));

        // 전의 셈: 식자 정보·식자 전 원고·검열 제거 전 원고·마스크 기록·효과음 기록(판 칸 비움)
        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var sfx = JsonNode.Parse(File.ReadAllBytes(SfxSidecar.JsonPathFor(a.OutPath)))!.AsObject();
        sfx["Revision"] = "";
        var basePng = new FileInfo(LetterSidecar.BasePathFor(a.OutPath));
        var parts = $"letter:{Hash(File.ReadAllBytes(LetterSidecar.JsonPathFor(a.OutPath)))}\nbase:{basePng.Length}:{basePng.LastWriteTimeUtc.Ticks}\npre:-\nmask:-\n"
            + $"sfx:{Hash(Encoding.UTF8.GetBytes(sfx.ToJsonString()))}";

        Assert.Equal("page-v1:" + Hash(Encoding.UTF8.GetBytes(parts)), SfxPending.Revision(a.OutPath));
    }

    // ── 그 밖 ──

    [Fact]
    public void AddBox_UsesAddKind()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, null);
        var draft = SfxReviewDraft.Build([a]);
        Assert.Equal(SfxKind.Sfx, draft.AddKind);   // Review 창은 효과음으로 시작 (지금과 같게)

        draft.AddKind = TextKind.Title;
        var id = draft.AddBox(0, new SfxBox(500, 500, 40, 40))!;

        Assert.True(BoxOf(draft, id) is { Kind: TextKind.Title, New: true, Manual: true, Included: true });
        Assert.Equal(1, draft.CountOf(0, TextKind.Title));
        var commit = draft.Commit();
        Assert.Equal(new TextRegion("TM001", TextKind.Title, new SfxBox(500, 500, 40, 40)), Assert.Single(TextOf(a).ManualRegions));
        Assert.Empty(SfxOf(a).ManualRegions);
        var page = Assert.Single(commit.Selected);
        Assert.Equal([new TextTarget("TM001", TextKind.Title, new SfxBox(500, 500, 40, 40), null, false)], page.Texts!);
        Assert.Equal(["FX001"], page.Targets.Select(t => t.RegionId));
    }

    [Theory]
    [InlineData(SfxKind.Sfx, true, TextKind.Title)]
    [InlineData(TextKind.Title, true, TextKind.Art)]
    [InlineData(TextKind.Art, true, SfxKind.Sfx)]
    [InlineData(TextKind.Title, false, TextKind.Art)]
    [InlineData(TextKind.Art, false, TextKind.Title)]
    public void NextKind_Cycles(string kind, bool sfxKinds, string next) => Assert.Equal(next, SfxReviewDraft.NextKind(kind, sfxKinds));

    [Fact]
    public void MoveBox_ManualText_ChangesItsBox()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)], ManualRegions = [Txt("TM001", TextKind.Art, 600)] });
        var draft = SfxReviewDraft.Build([a]);

        draft.MoveBox(0, "TM001", new SfxBox(610, 510, 80, 40));
        draft.MoveBox(0, "T001", new SfxBox(110, 510, 80, 40));
        draft.Commit();

        var saved = TextOf(a);
        Assert.Equal(new SfxBox(610, 510, 80, 40), saved.ManualRegions.Single().Box);   // 손 상자는 그 상자를 바로 고침 (자동 고르기가 저장된 상자를 봄)
        Assert.Equal(Spot(100), saved.Regions.Single().Box);                            // 찾은 후보는 그대로
        var o = Assert.Single(saved.RegionOverrides);                                   // 찾은 후보만 고친 상자로
        Assert.Equal(("T001", new SfxBox(110, 510, 80, 40)), (o.RegionId, o.Box));
    }

    [Fact]
    public void Delete_DoneText_Refused()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });
        var draft = SfxReviewDraft.Build([a]);

        Assert.False(draft.Delete(0, "T001"));   // 끝난 글은 못 지움 (지우면 결과가 창에서 사라져 되돌릴 수 없음)
        Assert.True(draft.Delete(0, "T002"));
        draft.Commit();

        Assert.Equal(["T002"], TextOf(a).DismissedRegionIds);
    }

    [Fact]
    public void Delete_AfterKindChange_DropsTheChange()
    {
        // 지운 후보의 종류 바꿈은 버림 (지운 것만 저장, [초기화]로 되살리면 원래 종류)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)] });
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "T001", TextKind.Art);
        draft.Delete(0, "T001");

        draft.Commit();

        Assert.Equal(["T001"], TextOf(a).DismissedRegionIds);
        Assert.Empty(TextOf(a).KindOverrides);
        Assert.Equal(TextKind.Title, BoxOf(draft, "T001").Kind);
    }

    [Fact]
    public void SetAll_LeavesDoneTextsOut()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });
        var draft = SfxReviewDraft.Build([a]);

        draft.SetAll(true);
        Assert.False(BoxOf(draft, "T001").Included);   // 전체 선택은 끝난 글을 다시 보내지 않음
        Assert.True(BoxOf(draft, "T002").Included);
        Assert.True(draft.Toggle(0, "T001"));           // 하나씩은 고름
        draft.SetAll(true);
        Assert.True(BoxOf(draft, "T001").Included);     // 고른 것은 그대로
        draft.SetAll(false);
        Assert.All(draft.Pages[0].Boxes, b => Assert.False(b.Included));
    }

    [Fact]
    public void CandidateCount_CountsOnlySfx_TextCountedApart()
    {
        // 효과음 수(효과음 실행의 '남은 수'·런처 배지)는 글 기록이 있어도 그대로, 대기 글은 따로 셈 (끝난 것·거절된 것은 빼고)
        using var dir = new TempDir();
        Func<SfxSidecar, SfxSidecar> sfx = r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300), Fx("FX003", 600)], DismissedRegionIds = ["FX003"] };
        var plain = Page(dir, "a", sfx, null);
        var withText = Page(dir, "b", sfx, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Title, 300), Txt("T003", TextKind.Art, 500), Txt("T004", TextKind.Art, 700)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
            Refused = [new TextRefusal(Spot(300), "되돌림", At)],
        });

        var alone = SfxReviewDraft.Build([plain]);
        var draft = SfxReviewDraft.Build([withText]);

        Assert.Equal((2, 2, 0), (alone.CandidateCount, alone.SelectedCount, alone.TextCandidateCount));
        Assert.Equal((2, 2, 2), (draft.CandidateCount, draft.SelectedCount, draft.TextCandidateCount));   // 대기 글 = T003·T004
        Assert.Equal((2, 2, 2), (draft.CountOf(0, SfxKind.Sfx), draft.CountOf(0, TextKind.Title), draft.CountOf(0, TextKind.Art)));   // 쪽 줄의 종류별 수는 끝난 글도 셈
        draft.Delete(0, "T003");
        Assert.Equal(1, draft.TextCandidateCount);
        draft.AddKind = TextKind.Title;
        draft.AddBox(0, new SfxBox(500, 300, 40, 40));
        Assert.Equal((2, 2), (draft.CandidateCount, draft.TextCandidateCount));   // 새 글 상자는 대기 글
    }

    [Fact]
    public void RebuildPage_RefreshesOnePage_KeepsOtherPagesEdits()
    {
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10), Fx("FX002", 300)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 600)],
            ResolvedRegions = [new("T001", "txt-T001", true, At)],
        });
        var b = Page(dir, "b", r => r with { Regions = [Fx("FX001", 10)] }, null) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, b]);
        draft.Delete(0, "FX002");                                    // 다시 짓는 쪽의 저장 안 한 편집
        draft.MoveBox(0, "T002", new SfxBox(610, 510, 80, 40));
        draft.Toggle(0, "T001");                                     // 끝난 제목을 다시 보내려고 골라 둠
        draft.AddKind = TextKind.Art;
        var added = draft.AddBox(0, new SfxBox(500, 300, 40, 40))!;
        draft.Delete(1, "FX001");                                    // 다른 쪽의 저장 안 한 편집
        // 창 밖에서 T001을 원문으로 되돌림 (결과를 빼고 거절로 남김)
        TextSidecar.Write(a.OutPath, TextOf(a) with { ResolvedRegions = [], Refused = [new TextRefusal(Spot(100), "되돌림", At)] });
        Assert.NotEqual(SfxPending.Revision(a.OutPath), draft.Pages[0].Revision);

        Assert.True(draft.RebuildPage(0));

        Assert.Equal(SfxPending.Revision(a.OutPath), draft.Pages[0].Revision);   // 그 쪽은 새 판
        Assert.True(BoxOf(draft, "T001") is { Done: false, Included: false });   // 되돌린 글은 새로 정함 (거절됨 — 골라 둔 것을 안 이어받음)
        Assert.True(BoxOf(draft, "FX002").Deleted);                              // 그 쪽의 저장 안 한 편집도 남음
        Assert.Equal(new SfxBox(610, 510, 80, 40), BoxOf(draft, "T002").Box);
        Assert.True(BoxOf(draft, added) is { New: true, Kind: TextKind.Art });
        Assert.True(draft.Pages[1].Boxes.Single().Deleted);                       // 다른 쪽은 그대로
        Assert.False(draft.RebuildPage(2));
        Assert.True(draft.Commit().Ok);                                           // 다시 지은 쪽도 낡지 않음
        Assert.Equal(["FX002"], SfxOf(a).DismissedRegionIds);
        Assert.Equal(["FX001"], SfxOf(b).DismissedRegionIds);
        Assert.Equal("T002", TextOf(a).RegionOverrides.Single().RegionId);
    }

    [Fact]
    public void RebuildPage_DropsKindsNoLongerAllowed()
    {
        using var dir = new TempDir();
        // a: 효과음으로 바꿔 둔 글이 그사이 끝남 — 끝난 글은 효과음이 될 수 없음
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] });
        // b: 그사이 식자 정보가 없어짐 — 효과음 상자는 못 둠 (글은 결과 그림이 있어 됨)
        var b = Page(dir, "b", r => r with { Regions = [Fx("FX001", 10)] }, r => r with { Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Art, 300)] }) with { PageIndex = 1 };
        var draft = SfxReviewDraft.Build([a, b]);
        draft.SetKind(0, "T001", SfxKind.Sfx);
        draft.SetKind(1, "T002", SfxKind.Sfx);
        var sfxBox = draft.AddBox(1, new SfxBox(500, 300, 40, 40))!;
        draft.AddKind = TextKind.Art;
        var textBox = draft.AddBox(1, new SfxBox(500, 600, 40, 40))!;
        TextSidecar.Write(a.OutPath, TextOf(a) with { ResolvedRegions = [new("T001", "txt-T001", true, At)] });
        File.Delete(LetterSidecar.BasePathFor(b.OutPath));

        Assert.True(draft.RebuildPage(0));
        Assert.True(draft.RebuildPage(1));

        Assert.True(BoxOf(draft, "T001") is { Kind: TextKind.Title, Done: true });
        Assert.Equal(["T001", "T002", textBox], Ids(draft.Pages[1]));   // 효과음 후보·효과음 손 상자는 빠지고 글 손 상자는 남음
        Assert.Equal(TextKind.Art, draft.Pages[1].Boxes[1].Kind);       // 효과음으로 바꿔 둔 것도 못 둠
        Assert.DoesNotContain(draft.Pages[1].Boxes, x => x.RegionId == sfxBox);
    }

    // ── 창이 보이는 글 ──

    [Fact]
    public void TagText_NamesTheKindAndWhereTheBoxStands()
    {
        // 꼬리표 글 — 끝난 글은 다른 언어·자동 ✓·✓, 거절·되돌린 글은 안 골랐으면 '자동 안 보냄'·골랐으면 '다시 보냄', 그 밖은 뺀 것만 '제외'
        using var dir = new TempDir();
        var a = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, auto: true), Txt("T002", TextKind.Title, 250), Txt("T003", TextKind.Art, 400), Txt("T004", TextKind.Title, 550),
                Txt("T005", TextKind.Title, 700, auto: true)],
            ResolvedRegions = [new("T001", "txt-T001", true, At, "ko"), new("T004", "txt-T004", false, At, "en"), new("T005", "txt-T005", true, At, "en")],
            Refused = [new TextRefusal(Spot(250), "되돌림", At)],
        });
        var draft = SfxReviewDraft.Build([a], target: "en");
        string Tag(string id) => SfxReviewDraft.TagText(BoxOf(draft, id));

        Assert.Equal(("효과음", "제목 · 다른 언어", "제목 · 자동 안 보냄", "그림 속 글 · 제외", "제목 · ✓", "제목 · 자동 ✓"),
            (Tag("FX001"), Tag("T001"), Tag("T002"), Tag("T003"), Tag("T004"), Tag("T005")));
        draft.Toggle(0, "T002");
        draft.Toggle(0, "T003");
        Assert.Equal(("제목 · 다시 보냄", "그림 속 글"), (Tag("T002"), Tag("T003")));   // 골라 다시 넣는 거절된 글은 따로
    }

    [Fact]
    public void TagTip_RefusedBoxSaysItIsNotSentAutomatically()
    {
        // 꼬리표 툴팁 — 누르는 법에, 거절·되돌린 안 끝난 글이면 자동으로는 다시 안 보낸다는 한 줄 (까닭 글은 안 보임)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100), Txt("T002", TextKind.Title, 300), Txt("T003", TextKind.Title, 500)],
            ResolvedRegions = [new("T003", "txt-T003", false, At)],
            Refused = [new TextRefusal(Spot(100), "안전 거름에 막힘", At), new TextRefusal(Spot(500), "되돌림", At)],
        });
        var draft = SfxReviewDraft.Build([a], sfxKinds: false);
        const string Plain = "누르면 종류가 바뀐다냥", Refused = "누르면 종류가 바뀐다냥.\n· 자동으로는 다시 안 보낸다냥 — 고르면 다시 보낸다냥";

        Assert.Equal((Refused, Plain, Plain), (SfxReviewDraft.TagTip(BoxOf(draft, "T001")), SfxReviewDraft.TagTip(BoxOf(draft, "T002")), SfxReviewDraft.TagTip(BoxOf(draft, "T003"))));
        draft.Toggle(0, "T001");
        Assert.Equal(Refused, SfxReviewDraft.TagTip(BoxOf(draft, "T001")));   // 골라도 같은 안내
    }

    [Fact]
    public void CanAdd_FollowsWhatThePageCanHold()
    {
        // 그 쪽에 그 종류의 손 상자를 둘 수 있는지 (AddBox와 같은 판정) — 효과음은 효과음 창의 식자된 쪽, 글은 글을 둘 수 있는 쪽
        using var dir = new TempDir();
        var lettered = Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, null);
        var asIs = AsIsPage(dir, "b", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] }) with { PageIndex = 1 };
        var none = AsIsPage(dir, "c", null, r => r with { Regions = [Txt("T001", TextKind.Title, 100)] }, copy: false) with { PageIndex = 2 };   // 결과가 아직 없는 쪽

        var review = SfxReviewDraft.Build([lettered, asIs, none], codexReady: true);
        var keep = SfxReviewDraft.Build([lettered, asIs, none], sfxKinds: false, codexReady: true);

        Assert.Equal((true, true, true), (review.CanAdd(0, SfxKind.Sfx), review.CanAdd(0, TextKind.Title), review.CanAdd(0, TextKind.Art)));
        Assert.Equal((false, true, true), (review.CanAdd(1, SfxKind.Sfx), review.CanAdd(1, TextKind.Title), review.CanAdd(1, TextKind.Art)));   // 식자 정보 없는 쪽은 글만
        Assert.Equal((false, false, false), (review.CanAdd(2, SfxKind.Sfx), review.CanAdd(2, TextKind.Title), review.CanAdd(2, TextKind.Art)));
        Assert.Equal((false, true), (keep.CanAdd(0, SfxKind.Sfx), keep.CanAdd(0, TextKind.Art)));   // 효과음을 안 보는 창
        Assert.Equal((false, false, false), (review.CanAdd(0, "logo"), review.CanAdd(-1, TextKind.Art), review.CanAdd(3, TextKind.Art)));
        review.AddKind = SfxKind.Sfx;
        Assert.Null(review.AddBox(1, new SfxBox(500, 500, 40, 40)));   // 못 둔다고 한 쪽에는 AddBox도 안 그림
    }

    /// <summary>[번역] 전 물음의 쪽: 효과음 FX001 + 끝난 제목 T001(그림·지운 조각) · 끝난 제목 T002(글꼴 글, 지우기 없음) · 끝난 그림 속 글 T003(글꼴 글 + 지운 조각) · 대기 제목 T004</summary>
    private static SfxPageRef SendPage(TempDir dir) => Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] }, r => r with
    {
        Regions = [Txt("T001", TextKind.Title, 100, auto: true), Txt("T002", TextKind.Title, 300), Txt("T003", TextKind.Art, 500), Txt("T004", TextKind.Title, 700)],
        ResolvedRegions = [new("T001", "txt-T001", true, At), new("T002", "txt-T002", false, At), new("T003", "txt-T003", false, At)],
        Blocks = [new SfxBlock("txt-T001", "T001", Spot(100), Layer: new SfxLayer()), new SfxBlock("txt-T002", "T002", Spot(300)), new SfxBlock("txt-T003", "T003", Spot(500))],
        ErasePatches = [new SfxErasePatch("txt-T001", 100, 500, 80, 40, 1000, 1000), new SfxErasePatch("txt-T003", 500, 500, 80, 40, 1000, 1000)],
    });

    [Theory]
    [InlineData("T001", false, false, "text")]    // 그림·지운 조각이 있던 끝난 제목을 원문 지우기 없는 글꼴 글로
    [InlineData("T001", false, true, "text")]     // 글꼴 글이면 그림을 버림
    [InlineData("T001", true, false, "image")]    // 그림이어도 원문 지우기를 끄면 지운 조각을 버림
    [InlineData("T001", true, true, "-")]         // 그림·지우기를 다시 함 — 버리는 것 없음
    [InlineData("T002", false, false, "-")]       // 그림도 지운 조각도 없던 끝난 글
    [InlineData("T003", false, false, "text")]    // 지운 조각만 있던 끝난 글
    [InlineData("T003", true, true, "-")]
    [InlineData("T004", true, false, "-")]        // 처음 보내는 제목만이면 원문 지우기를 꺼도 따로 안 물음
    [InlineData("T004", false, true, "-")]
    [InlineData("T001 T004", false, false, "text+bare")]
    [InlineData("T001 T004", true, false, "image+bare")]   // 원문이 비칠 수 있다는 줄은 버리는 물음에만 덧붙임
    [InlineData("FX001", false, false, "-")]      // 효과음은 안 물음
    [InlineData("", false, false, "-")]
    public void SendQuestion_AsksBeforeDroppingAnEarlierResultOrSendingOverTheOriginal(string picks, bool image, bool erase, string ask)
    {
        // [번역] 전 물음 — 고른 끝난 글이 이번 선택으로 앞 그림(글꼴 글이면)·지운 조각(원문 지우기를 끄면)을 버리면 물음, 원문 지우기 없이 처음 보내는 글이 같이 있으면 그 물음에 원문이 비칠 수 있다고 덧붙임
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([SendPage(dir)]);
        draft.SetAll(false);
        foreach (var id in picks.Split(' ', StringSplitOptions.RemoveEmptyEntries)) Assert.True(draft.Toggle(0, id));
        const string Text = "앞의 그림·지운 조각을 버리고 글꼴 글로 바꿀까냥?", Image = "앞의 지운 조각을 버리고 원문 위에 새 그림을 얹을까냥?",
            Bare = "원문 지우기가 꺼져 있어 처음 보내는 제목·글은 원문이 비칠 수 있다냥";
        string? want = ask switch { "text" => Text, "image" => Image, "text+bare" => Text + "\n" + Bare, "image+bare" => Image + "\n" + Bare, _ => null };

        Assert.Equal(want, draft.SendQuestion(image, erase));
    }

    [Fact]
    public void SendQuestion_DeletedBox_NotAsked()
    {
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([SendPage(dir)]);
        draft.SetAll(false);
        draft.Toggle(0, "T004");
        Assert.True(draft.Delete(0, "T004"));

        Assert.Null(draft.SendQuestion(true, false));   // 지운 상자는 안 보냄
    }

    // ── 손으로 넣는 번역 ──

    /// <summary>효과음 FX001·제목 T001(읽은 글 題名)·그림 속 글 T002가 있는 쪽</summary>
    /// <param name="more">글 기록에 더할 것, 없으면 그대로</param>
    private static SfxPageRef TypedPage(TempDir dir, Func<TextSidecar, TextSidecar>? more = null) =>
        Page(dir, "a", r => r with { Regions = [Fx("FX001", 10)] },
            r => (more ?? (x => x))(r with { Regions = [Txt("T001", TextKind.Title, 100, "題名"), Txt("T002", TextKind.Art, 300)] }));

    [Fact]
    public void Build_CarriesTheSavedTranslation()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "유료 소녀", At)] });

        var draft = SfxReviewDraft.Build([a]);

        Assert.Equal(("유료 소녀", null), (BoxOf(draft, "T001").Translation, BoxOf(draft, "T002").Translation));
        Assert.False(BoxOf(draft, "T001").Included);   // 적어 둔 번역이 있어도 처음 고르기는 그대로 (효과음 창의 글은 안 고름)
    }

    [Fact]
    public void SetTranslation_SavedOnCommit_AndSentWithTheTarget()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir);
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.SetTranslation(0, "T001", "  유료 소녀 \n"));

        Assert.Equal("유료 소녀", BoxOf(draft, "T001").Translation);   // 앞뒤 빈칸은 뗌
        Assert.Empty(TextOf(a).UserTranslations);                       // [시작] 전에는 안 씀
        var commit = draft.Commit();
        Assert.True(commit.Ok);
        var saved = Assert.Single(TextOf(a).UserTranslations);
        Assert.Equal(("T001", "유료 소녀"), (saved.RegionId, saved.Text));
        Assert.Equal([new TextTarget("T001", TextKind.Title, Spot(100), "題名", false, "유료 소녀")], commit.Selected.Single().Texts!);
        string text = File.ReadAllText(TextSidecar.JsonPathFor(a.OutPath));
        Assert.True(draft.Commit().Ok);                                 // 다시 저장해도 안 고쳐 씀
        Assert.Equal(text, File.ReadAllText(TextSidecar.JsonPathFor(a.OutPath)));
    }

    [Fact]
    public void SetTranslation_SfxMissingDeletedOrSameText_Refused()
    {
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([TypedPage(dir)]);

        Assert.False(draft.SetTranslation(0, "FX001", "쾅"));    // 효과음에는 없음
        Assert.False(draft.SetTranslation(0, "T009", "글"));     // 없는 후보
        Assert.False(draft.SetTranslation(1, "T001", "글"));     // 없는 쪽
        Assert.False(draft.SetTranslation(-1, "T001", "글"));
        Assert.False(draft.SetTranslation(0, "T002", "   "));    // 없던 번역을 비움 — 바뀐 것 없음
        Assert.False(draft.SetTranslation(0, "T002", null));
        Assert.True(draft.Delete(0, "T002"));
        Assert.False(draft.SetTranslation(0, "T002", "글"));     // 지운 후보
        Assert.Null(BoxOf(draft, "FX001").Translation);
        Assert.Null(BoxOf(draft, "T002").Translation);
    }

    [Fact]
    public void SetTranslation_PicksTheBoxOnce()
    {
        // 이 창에서 번역을 처음 적으면 그 상자를 고름 (적고도 안 보내지는 일이 없게) — 그 뒤 빼면 고쳐 적어도, 비웠다 다시 적어도 다시 안 고름
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([TypedPage(dir)]);
        Assert.False(BoxOf(draft, "T002").Included);

        Assert.True(draft.SetTranslation(0, "T002", "간판"));
        Assert.True(BoxOf(draft, "T002").Included);
        draft.Toggle(0, "T002");
        Assert.True(draft.SetTranslation(0, "T002", "간판 글"));
        Assert.False(BoxOf(draft, "T002").Included);
        Assert.True(draft.SetTranslation(0, "T002", ""));        // 비워도 고름은 그대로
        Assert.True(BoxOf(draft, "T002") is { Included: false, Translation: null });
        Assert.True(draft.SetTranslation(0, "T002", "새 간판"));   // 비웠다 다시 적은 것은 처음이 아님
        Assert.False(BoxOf(draft, "T002").Included);
    }

    [Fact]
    public void SetTranslation_Cleared_RemovesTheSavedOne()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "유료 소녀", At), new("T002", "간판", At)] });
        var draft = SfxReviewDraft.Build([a]);
        draft.SetAll(true);

        Assert.True(draft.SetTranslation(0, "T001", " "));
        var commit = draft.Commit();

        Assert.Equal([new TextUserTranslation("T002", "간판", At)], TextOf(a).UserTranslations);   // 안 고친 것은 적은 때까지 그대로
        Assert.Equal([null, "간판"], commit.Selected.Single().Texts!.Select(t => t.Translation));
    }

    [Fact]
    public void SetTranslation_Edited_ReplacesTheSavedOne()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "옛 번역", At)] });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.SetTranslation(0, "T001", "새 번역"));
        Assert.False(draft.SetTranslation(0, "T001", " 새 번역 "));   // 같은 글
        Assert.True(BoxOf(draft, "T001").Included);                    // 있던 번역을 이 창에서 처음 고친 것도 한 번 고름
        Assert.True(draft.Commit().Ok);

        var saved = Assert.Single(TextOf(a).UserTranslations);
        Assert.Equal(("T001", "새 번역"), (saved.RegionId, saved.Text));
        Assert.NotEqual(At, saved.UpdatedAt);
    }

    [Fact]
    public void SetTranslation_NewBoxAndMovedSfx_SavedUnderTheNewIds()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir);
        var draft = SfxReviewDraft.Build([a]);
        draft.AddKind = TextKind.Title;
        var added = draft.AddBox(0, new SfxBox(500, 300, 60, 40))!;
        draft.SetKind(0, "FX001", TextKind.Art);

        Assert.True(draft.SetTranslation(0, added, "새 제목"));
        Assert.True(draft.SetTranslation(0, "FX001", "쾅"));   // 글로 바꾼 효과음 상자는 받음
        var commit = draft.Commit();

        Assert.Equal([("TM001", "쾅"), ("TM002", "새 제목")], TextOf(a).UserTranslations.Select(u => (u.RegionId, u.Text)));
        Assert.Equal([("TM001", "쾅"), ("TM002", "새 제목")], commit.Selected.Single().Texts!.Select(t => (t.RegionId, t.Translation)));
        Assert.Equal(("쾅", "새 제목"), (BoxOf(draft, "TM001").Translation, BoxOf(draft, "TM002").Translation));   // 저장한 뒤의 초안도 받은 id로
        string text = File.ReadAllText(TextSidecar.JsonPathFor(a.OutPath));
        Assert.True(draft.Commit().Ok);                          // 다시 저장해도 안 고쳐 씀
        Assert.Equal(text, File.ReadAllText(TextSidecar.JsonPathFor(a.OutPath)));
    }

    [Fact]
    public void SetTranslation_DeletedOrMovedToSfx_NotSaved()
    {
        // 지운 후보·효과음으로 옮긴 후보의 번역 고침은 버림 (저장된 것은 그대로)
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "옛 번역", At)] });
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.SetTranslation(0, "T001", "새 번역"));
        Assert.True(draft.SetTranslation(0, "T002", "간판"));
        Assert.True(draft.Delete(0, "T001"));
        draft.SetKind(0, "T002", SfxKind.Sfx);
        Assert.True(draft.Commit().Ok);

        Assert.Equal([new TextUserTranslation("T001", "옛 번역", At)], TextOf(a).UserTranslations);
        Assert.Equal("옛 번역", BoxOf(draft, "T001").Translation);                                          // 저장한 뒤의 초안도 저장된 글로
        Assert.DoesNotContain(draft.Pages[0].Boxes, b => b.Kind == SfxKind.Sfx && b.Translation != null);   // 효과음이 된 상자에는 안 남음
    }

    [Fact]
    public void SetTranslation_TurnedBackIntoSfx_Forgotten()
    {
        // 글로 바꿔 번역을 적었다가 효과음으로 되돌린 상자는 번역을 안 남김
        using var dir = new TempDir();
        var a = TypedPage(dir);
        var draft = SfxReviewDraft.Build([a]);
        draft.SetKind(0, "FX001", TextKind.Title);
        Assert.True(draft.SetTranslation(0, "FX001", "쾅"));
        draft.SetKind(0, "FX001", SfxKind.Sfx);

        Assert.Equal("효과음", SfxReviewDraft.TagText(BoxOf(draft, "FX001")));   // 효과음에는 표시가 없음
        Assert.True(draft.Commit().Ok);

        Assert.Empty(TextOf(a).UserTranslations);
        Assert.Null(BoxOf(draft, "FX001").Translation);
    }

    [Fact]
    public void RebuildPage_KeepsUnsavedTranslations_AndTakesSavedOnes()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir);
        var draft = SfxReviewDraft.Build([a]);
        Assert.True(draft.SetTranslation(0, "T001", "초안의 번역"));
        // 창 밖에서 두 후보에 번역이 저장됨
        TextSidecar.Write(a.OutPath, TextOf(a) with { UserTranslations = [new("T001", "디스크의 번역", At), new("T002", "간판", At)] });

        Assert.True(draft.RebuildPage(0));

        // 저장 안 한 고침은 얹고, 안 고친 상자는 디스크의 글
        Assert.Equal(("초안의 번역", "간판"), (BoxOf(draft, "T001").Translation, BoxOf(draft, "T002").Translation));
        Assert.True(draft.Commit().Ok);
        Assert.Equal([("T001", "초안의 번역"), ("T002", "간판")], TextOf(a).UserTranslations.Select(u => (u.RegionId, u.Text)).OrderBy(u => u.RegionId));
    }

    [Fact]
    public void Reset_KeepsTypedTranslations()
    {
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([TypedPage(dir)]);
        Assert.True(draft.SetTranslation(0, "T001", "유료 소녀"));
        Assert.True(draft.Delete(0, "T001"));

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.True(BoxOf(draft, "T001") is { Deleted: false, Translation: "유료 소녀" });   // [초기화]는 고친 것을 남김
    }

    [Fact]
    public void TagText_MarksATypedTranslation()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "유료 소녀", At)], ResolvedRegions = [new("T002", "txt-T002", false, At)] });
        var draft = SfxReviewDraft.Build([a]);
        string Tag(string id) => SfxReviewDraft.TagText(BoxOf(draft, id));

        Assert.Equal(("제목 ✎ · 제외", "그림 속 글 · ✓"), (Tag("T001"), Tag("T002")));
        Assert.True(draft.SetTranslation(0, "T002", "간판"));
        draft.Toggle(0, "T001");
        Assert.Equal(("제목 ✎", "그림 속 글 ✎ · 다시 보냄"), (Tag("T001"), Tag("T002")));   // 끝난 글에 적으면 골라져 다시 보냄
    }

    [Fact]
    public void BoxTip_ShowsTheReadingAndTheTypedTranslation()
    {
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "유료 소녀", At), new("T002", "간판", At)] });
        var draft = SfxReviewDraft.Build([a]);

        Assert.Equal("題名\n✎ 유료 소녀", SfxReviewDraft.BoxTip(BoxOf(draft, "T001")));
        Assert.Equal("읽기 불확실\n✎ 간판", SfxReviewDraft.BoxTip(BoxOf(draft, "T002")));
        Assert.Equal("읽기 불확실", SfxReviewDraft.BoxTip(BoxOf(draft, "FX001")));
        Assert.True(draft.SetTranslation(0, "T001", ""));
        Assert.Equal("題名", SfxReviewDraft.BoxTip(BoxOf(draft, "T001")));
    }

    [Fact]
    public void Reset_DropsTheTranslationOfAWithdrawnBox()
    {
        // [초기화]가 거두는 글 손 상자(효과음에서 옮긴 것)의 손 번역도 같이 뺌 — 남기면 다음 손 상자가 같은 id로 그 번역을 물려받음
        using var dir = new TempDir();
        var a = TypedPage(dir);
        var first = SfxReviewDraft.Build([a]);
        first.SetKind(0, "FX001", TextKind.Title);
        Assert.True(first.SetTranslation(0, "FX001", "쾅"));
        Assert.True(first.SetTranslation(0, "T001", "유료 소녀"));
        Assert.True(first.Commit().Ok);
        Assert.Equal(["TM001", "T001"], TextOf(a).UserTranslations.Select(u => u.RegionId));
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.Empty(TextOf(a).ManualRegions);
        Assert.Equal(["T001"], TextOf(a).UserTranslations.Select(u => u.RegionId));   // 남는 후보의 것은 그대로
    }

    [Fact]
    public void SetTranslation_PickedOnce_SurvivesARebuild()
    {
        // 한 번 골라 준 표시는 쪽을 다시 지어도 남음 (뺀 상자를 고쳐 적어도 다시 안 고름)
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([TypedPage(dir)]);
        Assert.True(draft.SetTranslation(0, "T002", "간판"));
        draft.Toggle(0, "T002");

        Assert.True(draft.RebuildPage(0));
        Assert.True(draft.SetTranslation(0, "T002", "새 간판"));

        Assert.True(BoxOf(draft, "T002") is { Included: false, Translation: "새 간판" });
    }

    [Fact]
    public void SetTranslation_OnAFinishedBox_CommitResendsWithTheTypedText()
    {
        // 끝난 제목에 번역을 적으면 골라져 다시 보냄 — 꼬리표가 알림
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { ResolvedRegions = [new("T001", "txt-T001", true, At)] });
        var draft = SfxReviewDraft.Build([a]);
        Assert.Equal("제목 · 자동 ✓", SfxReviewDraft.TagText(BoxOf(draft, "T001")));

        Assert.True(draft.SetTranslation(0, "T001", "유료 소녀"));

        Assert.Equal("제목 ✎ · 다시 보냄", SfxReviewDraft.TagText(BoxOf(draft, "T001")));
        var commit = draft.Commit();
        Assert.Equal([new TextTarget("T001", TextKind.Title, Spot(100), "題名", true, "유료 소녀")], commit.Selected.Single().Texts!);
    }

    [Fact]
    public void TagText_FinishedBoxPickedAgain_SaysResend()
    {
        // 끝난 글을 골라 다시 보내려는 것은 '다시 보냄' (안 골랐으면 ✓·자동 ✓, 다른 언어로 끝난 것은 그대로)
        using var dir = new TempDir();
        var a = Page(dir, "a", null, r => r with
        {
            Regions = [Txt("T001", TextKind.Title, 100, auto: true), Txt("T002", TextKind.Art, 300), Txt("T003", TextKind.Title, 500)],
            ResolvedRegions = [new("T001", "txt-T001", true, At, "en"), new("T002", "txt-T002", false, At, "en"), new("T003", "txt-T003", false, At, "ko")],
        });
        var draft = SfxReviewDraft.Build([a], target: "en");
        string Tag(string id) => SfxReviewDraft.TagText(BoxOf(draft, id));
        Assert.Equal(("제목 · 자동 ✓", "그림 속 글 · ✓", "제목 · 다른 언어"), (Tag("T001"), Tag("T002"), Tag("T003")));

        draft.SetAll(false);
        Assert.Equal("제목 · 다른 언어", Tag("T003"));   // 안 골라도 같은 글
        foreach (var id in new[] { "T001", "T002", "T003" }) Assert.True(draft.Toggle(0, id));

        Assert.True(draft.Pages[0].Boxes.All(b => b.Included));
        Assert.Equal(("제목 · 다시 보냄", "그림 속 글 · 다시 보냄", "제목 · 다른 언어"), (Tag("T001"), Tag("T002"), Tag("T003")));
    }

    [Fact]
    public void Reset_PageChangedOnDisk_KeepsTheUnsavedTranslation()
    {
        // [초기화]가 디스크에서 다시 짓는 쪽(되살릴 삭제가 있음)에도 저장 안 한 손 번역을 얹음
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { DismissedRegionIds = ["T002"] });
        var draft = SfxReviewDraft.Build([a]);
        Assert.True(draft.SetTranslation(0, "T001", "유료 소녀"));

        var restore = draft.RestoreDismissed();

        Assert.True(restore.Ok);
        Assert.Empty(TextOf(a).DismissedRegionIds);
        Assert.Equal("유료 소녀", BoxOf(draft, "T001").Translation);
        Assert.Empty(TextOf(a).UserTranslations);   // 저장은 [시작]·[검토 완료] 때
        Assert.True(draft.Commit().Ok);
        Assert.Equal("유료 소녀", TextOf(a).UserTranslations.Single().Text);
    }

    [Fact]
    public void Reset_RevivesATextMovedToSfx_WithItsSavedTranslation()
    {
        // 효과음으로 옮겼던 글을 [초기화]로 되돌리면 적어 둔 번역도 같이 돌아옴
        using var dir = new TempDir();
        var a = TypedPage(dir, r => r with { UserTranslations = [new("T001", "유료 소녀", At)] });
        var first = SfxReviewDraft.Build([a]);
        first.SetKind(0, "T001", SfxKind.Sfx);
        Assert.True(first.Commit().Ok);
        Assert.Equal(["T001"], TextOf(a).DismissedRegionIds);
        var draft = SfxReviewDraft.Build([a]);

        Assert.True(draft.RestoreDismissed().Ok);

        Assert.True(BoxOf(draft, "T001") is { Kind: TextKind.Title, Deleted: false, Translation: "유료 소녀" });
        Assert.Equal([new TextUserTranslation("T001", "유료 소녀", At)], TextOf(a).UserTranslations);
    }

    [Fact]
    public void SetTranslation_ClearingASavedOne_DoesNotPickTheBox()
    {
        // 적어 둔 번역을 비우는 것은 보내려는 것이 아님 — 안 고름
        using var dir = new TempDir();
        var draft = SfxReviewDraft.Build([TypedPage(dir, r => r with { UserTranslations = [new("T001", "유료 소녀", At)] })]);

        Assert.True(draft.SetTranslation(0, "T001", ""));

        Assert.True(BoxOf(draft, "T001") is { Included: false, Translation: null });
    }
}
