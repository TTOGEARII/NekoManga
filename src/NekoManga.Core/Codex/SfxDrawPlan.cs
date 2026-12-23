using System.Drawing;
using System.Text;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Codex;

/// <summary>효과음 그림 하나를 못 만든 까닭 (그 블록만 실패)</summary>
public sealed class SfxDrawException(string message) : Exception(message)
{
    /// <summary>상자 하나의 원문 지우기를 건너뛴 까닭 (그림 도구가 낸 오류는 null)</summary>
    internal SfxEraseSkip? Skip { get; init; }

    /// <summary>그린 글자가 번역과 달랐을 때 읽힌 글 (그 밖의 오류는 null)</summary>
    internal string? ReadAs { get; init; }
}

/// <summary>한글 한 글자의 낱자</summary>
/// <param name="Final">받침, 없으면 null</param>
internal sealed record SfxJamo(string Syllable, string Initial, string Vowel, string? Final);

/// <summary>그림을 받을 캔버스 (원고 픽셀)</summary>
/// <param name="Left">캔버스 안에서 원문 조각이 놓이는 왼쪽</param>
/// <param name="Render">캔버스가 쪽에 놓일 상자 (0~1000, 쪽 밖도 됨)</param>
/// <param name="Widened">한도를 넘어 넓혔는지</param>
internal sealed record SfxCanvas(int W, int H, int Left, int Top, SfxBox Render, bool Widened);

/// <summary>효과음 그림 요청 하나에 드는 값</summary>
/// <param name="Id">영역 id (그림 설명에 적힘)</param>
/// <param name="Crop">원고에서 자른 자리 (픽셀)</param>
/// <param name="MatteChannel">단색 바탕의 채널 (0=R 1=G 2=B)</param>
/// <param name="Excluded">조각에 흰색으로 지운 자리가 있는지</param>
/// <param name="Group">나누기 단계가 본 모양 묶음 설명 (없으면 null — 지시문의 묶음 줄이 빔)</param>
/// <param name="Defects">다시 그릴 때 앞 그림의 결함 목록 (JSON, 없으면 null — 지시문의 결함 줄이 빔)</param>
/// <param name="Parts">나누기 단계가 본 조각들 (둘 이상이면 지시문이 묶음마다의 자리와 글을 알림, 없거나 하나면 지시문 그대로)</param>
internal sealed record SfxDrawRequest(string Id, string SourceText, string Translation, string Direction, OpenCvSharp.Rect Crop, int PageW, int PageH,
    SfxCanvas Canvas, int MatteChannel, bool Excluded = false, string? Group = null, string? Defects = null, IReadOnlyList<SfxPlanPart>? Parts = null);

/// <summary>효과음 그림 요청의 자리·크기·지시문 (Carrot codexImageSize·codexLetteringCanvas·letteringPrompt 그대로 — 제목·그림 속 글의 캔버스 한도와 묶음마다의 글만 우리 것)</summary>
internal static class SfxDrawPlan
{
    private const int MinArea = 655_360, MaxArea = 8_294_400, MaxSide = 3840;
    private static readonly string[] MatteColors = ["#ff0000", "#00ff00", "#0000ff"];

    /// <summary>0~1000 상자를 원고 픽셀 자리로 (왼쪽 위는 내림, 크기는 올림, 적어도 2픽셀)</summary>
    internal static OpenCvSharp.Rect PixelRect(SfxBox box, int pageW, int pageH)
    {
        var safe = box.Clamped();
        var (x, w) = Axis(safe.X, safe.W, Math.Max(1, pageW));
        var (y, h) = Axis(safe.Y, safe.H, Math.Max(1, pageH));
        return new OpenCvSharp.Rect(x, y, w, h);
    }

