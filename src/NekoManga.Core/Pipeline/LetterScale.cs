using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>번역 블록 좌표(원본 쪽 기준)를 식자할 그림 좌표로 바꾸는 축별 비율</summary>
/// <remarks>채색이 변을 8의 배수로 맞춰 가로·세로 비율이 조금 다름 (1000×1500 → 832×1240이면 0.832와 0.8267).
/// 최종 식자(<see cref="TextRenderer"/>.RenderBlocks)와 결과 창의 미리보기·상자 옮기기가 이 계산을 같이 씀</remarks>
public readonly record struct LetterScale(double X, double Y)
{
    /// <summary>비율 1 (원본 크기를 모를 때 블록 좌표를 그대로 씀)</summary>
    public static LetterScale One => new(1, 1);

    /// <summary>식자할 그림 크기와 원본 크기로 비율을 정함</summary>
    /// <remarks>박제한 원본 크기가 있으면 그것으로, 0이면 참조 파일 크기로, 그것도 못 읽으면 비율 1.
    /// 참조 파일이 있는데 안 열리면(잠김·권한) <see cref="ImgIo.Read"/>의 예외가 그대로 나감</remarks>
    /// <param name="srcW">사이드카에 박제한 원본 가로 (0이면 모름)</param>
    /// <param name="srcH">사이드카에 박제한 원본 세로 (0이면 모름)</param>
    /// <param name="sourceSizeRefPath">원본 크기를 읽을 참조 파일</param>
    /// <returns>축별 비율</returns>
    public static LetterScale Resolve(int imageW, int imageH, int srcW, int srcH, string? sourceSizeRefPath = null)
    {
        // 박제한 크기가 있으면 참조 파일은 안 읽음
        if (srcW > 0 && srcH > 0)
            return new((double)imageW / srcW, (double)imageH / srcH);
        // 박제한 크기가 없으면 참조 파일의 크기로
        if (File.Exists(sourceSizeRefPath))
        {
            using var src = ImgIo.Read(sourceSizeRefPath!, ImreadModes.Color);
            if (!src.Empty())
                return new((double)imageW / src.Width, (double)imageH / src.Height);
        }
        return One;
    }

    /// <summary>식자할 그림 좌표의 사각형을 블록 좌표(원본 기준, 정수)로 되돌림 (결과 창에서 옮기거나 늘린 상자를 저장할 때)</summary>
    /// <remarks>왼쪽 위와 크기를 따로 반올림함 (옮기기만 한 상자의 크기가 1px씩 달라지지 않게)</remarks>
    /// <returns>원본 기준 (X1, Y1, X2, Y2)</returns>
    public (int X1, int Y1, int X2, int Y2) ToSource(double left, double top, double width, double height)
    {
        // default(LetterScale)처럼 비율이 0이면 1로 봄
        double sx = X > 0 ? X : 1, sy = Y > 0 ? Y : 1;
        int x1 = (int)Math.Round(left / sx), y1 = (int)Math.Round(top / sy);
        return (x1, y1, x1 + (int)Math.Round(width / sx), y1 + (int)Math.Round(height / sy));
    }

    /// <summary>결과 창에서 편집 상자를 놓았을 때 블록에 저장할 사각형을 구함 (원본 기준, 정수)</summary>
    /// <remarks>자리가 같으면 null (손잡이를 누르기만 하고 놓아도 '놓았다'가 와서, 저장하면 자동 블록이 손으로 잡은 블록이 됨).
    /// 옮기거나 늘렸으면 그 상자가 '글 자리'가 되는 블록 사각형 (<see cref="TextRenderer.ManualBlockFor"/>).
    /// 상자를 띄울 때 쓴 비율로 불러야 함 (다른 비율이면 놓은 자리와 다른 곳이 저장됨)</remarks>
    /// <param name="shown">상자를 띄운 자리 (식자할 그림 좌표, 그 뒤에 한 번 놓았으면 그때 놓은 자리)</param>
    /// <param name="dropped">지금 놓은 자리 (식자할 그림 좌표)</param>
    /// <returns>저장할 블록 사각형 (X1, Y1, X2, Y2), 안 바뀌었으면 null</returns>
    public (int X1, int Y1, int X2, int Y2)? CommitBox(LetterBox shown, LetterBox dropped)
    {
        if (dropped.SameAs(shown)) return null;   // 자리가 안 바뀌었으면 저장 안 함
        var (left, top, width, height) = TextRenderer.ManualBlockFor(dropped.Left, dropped.Top, dropped.Width, dropped.Height);
        return ToSource(left, top, width, height);
    }

    /// <summary>결과 창의 글 상자(그린 글에 붙는 선택 상자)가 글 자리 안에서 놓일 자리를 구함</summary>
    /// <param name="area">글 자리 (식자할 그림 좌표)</param>
    /// <param name="ink">실제로 그린 글의 자리 (식자할 그림 좌표)</param>
    /// <param name="zoom">화면 확대 배율</param>
    /// <param name="pad">글 둘레 여백 (화면 px)</param>
    /// <param name="min">잡을 수 있는 최소 변 (화면 px)</param>
    /// <returns>글 자리의 왼쪽 위에서 잰 화면 px 자리. 그린 글이 없으면(빈 사각형·글 자리 그대로) 글 자리 전체</returns>
    public static LetterBox TextBoxIn(LetterBox area, LetterBox ink, double zoom, double pad = 4, double min = 14)
    {
        // 그린 글이 없으면 글 자리 전체
        if (ink.Width <= 0 || ink.Height <= 0 || ink.SameAs(area)) return new(0, 0, area.Width * zoom, area.Height * zoom);
        double left = (ink.Left - area.Left) * zoom - pad, top = (ink.Top - area.Top) * zoom - pad;
        double width = ink.Width * zoom + 2 * pad, height = ink.Height * zoom + 2 * pad;
        // 너무 작으면 가운데를 지키며 키움
        if (width < min) { left -= (min - width) / 2; width = min; }
        if (height < min) { top -= (min - height) / 2; height = min; }
        return new(left, top, width, height);
    }
}

/// <summary>결과 창 편집 상자 하나의 자리 (식자할 그림 좌표 = 화면 좌표 ÷ 확대 배율)</summary>
public readonly record struct LetterBox(double Left, double Top, double Width, double Height)
{
    /// <summary>같은 자리인지 (나눗셈 끝자리 오차만 봐줌)</summary>
    /// <returns>같은 자리면 true</returns>
    public bool SameAs(LetterBox o) =>
        Math.Abs(Left - o.Left) < Tolerance && Math.Abs(Top - o.Top) < Tolerance &&
        Math.Abs(Width - o.Width) < Tolerance && Math.Abs(Height - o.Height) < Tolerance;

    /// <summary>같은 자리로 볼 오차 (마우스로 옮길 수 있는 최소 거리보다 훨씬 작음)</summary>
    private const double Tolerance = 1e-6;
}
