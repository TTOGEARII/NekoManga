using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 기록의 상자 — 쪽을 0~1000으로 잰 값 (Carrot BBox: 왼쪽 위·폭·높이)</summary>
public sealed record SfxBox(double X, double Y, double W, double H)
{
    /// <summary>쪽 픽셀 상자를 0~1000으로 바꿈 (Carrot pixelsToBbox + clampBbox)</summary>
    /// <returns>x·y는 0~999, 폭·높이는 1~남은 칸 (유한하지 않은 값은 그 하한)</returns>
    public static SfxBox FromPixels(double x1, double y1, double x2, double y2, int pageW, int pageH)
    {
        double pw = Math.Max(1, pageW), ph = Math.Max(1, pageH);
        return new SfxBox(x1 / pw * 1000, y1 / ph * 1000, (x2 - x1) / pw * 1000, (y2 - y1) / ph * 1000).Clamped();
    }

    /// <summary>Carrot clampBbox — x·y는 0~999, 폭·높이는 1~남은 칸 (유한하지 않은 값은 그 하한)</summary>
    internal SfxBox Clamped()
    {
        double x = Clamp(X, 0, 999), y = Clamp(Y, 0, 999);
        return new SfxBox(x, y, Clamp(W, 1, 1000 - x), Clamp(H, 1, 1000 - y));
    }

    /// <summary>Carrot clamp: 유한하지 않으면 하한</summary>
    private static double Clamp(double v, double min, double max) => !double.IsFinite(v) ? min : Math.Min(max, Math.Max(min, v));

    /// <summary>같은 0~1000 값의 Rect2d (번역기에 넘기는 꼴)</summary>
    public Rect2d ToRect2d() => new(X, Y, W, H);

    /// <summary>그림 픽셀 자리로 바꿈 (네 변을 반올림)</summary>
    /// <returns>자리, 값이 유한하지 않거나 터무니없이 크거나 비면 null</returns>
    internal Rect? ToPixels(int w, int h)
    {
        double x1 = X * w / 1000, y1 = Y * h / 1000, x2 = (X + W) * w / 1000, y2 = (Y + H) * h / 1000;
        // 손으로 고친 값이 정수 변환에서 넘치지 않게 먼저 거름
        if (!new[] { x1, y1, x2, y2 }.All(v => double.IsFinite(v) && Math.Abs(v) <= MaxPixel)) return null;
        int l = Px(x1), t = Px(y1), r = Px(x2), b = Px(y2);
        return r > l && b > t ? new Rect(l, t, r - l, b - t) : null;
    }

    private const double MaxPixel = 1e7;
    private static int Px(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
}

/// <summary>감지 영역 하나 (바뀌지 않음 — 고침은 SfxRegionOverride)</summary>
/// <param name="Id">감지 한 번 안의 id (FX001…)</param>
/// <param name="Confidence">Koharu 점수</param>
/// <param name="SourceDetectionIds">영역을 지은 감지 id</param>
/// <param name="RecognizedText">읽은 글 (기본 길은 안 읽음)</param>
public sealed record SfxRegion(string Id, SfxBox Box, double Confidence, IReadOnlyList<string>? SourceDetectionIds = null, string? RecognizedText = null);

/// <summary>사용자가 고친 감지 영역의 상자</summary>
public sealed record SfxRegionOverride(string RegionId, SfxBox Box, DateTime UpdatedAt);

/// <summary>사용자가 그린 영역 (id manual-…, 신뢰도 1)</summary>
public sealed record SfxManualRegion(string Id, SfxBox Box, DateTime CreatedAt);

/// <summary>번역을 확정한 영역 → 결과 블록</summary>
public sealed record SfxResolved(string RegionId, string BlockId, DateTime ResolvedAt);

/// <summary>결과 블록의 생성 그림 (파일 .sfx-layer-&lt;블록 id&gt;.png, BGRA)</summary>
/// <param name="Enabled">켜져 있으면 그림</param>
/// <param name="SourceText">만들 때의 원문 — 지금 블록과 다르면 안 그림</param>
/// <param name="Translation">만들 때의 번역 — 지금 블록과 다르면 안 그림</param>
public sealed record SfxLayer(bool Enabled = true, string SourceText = "", string Translation = "");

/// <summary>효과음 결과 블록 (식자 정보와 따로)</summary>
/// <param name="Box">그릴 상자 (0~1000, 쪽 밖도 됨)</param>
/// <param name="Layer">생성 그림, 없으면 null</param>
/// <param name="Verdict">번역기의 판정 (sound·reaction)</param>
/// <param name="Confidence">번역기의 확신 (0~1)</param>
/// <param name="Direction">원문의 방향 (horizontal·vertical — 상자 높이가 폭의 1.5배를 넘으면 세로)</param>
/// <param name="SourceBox">보낸(원문) 상자 — 그릴 상자가 그것과 다를 때만, 같으면 null (효과음은 캔버스를 넓혔을 때, 제목·그림 속 글은 그린 글자 자리만 남겨 거의 늘 다름)</param>
public sealed record SfxBlock(string Id, string RegionId, SfxBox Box, string SourceText = "", string Translation = "", SfxLayer? Layer = null,
    string Verdict = "sound", double Confidence = 1, string Direction = "horizontal", SfxBox? SourceBox = null);

/// <summary>원문을 지운 조각 (쪽 단위, 쌓인 차례 — 파일 .sfx-erase-&lt;id&gt;.png, BGRA)</summary>
/// <param name="X">base 좌표의 왼쪽</param>
/// <param name="BaseW">만들 때의 base 너비</param>
public sealed record SfxErasePatch(string Id, int X, int Y, int W, int H, int BaseW, int BaseH);
