using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>가리기 저장소(SfxMaskStore): 그림마다 확인한 가림·고치던 가림(파일 지문이 같을 때만), 프리셋 30개, 창의 선택</summary>
public class SfxMaskStoreTests
{
    private static SfxMaskStroke Rect(double x) => new(SfxMask.Rectangle, [new(x, 1), new(x + 5, 9)]);

    private static string File1(TempDir t, string name = "a.png", string content = "page")
    {
        var path = t.At(name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void SaveThenLoad_RoundTrips_PagesPresetsPrefs()
    {
        using var t = new TempDir();
        var file = File1(t);
        var store = new SfxMaskStore { Prefs = new SfxMaskPrefs(Tool: "brush", Shape: SfxMask.Square, Size: 64, KeepZoom: true, PreviousKey: "a", NextKey: "s", ThumbnailSize: 200) };
        store.SetConfirmed(file, "f1", [Rect(1), new SfxMaskStroke(SfxMask.Round, [new(3, 4), new(5, 6)], 12, SfxMask.Restore, [2, 1])]);
        store.SetDraft(file, "f1", [Rect(7)]);
        var preset = store.AddPreset("  위쪽 워터마크 ", 800, 1200, [Rect(2)]);

        store.Save(t.At("store", "sfx-masks.json"));
        var loaded = SfxMaskStore.Load(t.At("store", "sfx-masks.json"));

        Assert.Equal(store.Prefs, loaded.Prefs);
        Assert.Equal([Rect(1), new SfxMaskStroke(SfxMask.Round, [new(3, 4), new(5, 6)], 12, SfxMask.Restore, [2, 1])], loaded.StrokesFor(file, "f1", draft: false));
        Assert.Equal([Rect(7)], loaded.StrokesFor(file, "f1", draft: true));
        var p = Assert.Single(loaded.Presets);
        Assert.Equal((preset!.Id, "위쪽 워터마크", 800, 1200), (p.Id, p.Name, p.Width, p.Height));
        Assert.Equal([Rect(2)], p.Strokes);
        Assert.DoesNotContain(Directory.GetFiles(t.At("store")), f => !f.EndsWith("sfx-masks.json"));   // 임시 파일이 안 남음
    }

    [Fact]
    public void Load_MissingFile_IsEmpty_BrokenFile_Throws()
    {
        using var t = new TempDir();

        Assert.Empty(SfxMaskStore.Load(t.At("none.json")).Pages);
        File.WriteAllText(t.At("bad.json"), "{ not json");
        Assert.Throws<InvalidDataException>(() => SfxMaskStore.Load(t.At("bad.json")));
    }

    [Fact]
    public void StrokesFor_OtherFingerprint_IsEmpty_PathCaseIgnored()
    {
        using var t = new TempDir();
        var file = File1(t);
        var store = new SfxMaskStore();
        store.SetConfirmed(file, "ABC", [Rect(1)]);

        Assert.Empty(store.StrokesFor(file, "other", draft: true));           // 파일이 바뀜
        Assert.Single(store.StrokesFor(file.ToUpperInvariant(), "abc", draft: false));
        Assert.Empty(store.StrokesFor(t.At("b.png"), "ABC", draft: false));
    }

    [Fact]
    public void Draft_DoesNotTouchConfirmed_AndConfirmClearsIt()
    {
        using var t = new TempDir();
        var file = File1(t);
        var store = new SfxMaskStore();
        store.SetConfirmed(file, "f1", [Rect(1)]);

        store.SetDraft(file, "f1", [Rect(1), Rect(2)]);
        Assert.Single(store.StrokesFor(file, "f1", draft: false));
        Assert.Equal(2, store.StrokesFor(file, "f1", draft: true).Count);

        store.DropDraft(file);
        Assert.Single(store.StrokesFor(file, "f1", draft: true));

        store.SetDraft(file, "f1", []);
        Assert.Empty(store.StrokesFor(file, "f1", draft: true));   // 다 지운 것도 고치던 것

        store.SetConfirmed(file, "f1", [Rect(3)]);
        Assert.Equal([Rect(3)], store.StrokesFor(file, "f1", draft: true));
    }

    [Fact]
    public void Draft_ForAChangedFile_DropsTheOldConfirmedStrokes()
    {
        using var t = new TempDir();
        var file = File1(t);
        var store = new SfxMaskStore();
        store.SetConfirmed(file, "old", [Rect(1)]);

        store.SetDraft(file, "new", [Rect(2)]);

        Assert.Empty(store.StrokesFor(file, "new", draft: false));
        Assert.Equal([Rect(2)], store.StrokesFor(file, "new", draft: true));
    }

    [Fact]
    public void Fingerprint_FollowsTheBytes()
    {
        using var t = new TempDir();
        var a = File1(t, "a.png", "page");
        var same = File1(t, "b.png", "page");
        var other = File1(t, "c.png", "page!");

        Assert.Matches("^[0-9a-f]{64}$", SfxMaskStore.Fingerprint(a));
        Assert.Equal(SfxMaskStore.Fingerprint(a), SfxMaskStore.Fingerprint(same));
        Assert.NotEqual(SfxMaskStore.Fingerprint(a), SfxMaskStore.Fingerprint(other));
    }

    [Fact]
    public void AddPreset_NeedsNameAndStrokes_CapsAtThirty()
    {
        var store = new SfxMaskStore();

        Assert.Null(store.AddPreset("  ", 10, 10, [Rect(1)]));
        Assert.Null(store.AddPreset("이름", 10, 10, []));
        Assert.Null(store.AddPreset(new string('가', 81), 10, 10, [Rect(1)]));
        for (int i = 0; i < SfxMaskStore.MaxPresets; i++) Assert.NotNull(store.AddPreset($"p{i}", 10, 10, [Rect(1)]));
        Assert.Null(store.AddPreset("하나 더", 10, 10, [Rect(1)]));
        Assert.Equal(30, store.Presets.Count);
    }

    [Theory]
    [InlineData("z", "x", "z", "x")]
    [InlineData("a", "s", "a", "s")]
    [InlineData("r", "x", "z", "x")]     // 도구 글쇠
    [InlineData("a", "a", "z", "x")]     // 같은 글쇠
    [InlineData("A", "x", "z", "x")]     // 소문자 한 글자만
    [InlineData("ab", "x", "z", "x")]
    public void Prefs_Sane_KeysMustBeTwoDifferentFreeLetters(string prev, string next, string wantPrev, string wantNext)
    {
        var p = new SfxMaskPrefs(PreviousKey: prev, NextKey: next).Sane();

        Assert.Equal((wantPrev, wantNext), (p.PreviousKey, p.NextKey));
    }

    [Fact]
    public void Prefs_Sane_ClampsTheRest()
    {
        var p = new SfxMaskPrefs(Tool: "lasso", Shape: "star", Size: 5000, ThumbnailSize: 20).Sane();

        Assert.Equal(("rectangle", SfxMask.Round, 1000d, 100), (p.Tool, p.Shape, p.Size, p.ThumbnailSize));
        Assert.Equal(40, new SfxMaskPrefs(Size: double.NaN).Sane().Size);
    }
}
