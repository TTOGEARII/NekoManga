using OpenCvSharp;
using static NekoManga.Core.Tests.ImageTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>ImgIo의 지문용 회색 읽기 (NekoOrganize에서 옮김) — JPEG만 1/4로 줄여 읽고 원래 크기를 알며, 못 읽으면 빈 값</summary>
public class ImgIoGrayTests
{
    [Fact]
    public void ReadGray_Jpeg_IsReadAtAQuarter_AndOtherFormatsWhole()
    {
        // JPEG만 줄여 읽는다(디코더가 평균 내며 줄인다) — 다른 형식의 줄여 읽기는 픽셀을 건너뛰어 해상도마다 지문이 달라진다
        using var t = new TempDir();
        using var img = ColorImage(160, 120);
        var jpg = WriteImage(t.At(UnicodeName, "page.jpg"), img);
        var png = WriteImage(t.At(UnicodeName, "page.png"), img);
        var webp = WriteImage(t.At(UnicodeName, "page.webp"), img);

        using var a = ImgIo.ReadGray(jpg, out int widthJpg, out int heightJpg);
        using var b = ImgIo.ReadGray(png, out int widthPng, out int heightPng);
        using var c = ImgIo.ReadGray(webp, out int widthWebp, out int heightWebp);

        Assert.Equal((new Size(40, 30), 1), (a.Size(), a.Channels()));
        Assert.Equal((new Size(160, 120), 1), (b.Size(), b.Channels()));
        Assert.Equal((new Size(160, 120), 1), (c.Size(), c.Channels()));
        // 줄여 읽어도 원래 크기는 그대로 돌려준다
        Assert.Equal((160, 120), (widthJpg, heightJpg));
        Assert.Equal((160, 120), (widthPng, heightPng));
        Assert.Equal((160, 120), (widthWebp, heightWebp));
    }

    [Theory]
    [InlineData(601, 851)]
    [InlineData(1201, 1703)]
    [InlineData(64, 61)]
    public void ReadGray_Jpeg_KnowsItsExactSize_ThoughItIsReadReduced(int width, int height)
    {
        // 1/4로 줄여 읽은 크기에 4를 곱하면 4의 배수로 올림된다 — 같은 크기의 PNG 사본보다 "큰 그림"으로 보여, 용량이 작은 JPEG 쪽이 남게 된다
        using var t = new TempDir();
        using var img = ColorImage(width, height);
        var jpg = WriteImage(t.At("page.jpg"), img);

        using var gray = ImgIo.ReadGray(jpg, out int w, out int h);

        Assert.Equal((width, height), (w, h));
        Assert.Equal(((width + 3) / 4, (height + 3) / 4), (gray.Cols, gray.Rows));
    }

    [Fact]
    public void JpegSize_ReadsTheFrameHeader_AndGivesUpOnAnythingElse()
    {
        using var img = ColorImage(333, 127);
        byte[] jpeg = Encode(img, ".jpg"), png = Encode(img, ".png");
        Cv2.ImEncode(".jpg", img, out var progressive, new ImageEncodingParam(ImwriteFlags.JpegProgressive, 1));

        Assert.Equal((333, 127), ImgIo.JpegSize(jpeg));
        Assert.Equal((333, 127), ImgIo.JpegSize(progressive));            // 틀 머리의 종류가 다르다(SOF2)
        Assert.Null(ImgIo.JpegSize(png));
        Assert.Null(ImgIo.JpegSize([]));
        Assert.Null(ImgIo.JpegSize([0xFF, 0xD8, 0xFF]));                   // 머리만 있고 끊긴 파일
        Assert.Null(ImgIo.JpegSize(jpeg.AsSpan(0, 20)));                   // 틀 머리가 나오기 전에 끊긴 파일
    }

    [Fact]
    public void ReadGray_WhatCannotBeRead_IsAnEmptyMat()
    {
        using var t = new TempDir();
        var fake = t.At("가짜.jpg");
        File.WriteAllText(fake, "그림이 아닌 내용");
        var cut = t.At("끊긴.jpg");
        File.WriteAllBytes(cut, [0xFF, 0xD8, 0xFF]);   // JPEG 머리만 있는 파일
        var empty = t.At("empty.png");
        File.WriteAllBytes(empty, []);

        foreach (var path in new[] { fake, cut, empty, t.At("없는 파일.png") })
        {
            using var img = ImgIo.ReadGray(path, out int width, out int height);
            Assert.True(img.Empty(), path);
            Assert.Equal((0, 0), (width, height));
        }
    }
}