    /// <summary>한 축의 시작과 길이 (쪽 끝에서도 2픽셀을 쪽 안에 잡음)</summary>
    private static (int At, int Len) Axis(double start, double size, int page)
    {
        int at = Math.Max(0, Math.Min(page - 1, (int)Math.Floor(start / 1000 * page)));
        int len = Math.Max(2, Math.Min(page - at, (int)Math.Ceiling(size / 1000 * page)));
        len = Math.Min(len, page);
        return (Math.Min(at, page - len), len);
    }

    /// <summary>그림 도구에 청할 크기를 고름</summary>
    /// <returns>16의 배수, 넓이 655,360~8,294,400, 3:1 안</returns>
    /// <exception cref="SfxDrawException">3:1을 넘거나 맞는 크기가 없음</exception>
    internal static (int W, int H) ImageSize(int w, int h)
    {
        double ratio = (double)w / h;
        if (!double.IsFinite(ratio) || Math.Min(w, h) <= 0 || ratio > 3 || ratio < 1.0 / 3)
            throw new SfxDrawException(Loc.T("효과음 그림 자리를 3:1 안으로 나눠 줘냥."));
        double target = Math.Min(MaxArea, Math.Max(MinArea, (double)w * h * 1.21));
        (int W, int H)? best = null;
        double bestCost = double.MaxValue;
        for (int height = 16; height <= MaxSide; height += 16)
            foreach (int width in new[] { (int)Math.Floor(height * ratio / 16) * 16, (int)Math.Ceiling(height * ratio / 16) * 16 })
            {
                long area = (long)width * height;
                if (width < 16 || width > MaxSide || area < MinArea || area > MaxArea || Math.Max(width, height) > Math.Min(width, height) * 3) continue;
                double cost = Math.Abs(Math.Log((double)width / height / ratio)) * 5 + Math.Abs(Math.Log(area / target));
                if (cost < bestCost) (best, bestCost) = ((width, height), cost);
            }
        return best ?? throw new SfxDrawException(Loc.T("받을 수 있는 효과음 그림 크기를 못 정했다냥."));
    }

    /// <summary>효과음 캔버스의 긴 변 한도 (짧은 변의 몇 배 — Carrot의 3:1)</summary>
    internal const double SfxCanvasRatio = 3;

    /// <summary>제목·그림 속 글 캔버스의 긴 변 한도 — 그림 도구가 그 비율 그대로 돌려주는 2:3·3:2 (3:1 캔버스는 다른 비율로 돌아와 글자가 눌리고 자리가 어긋남)</summary>
    internal const double TextCanvasRatio = 1.5;

    /// <summary>그림을 받을 캔버스를 정함 — 한도를 넘는 가는 조각은 단색 바탕으로 넓힘</summary>
    /// <param name="w">원문 조각의 픽셀 너비</param>
    /// <param name="render">조각이 쪽에 놓이는 상자</param>
    /// <param name="maxRatio">긴 변 한도 (짧은 변의 몇 배)</param>
    internal static SfxCanvas Canvas(int w, int h, SfxBox render, int pageW, int pageH, double maxRatio = SfxCanvasRatio)
    {
        if (Math.Max(w, h) <= Math.Min(w, h) * maxRatio) return new SfxCanvas(w, h, 0, 0, render, false);
        int width = Math.Max(w, (int)Math.Ceiling(h / maxRatio)), height = Math.Max(h, (int)Math.Ceiling(w / maxRatio));
        int left = (width - w) / 2, top = (height - h) / 2;
        var box = new SfxBox(render.X - left * 1000.0 / pageW, render.Y - top * 1000.0 / pageH, width * 1000.0 / pageW, height * 1000.0 / pageH);
        return new SfxCanvas(width, height, left, top, box, true);
    }

    /// <summary>단색 바탕으로 쓸 채널 — 글자색·외곽선색이 가장 덜 쓰는 것 (같으면 초록·파랑·빨강 차례)</summary>
    /// <returns>0=R 1=G 2=B</returns>
    internal static int MatteChannel(Color text, Color outline)
    {
        int[] sums = [text.R + outline.R, text.G + outline.G, text.B + outline.B];
        return new[] { 1, 2, 0 }.OrderBy(c => sums[c]).First();
    }

