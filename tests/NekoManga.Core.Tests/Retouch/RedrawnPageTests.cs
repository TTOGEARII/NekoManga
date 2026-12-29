using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>글자 지운 자리를 다시 그린 쪽(RedrawnPage): 그리기 전의 그림을 결과 옆에 남기고, 자리마다 손질 레이어로 되돌리거나 다시 그린 것으로 바꿈</summary>
public class RedrawnPageTests
{
    private const int W = 400, H = 600;
    private static readonly Rect Top = new(40, 60, 90, 70), Low = new(220, 400, 100, 80);

    private static Mat Solid(byte gray) => new(H, W, MatType.CV_8UC3, new Scalar(gray, gray, gray));

    private static Vec3b Gray(byte v) => new(v, v, v);

    /// <summary>글자를 지운 그림(200) 위에 두 자리를 다시 그린 쪽을 지음 — 다시 그린 자리는 90</summary>
    /// <returns>결과 자리와 식자 전 원고 (호출자가 해제)</returns>
    private static (string Out, Mat Base) Page(TempDir t, params Rect[] spots)
    {
        var outPath = t.At("out", "p.png");
        var img = Solid(90);
        using var erased = Solid(200);
        using var touched = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        using var rest = new Mat(H, W, MatType.CV_8UC1, Scalar.White);
        foreach (var r in spots) { touched.Rectangle(r, Scalar.White, -1); rest.Rectangle(r, Scalar.Black, -1); }
        erased.CopyTo(img, rest);
        var inpainted = t.At("work", "p.inpainted.png");
        Directory.CreateDirectory(Path.GetDirectoryName(inpainted)!);
        ImgIo.Write(inpainted, img);
        RedrawnPage.Write(inpainted, erased, touched);
        Directory.CreateDirectory(Path.GetDirectoryName(LetterSidecar.BasePathFor(outPath))!);
        File.Copy(inpainted, LetterSidecar.BasePathFor(outPath), true);
        RedrawnPage.Keep(inpainted, outPath);
        return (outPath, img);
    }

    private static RedrawnPage? Load(string outPath, Mat baseImg) => RedrawnPage.Load(outPath, LetterSidecar.BasePathFor(outPath), baseImg);