    /// <summary>단색 바탕의 색 글 (#rrggbb)</summary>
    internal static string MatteColor(int channel) => MatteColors[channel];

    private const string Initials = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";   // loc:none
    private const string Vowels = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ";   // loc:none
    private const string Finals = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";   // loc:none

    /// <summary>글의 한글 글자마다 초성·중성·종성을 풂 (한글이 아닌 글자는 뺌)</summary>
    internal static IReadOnlyList<SfxJamo> Hangul(string text)
    {
        var found = new List<SfxJamo>();
        foreach (var rune in text.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            int offset = rune.Value - 0xAC00;
            if (offset < 0 || offset >= 11172) continue;
            found.Add(new SfxJamo(rune.ToString(), Initials[offset / 588].ToString(), Vowels[offset / 28 % 21].ToString(),
                offset % 28 != 0 ? Finals[offset % 28].ToString() : null));
        }
        return found;
    }

    /// <summary>보내는 원문 조각의 설명</summary>
    internal static string Label(SfxDrawRequest r)
    {
        var c = r.Crop;
        var sb = new StringBuilder();
        sb.Append($"{r.Id}; original source crop {c.Width}x{c.Height}; {r.Direction}; sourceText={JsText.Stringify(r.SourceText)}; native page={r.PageW}x{r.PageH}; ");   // loc:none
        sb.Append($"page-pixel crop={{\"x\":{c.X},\"y\":{c.Y},\"w\":{c.Width},\"h\":{c.Height}}}; ");   // loc:none
        sb.Append("input-image boundaries (not necessarily physical page edges)=");   // loc:none
        sb.Append($"{{\"left\":{Js(c.X == 0)},\"top\":{Js(c.Y == 0)},\"right\":{Js(c.X + c.Width == r.PageW)},\"bottom\":{Js(c.Y + c.Height == r.PageH)}}}");   // loc:none
        if (r.Excluded)
            sb.Append("; User-excluded reference pixels have been blanked white. Ignore those areas when identifying source lettering; the blanking is not a cutout to reproduce in the generated lettering.");   // loc:none
        if (r.Canvas.Widened)
            sb.Append($"; Foreground-only canvas planned before generation: {r.Canvas.W}x{r.Canvas.H}; original lettering area x={r.Canvas.Left}, y={r.Canvas.Top}, width={c.Width}, height={c.Height}. "
                + "Added flat matte is empty alpha space, not source artwork. Preserve the original lettering positions within this canvas.");   // loc:none
        return sb.ToString();
    }

    private static string Js(bool v) => v ? "true" : "false";

    /// <summary>입력: 그림 요청 / 반환: 나누기 단계가 조각을 둘 이상으로 봤으면 묶음마다의 자리(보낸 참고 그림의 픽셀)·글·글자 수를 알리는 문장 (앞에 빈칸), 아니면 빈 글 — 긴 제목의 한 묶음에 글자가 더 그려지지 않게 (Carrot에 없는 우리 글)</summary>
    private static string TextGroups(SfxDrawRequest r)
    {
        if (r.Parts is not { Count: > 1 } parts) return "";
        var (c, canvas) = (r.Crop, r.Canvas);
        string list = "[" + string.Join(",", parts.Select(p =>
        {
            string text = p.Translated.Trim();
            // 상자는 두 끝을 따로 반올림함 (너비를 따로 반올림하면 끝이 조각을 넘을 수 있음), 넓힌 캔버스면 조각이 놓인 만큼 옮김
            int x = Px(p.Box.X, c.Width), y = Px(p.Box.Y, c.Height), w = Px(p.Box.X + p.Box.W, c.Width) - x, h = Px(p.Box.Y + p.Box.H, c.Height) - y;
            return $"{{\"box\":{{\"x\":{canvas.Left + x},\"y\":{canvas.Top + y},\"w\":{w},\"h\":{h}}},"
                + $"\"sourceText\":{JsText.Stringify(Short(p.Source))},\"text\":{JsText.Stringify(text)},\"characters\":{Glyphs(text)}}}";   // loc:none
        })) + "]";
        return " TEXT GROUPS: The source crop holds separate lettering groups, and the approved text is allocated to them as listed here in reading order, "   // loc:none
            + $"with each group's box in pixels of the attached reference image ({canvas.W}x{canvas.H}; the boxes scale with the output canvas): {list}. "   // loc:none
            + "Render each group's text exactly once inside its own box and nowhere else, with exactly the listed characters and exactly that many glyphs. "   // loc:none
            + "Never repeat, add, drop or move characters to fill a group's length. Keep every group inside its own box: when it has fewer target characters than source glyphs, "   // loc:none
            + "keep its extent with spacing and scale; when it has more, reduce glyph size and spacing until the whole text ends inside the box.";   // loc:none
    }

    /// <summary>묶음 글에 적는 원문의 길이 한도 (나누기 답의 원문은 모델이 적은 글이라 길 수 있음)</summary>
    private const int MaxGroupSource = 120;

    /// <summary>입력: 나누기 답의 원문 / 반환: 한도까지 자른 글 (짝 글자는 안 가름)</summary>
    private static string Short(string s) => s.Length <= MaxGroupSource ? s : s[..(char.IsHighSurrogate(s[MaxGroupSource - 1]) ? MaxGroupSource - 1 : MaxGroupSource)];

    /// <summary>입력: 0~1000 값·조각의 변 길이 / 반환: 조각 픽셀 (반올림)</summary>
    private static int Px(double normalized, int size) => (int)Math.Round(normalized * size / 1000, MidpointRounding.AwayFromZero);

    /// <summary>입력: 글 / 반환: 빈칸을 뺀 글자 수 (짝 글자·겹글자는 하나)</summary>
    private static int Glyphs(string text)
    {
        int n = 0;
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
            if (!string.IsNullOrWhiteSpace(e.GetTextElement())) n++;
        return n;
    }

    /// <summary>그림 도구에 보내는 지시문 (Carrot 원문 + 크기 꼬리, 묶음 설명이 있으면 묶음 줄, 조각이 둘 이상이면 묶음마다의 글)</summary>
    /// <exception cref="SfxDrawException">캔버스에 맞는 크기가 없음</exception>
    internal static string Prompt(SfxDrawRequest r)
    {
        var jamo = Hangul(r.Translation);
        string hangulLine = "";
        if (jamo.Count > 0)
        {
            string syllables = "[" + string.Join(",", jamo.Select(j => JsText.Stringify(j.Syllable))) + "]";
            string parts = "[" + string.Join(",", jamo.Select(j =>
                $"{{\"syllable\":{JsText.Stringify(j.Syllable)},\"initial\":{JsText.Stringify(j.Initial)},\"vowel\":{JsText.Stringify(j.Vowel)},\"final\":{(j.Final == null ? "null" : JsText.Stringify(j.Final))}}}")) + "]";
            hangulLine = $"KOREAN HANGUL: Required syllable blocks in reading order: {syllables}. Exact Unicode-derived components: {parts}. These component identities are authoritative; never replace them with a different consonant or vowel. Keep each syllable's initial consonant, vowel and any final consonant (받침) together in one correctly assembled block. Preserve every vowel stem and final consonant. Even a one-syllable sound effect needs its complete Korean structure; do not spread its jamo into separate source-character slots or replace them with kana-like strokes. Slant, stretch and texture complete syllable blocks without changing their internal letter identities. This spelling guide is not extra text to render.";   // loc:none
        }
        var (rw, rh) = ImageSize(r.Canvas.W, r.Canvas.H);
        int tw = (int)Math.Ceiling(r.Canvas.W * 11 / 10.0), th = (int)Math.Ceiling(r.Canvas.H * 11 / 10.0);
        string[] lines =
        [
            $"Create a foreground lettering asset that transfers the visual treatment of the attached ORIGINAL source glyphs to the approved target text. Render exactly {JsText.Stringify(r.Translation)}. Every character must be correct. Do not translate, extend or paraphrase that text.",   // loc:none
            "SCRIPT: The approved text is the sole authority for character identity and internal glyph structure. Construct complete, readable target-script glyphs first, then apply the reference treatment. Never trace or morph source-script letter skeletons into hybrid lookalikes. Correct target-script anatomy takes priority over resemblance to individual source glyphs. Source-only letters, diacritics and elongation marks must not survive as detached decorative strokes when absent from the approved text.",   // loc:none
            hangulLine,
            $"ORIGINAL source lettering crop: {Label(r)}. Inspect the lettering itself, separate from surrounding artwork. Its visual treatment is authoritative, not its source-script skeleton. Match the interior tone and ink coverage, spatial texture and grain, speckles and worn patches, the shape and continuity of outlines, the relation of edge color to interior color, pen pressure, terminal finish, slant, spacing and character-size hierarchy. Preserve the source's variations within strokes and across letters at a comparable relative scale. Apply these attributes to correct target-script anatomy. Do not normalize the reference into a standard brush-lettering treatment or substitute default text styling.",   // loc:none
            "LAYOUT: The reference is the exact source bounding box, and its full canvas maps edge-to-edge to the destination canvas. Preserve the original lettering's relative positions, reading path, separate groups, changing character sizes, slants and empty gaps at the word/group level. Place complete target glyphs along the same path and within the corresponding occupied areas, adapting different character counts proportionally rather than mapping individual source strokes or character slots. Keep intervening artwork areas empty. Do not recenter, straighten, evenly distribute, or collapse scattered lettering into a single column. Do not reproduce surrounding artwork." + TextGroups(r),   // loc:none
            // 묶음 설명이 있을 때만 묶음 줄 (빈 설명은 Carrot처럼 줄 없음)
            string.IsNullOrEmpty(r.Group) ? "" : $"Additional observed family characteristics: {JsText.Stringify(r.Group)}. Use only where consistent with the source crop.",   // loc:none
            "",
            "Generate only the complete lettering. If the source passes behind a balloon or foreground object, keep the word complete without baking the occluder or crop edge into it; the app applies a separate occlusion mask. Do not copy Japanese glyphs, neighboring drawings, paper or panels. Do not add decorative effects absent from the source.",   // loc:none
            "",
            $"Place the asset on a perfectly uniform flat {MatteColor(r.MatteChannel)} chroma-key background, also in every empty gap and enclosed counter. This background must have no texture, gradient, shadow or checkerboard. Preserve texture and tonal variation INSIDE the lettering. Never use the matte color as part of the lettering. The app removes the matte locally to produce real alpha. Retain the reference's existing margins rather than adding padding that shifts or shrinks the lettering.",   // loc:none
            $"Destination is {r.Canvas.W} by {r.Canvas.H} ORIGINAL PAGE pixels. Match its aspect ratio and retain the source treatment when reduced to this size. The app applies 0 degrees of rotation separately; do not duplicate it.",   // loc:none
            // 다시 그릴 때만 앞 그림의 결함 줄 (Carrot — 없으면 빈 줄)
            string.IsNullOrEmpty(r.Defects) ? "" : $"Observed defects: {r.Defects}",   // loc:none
            $"Output budget: native destination {r.Canvas.W}x{r.Canvas.H}px; desired detail {tw}x{th}px (1.1x each edge). Generate on a {rw}x{rh}px canvas, the supported size closest to that budget. Use the declared foreground canvas and retain its relative lettering placement. Do not add further padding or change the composition. Do not select high resolution or upscale beyond that minimum. Generate once only.",   // loc:none
        ];
        return string.Join("\n", lines);
    }
}