    [Fact]
    public void KeepThenLoad_FindsEachSpot_FromTheTop_WithThePictureFromBefore()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Low, Top);
        using (img)
        using (var page = Load(outPath, img))
        {
            Assert.NotNull(page);
            Assert.Equal([Top, Low], page!.Spots);
            // 미리보기 둘: 그리기 전 | 다시 그린 것 — 둘레는 같은 그림
            using var before = page.Preview(0, before: true, img, 10);
            using var after = page.Preview(0, before: false, img, 10);
            Assert.Equal(new Size(Top.Width + 20, Top.Height + 20), before.Size());
            Assert.Equal(before.Size(), after.Size());
            Assert.Equal(Gray(200), before.At<Vec3b>(15, 15));
            Assert.Equal(Gray(90), after.At<Vec3b>(15, 15));
            Assert.Equal(after.At<Vec3b>(5, 5), before.At<Vec3b>(5, 5));
        }
        Assert.EndsWith(Path.Combine(".neko", "p.redrawn.png"), RedrawnPage.PngPathFor(outPath));
    }

    [Fact]
    public void Preview_AtThePageEdge_IsCutThere()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, new Rect(0, 0, 60, 50));
        using (img)
        using (var page = Load(outPath, img)!)
        using (var view = page.Preview(0, before: true, img, 24))
        {
            Assert.Equal(new Size(84, 74), view.Size());
            Assert.Equal(Gray(200), view.At<Vec3b>(5, 5));
        }
    }

    [Fact]
    public void PiecesOfOneText_AreOneSpot_AndFarOnesAreNot()
    {
        using var t = new TempDir();
        // 두 줄짜리 글의 두 조각(사이 12px)과 멀리 떨어진 글 하나
        var (outPath, img) = Page(t, new Rect(40, 60, 30, 90), new Rect(82, 60, 30, 90), Low);
        using (img)
        using (var page = Load(outPath, img))
            Assert.Equal([new Rect(40, 60, 72, 90), Low], page!.Spots);
    }

    [Fact]
    public void Preview_BetweenThePieces_ShowsThePageItself()
    {
        // 두 조각 사이는 다시 그린 자리가 아니라 남긴 그림에 색이 없음 — 그대로 얹으면 까맣게 보임
        using var t = new TempDir();
        var (outPath, img) = Page(t, new Rect(40, 60, 30, 90), new Rect(82, 60, 30, 90));
        using (img)
        using (var page = Load(outPath, img)!)
        using (var view = page.Preview(0, before: true, img, 0))
        {
            Assert.Equal(img.At<Vec3b>(100, 76), view.At<Vec3b>(40, 36));
            Assert.Equal(Gray(200), view.At<Vec3b>(40, 36));
        }
    }

    [Fact]
    public void PutBefore_Again_LeavesNoStep()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        using (var page = Load(outPath, img)!)
        using (var layer = new RetouchLayer(img))
        {
            page.Put(0, before: true, layer);
            Assert.Equal(default, page.Put(0, before: true, layer));

            layer.Undo();
            Assert.False(page.IsBefore(0, layer));   // 한 걸음이면 처음으로 돌아감
        }
    }

    [Fact]
    public void AThinStrokeOfTheSameColour_IsNotThePictureFromBefore()
    {
        // 흐린 붓으로 같은 색을 칠한 것은 화면에 다시 그린 그림이 비침 — 되돌린 것으로 보면 안 됨
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        using (var page = Load(outPath, img)!)
        {
            var thin = new Mat(H, W, MatType.CV_8UC4, Scalar.All(0));
            thin.Rectangle(Top, new Scalar(200, 200, 200, 120), -1);
            using var layer = new RetouchLayer(img, thin);
            Assert.False(page.IsBefore(0, layer));
        }
    }

    [Fact]
    public void PutBefore_ThenPutRedrawn_ChangeOnlyThatSpot_AndAreOneStepEach()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top, Low);
        using (img)
        using (var page = Load(outPath, img)!)
        using (var layer = new RetouchLayer(img))
        {
            Assert.False(page.IsBefore(0, layer));

            Assert.Equal(Top, page.Put(0, before: true, layer));

            Assert.True(page.IsBefore(0, layer));
            Assert.False(page.IsBefore(1, layer));
            Assert.Equal(Gray(200), layer.View.At<Vec3b>(Top.Y + 10, Top.X + 10));   // 그리기 전 그림으로 보임
            Assert.Equal(Gray(90), layer.View.At<Vec3b>(Low.Y + 10, Low.X + 10));

            Assert.Equal(Top, page.Put(0, before: false, layer));

            Assert.False(page.IsBefore(0, layer));
            Assert.Equal(Gray(90), layer.View.At<Vec3b>(Top.Y + 10, Top.X + 10));
            Assert.True(layer.IsEmpty);
            layer.Undo();
            Assert.True(page.IsBefore(0, layer));
            layer.Undo();
            Assert.False(page.IsBefore(0, layer));
            Assert.False(layer.CanUndo);
        }
    }

    [Fact]
    public void PutAll_IsOneStep_AndLeavesHandWorkOutsideTheSpotsAlone()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top, Low);
        using (img)
        using (var page = Load(outPath, img)!)
        using (var layer = new RetouchLayer(img))
        {
            using (var red = new Mat(20, 20, MatType.CV_8UC3, new Scalar(0, 0, 255)))
            using (var full = new Mat(20, 20, MatType.CV_8UC1, Scalar.White))
                layer.ApplyPatch(red, full, new Rect(300, 100, 20, 20));

            Assert.NotEqual(default, page.PutAll(before: true, layer));
            Assert.True(page.IsBefore(0, layer) && page.IsBefore(1, layer));
            Assert.Equal(new Vec3b(0, 0, 255), layer.View.At<Vec3b>(110, 310));
            Assert.Equal(default, page.PutAll(before: true, layer));   // 이미 그렇게 골라 둔 것은 걸음을 안 남김

            page.PutAll(before: false, layer);
            Assert.False(page.IsBefore(0, layer) || page.IsBefore(1, layer));
            Assert.Equal(new Vec3b(0, 0, 255), layer.View.At<Vec3b>(110, 310));
            layer.Undo();
            Assert.True(page.IsBefore(0, layer) && page.IsBefore(1, layer));
            layer.Undo();
            Assert.False(page.IsBefore(0, layer) || page.IsBefore(1, layer));
        }
    }

    /// <summary>쪽 전체에서 at만 못 건드리는 마스크 (8U)</summary>
    private static Mat FreeBut(Rect at)
    {
        var free = new Mat(H, W, MatType.CV_8UC1, Scalar.White);
        free.Rectangle(at, Scalar.Black, -1);
        return free;
    }

    [Fact]
    public void ASpotWhereTheSourceTextWasPutBack_IsLeftAlone()
    {
        // 그 자리를 '지운 그대로'나 '다시 그린 것'으로 바꾸면 되살린 원문만 지워져 빈 풍선이 됨 (글은 식자 탭에서 바꿈)
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top, Low);
        using (img)
        using (var page = Load(outPath, img)!)
        using (var layer = new RetouchLayer(img))
        using (var free = FreeBut(Top))
        {
            // 되살린 원문: 흰 종이(200 = 지운 그림과 같은 색)에 검은 글 한 줄
            using (var source = new Mat(Top.Size, MatType.CV_8UC3, new Scalar(200, 200, 200)))
            using (var full = new Mat(Top.Size, MatType.CV_8UC1, Scalar.White))
            {
                source.Rectangle(new Rect(10, 10, 20, 50), Scalar.Black, -1);
                layer.ApplyPatch(source, full, Top);
            }

            Assert.True(page.IsTaken(0, free));
            Assert.False(page.IsTaken(1, free));
            Assert.False(page.IsBefore(0, layer, free));   // 종이가 같은 색이라도 고른 것이 아님
            Assert.Equal(default, page.Put(0, before: true, layer, free));
            Assert.Equal(default, page.Put(0, before: false, layer, free));

            page.PutAll(before: true, layer, free);
            Assert.True(page.IsBefore(1, layer, free));
            Assert.Equal(Gray(0), layer.View.At<Vec3b>(Top.Y + 20, Top.X + 15));
            page.PutAll(before: false, layer, free);
            Assert.False(page.IsBefore(1, layer, free));
            Assert.Equal(Gray(0), layer.View.At<Vec3b>(Top.Y + 20, Top.X + 15));
            Assert.Equal(Gray(90), layer.View.At<Vec3b>(Low.Y + 20, Low.X + 15));
        }
    }

    [Fact]
    public void ASpotPartlyUnderTheSourceText_ChangesOnlyTheRest()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        using (var page = Load(outPath, img)!)
        using (var layer = new RetouchLayer(img))
        using (var free = FreeBut(new Rect(Top.X, Top.Y, 20, Top.Height)))
        {
            Assert.False(page.IsTaken(0, free));

            page.Put(0, before: true, layer, free);

            Assert.True(page.IsBefore(0, layer, free));
            Assert.Equal(Gray(90), layer.View.At<Vec3b>(Top.Y + 10, Top.X + 10));
            Assert.Equal(Gray(200), layer.View.At<Vec3b>(Top.Y + 10, Top.X + 40));
            page.PutAll(before: false, layer, free);
            Assert.True(layer.IsEmpty);
            page.PutAll(before: true, layer, free);
            Assert.Equal(Gray(90), layer.View.At<Vec3b>(Top.Y + 10, Top.X + 10));
            Assert.Equal(Gray(200), layer.View.At<Vec3b>(Top.Y + 10, Top.X + 40));
        }
    }

    [Fact]
    public void ASpotMostlyUnderTheSourceText_IsLeftAloneWhole()
    {
        // 남은 귀퉁이만 바꾸면 한 자리가 두 그림으로 갈라짐
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        using (var page = Load(outPath, img)!)
        using (var layer = new RetouchLayer(img))
        using (var free = FreeBut(new Rect(Top.X, Top.Y, 60, Top.Height)))
        {
            Assert.True(page.IsTaken(0, free));

            Assert.Equal(default, page.Put(0, before: true, layer, free));
            Assert.Equal(default, page.PutAll(before: true, layer, free));

            Assert.True(layer.IsEmpty);
        }
    }

    [Fact]
    public void TheChoiceIsReadBackFromTheSavedLayer_EvenAfterAStrokeOverIt()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        using (var page = Load(outPath, img)!)
        {
            Mat saved;
            using (var layer = new RetouchLayer(img))
            {
                page.Put(0, before: true, layer);
                // 고른 자리 위에 조금 덧칠해도 고른 것은 그대로로 봄
                using var black = new Mat(20, 20, MatType.CV_8UC3, Scalar.Black);
                using var full = new Mat(20, 20, MatType.CV_8UC1, Scalar.White);
                layer.ApplyPatch(black, full, new Rect(Top.X + 5, Top.Y + 5, 20, 20));
                saved = layer.Layer.Clone();
            }
            using (saved)
            using (var again = new RetouchLayer(img, saved.Clone()))
                Assert.True(page.IsBefore(0, again));
        }
    }

    [Fact]
    public void Load_AfterThePageWasMadeAgain_FindsNothing()
    {
        // 다른 길이 식자 전 원고를 새로 썼으면 옛 그림을 얹으면 안 됨
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        {
            using (var other = Solid(120)) ImgIo.Write(LetterSidecar.BasePathFor(outPath), other);
            Assert.Null(Load(outPath, img));
        }
    }

    [Fact]
    public void Load_WhenTheRedrawChangedNothingToSee_SkipsThatSpot()
    {
        using var t = new TempDir();
        var outPath = t.At("out", "p.png");
        using var img = Solid(200);
        img.Rectangle(Low, new Scalar(90, 90, 90), -1);
        using var erased = Solid(200);
        erased.Rectangle(Top, new Scalar(206, 206, 206), -1);   // 다시 그렸지만 눈에 안 띄게 다름
        using var touched = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        touched.Rectangle(Top, Scalar.White, -1);
        touched.Rectangle(Low, Scalar.White, -1);
        var inpainted = t.At("work", "p.inpainted.png");
        Directory.CreateDirectory(Path.GetDirectoryName(inpainted)!);
        ImgIo.Write(inpainted, img);
        RedrawnPage.Write(inpainted, erased, touched);
        Directory.CreateDirectory(Path.GetDirectoryName(LetterSidecar.BasePathFor(outPath))!);
        File.Copy(inpainted, LetterSidecar.BasePathFor(outPath));
        RedrawnPage.Keep(inpainted, outPath);

        using var page = Load(outPath, img);

        Assert.Equal([Low], page!.Spots);
    }

    [Fact]
    public void Keep_WithoutARedraw_ClearsTheOldRecord()
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        img.Dispose();

        RedrawnPage.Keep(t.At("work", "other.inpainted.png"), outPath);

        Assert.False(File.Exists(RedrawnPage.PngPathFor(outPath)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(RedrawnPage.PngPathFor(outPath))!, "*.redrawn.*"));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("json")]
    public void Load_ABrokenRecord_IsNoRecord(string which)
    {
        using var t = new TempDir();
        var (outPath, img) = Page(t, Top);
        using (img)
        {
            File.WriteAllText(Path.ChangeExtension(RedrawnPage.PngPathFor(outPath), which), "x");
            Assert.Null(Load(outPath, img));
        }
    }

    // ── 손질 레이어의 그 자리 비우기 ──

    [Fact]
    public void ClearAt_EmptiesOnlyTheMaskedPixels_InOneStep()
    {
        using var img = Solid(200);
        using var layer = new RetouchLayer(img);
        using (var black = new Mat(40, 40, MatType.CV_8UC3, Scalar.Black))
        using (var full = new Mat(40, 40, MatType.CV_8UC1, Scalar.White))
            layer.ApplyPatch(black, full, new Rect(100, 100, 40, 40));
        using var half = new Mat(40, 40, MatType.CV_8UC1, Scalar.Black);
        half.Rectangle(new Rect(0, 0, 20, 40), Scalar.White, -1);

        Assert.Equal(new Rect(100, 100, 40, 40), layer.ClearAt(half, new Rect(100, 100, 40, 40)));

        Assert.Equal(Gray(200), layer.View.At<Vec3b>(110, 105));
        Assert.Equal(Gray(0), layer.View.At<Vec3b>(110, 125));
        Assert.Equal(default, layer.ClearAt(half, new Rect(100, 100, 40, 40)));   // 이미 빈 자리는 걸음을 안 남김
        layer.Undo();
        Assert.Equal(Gray(0), layer.View.At<Vec3b>(110, 105));
        layer.Undo();
        Assert.True(layer.IsEmpty);
    }

    [Fact]
    public void ClearAt_OutsideThePage_Throws()
    {
        using var img = Solid(200);
        using var layer = new RetouchLayer(img);
        using var mask = new Mat(40, 40, MatType.CV_8UC1, Scalar.White);
        Assert.Throws<ArgumentException>(() => layer.ClearAt(mask, new Rect(W - 10, 0, 40, 40)));
        Assert.Throws<ArgumentException>(() => layer.ClearAt(mask, new Rect(0, 0, 41, 40)));
    }
}
