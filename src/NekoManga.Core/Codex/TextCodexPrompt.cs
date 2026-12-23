using System.Globalization;
using System.Text.RegularExpressions;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>쪽 글자 읽기가 읽은 글 한 덩이 (영역 번역의 OCR 힌트)</summary>
/// <param name="Box">쪽 픽셀 자리</param>
/// <param name="Text">읽은 글</param>
public sealed record TextOcrHint(Rect Box, string Text);

/// <summary>제목·그림 속 글 하나의 번역 대상</summary>
/// <param name="RegionId">자리 id</param>
/// <param name="Kind">종류 (제목·그림 속 글)</param>
/// <param name="Box">쪽 안 자리 (0~1000)</param>
/// <param name="Hints">쪽의 글자 읽기 힌트 (쪽 픽셀 — 조각에 든 것만 요청 글에 들어감)</param>
/// <param name="AutoSource">원문 언어를 못 박지 않고 물을지 (원문 언어가 아니라 남은 글)</param>
public sealed record TextCodexTarget(string RegionId, string Kind, SfxBox Box, IReadOnlyList<TextOcrHint> Hints, bool AutoSource = false);

/// <summary>제목·그림 속 글 Codex 번역 요청의 글 — Carrot 영역 번역 원문 그대로 (overlay-prompt buildRegionOverlayPrompt·task-sections·coordinates·work-context·region-ocr-hints·ocr-text·localization, 2a1a92ae)</summary>
/// <remarks>시스템 글은 효과음과 같은 regionCropMode 글(SfxCodexPrompt.SystemPrompt)</remarks>
public static partial class TextCodexPrompt
{
    private const int HintLimit = 80, HintChars = 160, HintMinSide = 2;
    private const double HintMinShare = 0.25;

    private static readonly string[] OutputHead =
    [
        "Output",
        "Return exactly one JSON object with one key named item.",
        "When readable Japanese exists, use this shape:",
        "{",
        "  \"item\": {",
        "    \"type\": \"nonsolid\",",
        "    \"textRole\": \"ordinary\",",
        "    \"x1\": 10,",
        "    \"y1\": 20,",
        "    \"x2\": 110,",
        "    \"y2\": 160,",
        "    \"direction\": \"vertical\",",
        "    \"angle\": 0,",
        "    \"fontSize\": 24,",
        "    \"confidence\": 0.95,",
    ];

    private static readonly string[] OutputTail =
    [
        "  }",
        "}",
        "When no readable Japanese exists, use this shape:",
        "{",
        "  \"item\": null",
        "}",
        "Use type nonsolid. Use textRole ordinary for speech, captions, labels, signs, and notes; use textRole sound only for standalone printed SFX or reaction lettering.",
        "x1, y1, x2, y2 tightly cover the visible Japanese glyph ink and outline inside Image 1.",
        "jp contains the visible Japanese source from Image 1 in natural reading order. ko contains one coherent Korean translation.",
        "Use horizontal Korean for ordinary speech, captions, labels, signs, and notes.",
    ];

    private static readonly string[] HintHead =
    [
        "OCR reading hints",
        "Use these crop-local OCR readings only as reference while reading Image 1.",
        "Image 1 is the authority for the actual Japanese text, bbox, and Korean translation.",
        "The box numbers below already use the Image 1 coordinate frame.",
        "",
    ];

    /// <summary>입력: 대상·보낼 그림·문맥·언어 / 반환: 사용자 글 (Carrot buildOverlayPrompt regionCropMode — Codex 픽셀 좌표·글꼴 맞춤 끔)</summary>
    /// <exception cref="InvalidOperationException">문맥을 다 덜어도 지침·인물 말투를 담을 자리가 모자랄 때 (Carrot 영역 길도 같은 예산)</exception>
    public static string UserPrompt(TextCodexTarget t, TextCodexImageSet images, SfxCodexContext ctx, string sourceLang, string targetLang)
    {
        var lang = SfxCodexPrompt.Language.Of(sourceLang, targetLang);
        IReadOnlyList<string>[] sections =
        [
            SfxCodexPrompt.TaskLines,
            Calibration(images),
            Output(lang),
            SfxCodexPrompt.WorkContext(SfxCodexPrompt.Budget(ctx), lang.TargetBase == "ko").ToList(),
            Hints(t.Hints, images, lang.SourceBase == "ja"),
        ];
        // 절마다 '# 제목' + 줄, 제목뿐인 절은 뺌
        return Localize(string.Join("\n\n", sections.Where(s => s.Count > 1).Select(s => "# " + string.Join("\n", s))), lang);
    }

    /// <summary>입력: 보낼 그림 / 반환: 그림 1 설명 (Carrot은 'Original page size' 자리에 조각의 원래 크기를 넣음)</summary>
    public static string Image1Note(TextCodexImageSet images) =>
        SfxCodexPrompt.Image1Note(images.SentW, images.SentH, images.Crop.Width, images.Crop.Height);

    /// <summary>입력: 보낼 그림 / 반환: 그림 2 설명 + 조각이 온 쪽 자리 (Carrot describeFullPageContextVariant)</summary>
    public static string Image2Note(TextCodexImageSet images) =>
        SfxCodexPrompt.Image2Note(images.PageW, images.PageH)
        + $" The selected Image 1 crop comes from this full page at x={Int(images.Crop.X)}, y={Int(images.Crop.Y)}, w={Int(images.Crop.Width)}, h={Int(images.Crop.Height)} original-page pixels.";

    /// <summary>입력: 보낼 그림 / 반환: 좌표 맞춤 절 (Codex는 보낸 조각의 픽셀, 원래 크기 자리에 조각 크기 — Carrot buildPixelCalibrationLines)</summary>
    private static List<string> Calibration(TextCodexImageSet images)
    {
        string w = Int(images.SentW), h = Int(images.SentH);
        return
        [
            "Coordinate calibration",
            $"The original page is {Int(images.Crop.Width)}x{Int(images.Crop.Height)} px.",
            $"Image 1 was prepared before the API call to match the OpenAI detail: original vision frame, so the model sees Image 1 as {w}x{h} px.",
            $"Return x1, y1, x2, y2 as integer pixel coordinates in that {w}x{h} Image 1 frame.",
            "Do not return width/height, original-page pixels, normalized 0..1000 coordinates, viewport coordinates, crop coordinates, tile coordinates, or model-internal coordinates.",
            $"Use the full visible Image 1 frame as the coordinate frame: left edge 0, top edge 0, right edge {w}, bottom edge {h}.",
            "The app will map these sent-image pixels back to the original page after the model response.",
        ];
    }

    /// <summary>입력: 언어 / 반환: 답 꼴 절 (일본어 → 한국어만 jp·ko 예시, 그 밖은 source·target 키와 언어 이름 — Carrot buildRegionOutputSection)</summary>
    private static List<string> Output(SfxCodexPrompt.Language lang)
    {
        var lines = new List<string>(OutputHead);
        // 일본어 → 한국어는 예시를 그 말로, 그 밖은 ASCII 예시 (언어 다듬기가 예시를 지우지 않게)
        if (IsJaKo(lang))
        {
            lines.Add("    \"jp\": \"見える日本語\",");
            lines.Add("    \"ko\": \"자연스러운 한국어\"");   // loc:none
        }
        else
        {
            lines.Add($"    \"source\": \"visible {lang.SourceName} text\",");
            lines.Add($"    \"target\": \"natural {lang.TargetName} translation\"");
        }
        lines.AddRange(OutputTail);
        return lines;
    }

    /// <summary>입력: 쪽 힌트·보낼 그림·원문이 일본어인가 / 반환: OCR 힌트 절 (조각에 든 것 80개까지, 보낸 조각의 픽셀 — Carrot buildRegionOcrReadingHintSection), 없으면 빈 절</summary>
    private static List<string> Hints(IReadOnlyList<TextOcrHint> hints, TextCodexImageSet images, bool sourceJa)
    {
        double xs = (double)images.SentW / images.Crop.Width, ys = (double)images.SentH / images.Crop.Height;
        var lines = new List<string>(HintHead);
        int n = 0;
        foreach (var (box, text) in InCrop(hints, images.Crop).Take(HintLimit))
        {
            var said = HintText(text, sourceJa);
            lines.Add($"hint {Int(++n)}: box:[{Px(box.Left * xs)},{Px(box.Top * ys)},{Px(box.Right * xs)},{Px(box.Bottom * ys)}]"
                + (said.Length > 0 ? " text:" + JsText.Stringify(said) : ""));
        }
        return n > 0 ? lines : [];
    }

    /// <summary>입력: 쪽 힌트·조각 자리 / 반환: 조각에 든 힌트의 조각 기준 자리와 글 (Carrot mapHintToCrop — 조각 안으로 자르고 폭·높이 2px 아래는 뺌)</summary>
    private static IEnumerable<(Rect Box, string Text)> InCrop(IReadOnlyList<TextOcrHint> hints, Rect crop)
    {
        foreach (var h in hints)
        {
            int l = h.Box.Left, t = h.Box.Top, r = h.Box.Right, b = h.Box.Bottom;
            if (!Includes(crop, l, t, r, b)) continue;
            int x1 = Math.Clamp(l - crop.X, 0, crop.Width), y1 = Math.Clamp(t - crop.Y, 0, crop.Height);
            int x2 = Math.Clamp(r - crop.X, 0, crop.Width), y2 = Math.Clamp(b - crop.Y, 0, crop.Height);
            // 조각 안으로 자른 뒤 2px도 안 남으면 뺌
            if (x2 - x1 < HintMinSide || y2 - y1 < HintMinSide) continue;
            yield return (new Rect(x1, y1, x2 - x1, y2 - y1), h.Text);
        }
    }

    /// <summary>입력: 조각 자리·힌트 네 변 / 반환: 힌트 가운데가 조각 안(경계 포함)이거나 겹친 넓이가 힌트 넓이의 25% 이상인가 (Carrot shouldIncludeBox)</summary>
    private static bool Includes(Rect crop, int l, int t, int r, int b)
    {
        double cx = (l + (double)r) / 2, cy = (t + (double)b) / 2;
        if (cx >= crop.X && cx <= crop.X + crop.Width && cy >= crop.Y && cy <= crop.Y + crop.Height) return true;
        double overlap = Math.Max(0, Math.Min(r, crop.X + crop.Width) - Math.Max(l, crop.X)) * (double)Math.Max(0, Math.Min(b, crop.Y + crop.Height) - Math.Max(t, crop.Y));
        return overlap / Math.Max(1, (double)(r - l) * (b - t)) >= HintMinShare;
    }

    /// <summary>입력: 힌트 글·원문이 일본어인가 / 반환: 요청 글에 넣을 글 (Carrot sanitizeOcrTextForPrompt — 일본어면 섞인 라틴 낱말 뺌, 제어 문자·공백 덩어리는 빈칸 하나, 160자 넘으면 자름)</summary>
    /// <remarks>용어집 별칭으로 루비 찌꺼기 빼기·뺄 말 지우기는 문맥에 별칭·뺄 말이 없어(Glossary.Parse) 결과가 같아 안 씀</remarks>
    private static string HintText(string text, bool sourceJa)
    {
        var s = sourceJa ? DropLatinNoise(text) : text;
        s = JsText.Squash(new string(s.Select(c => c < ' ' || (int)c == 0x7F ? ' ' : c).ToArray()));
        return s.Length <= HintChars ? s : s[..HintChars] + "... [truncated " + Int(s.Length - HintChars) + " chars]";
    }

    /// <summary>입력: 글 / 반환: 일본 글자에 라틴 낱말이 조금 섞였으면 그 낱말 자리를 빈칸으로 바꾼 글 (Carrot removeMixedJapaneseLatinNoise — 빈칸은 HintText가 줄임)</summary>
    private static string DropLatinNoise(string s)
    {
        int latin = 0, japanese = 0;
        foreach (char c in s)
        {
            if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')) latin++;
            else if ((int)c is (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x9FFF)) japanese++;
        }
        // 라틴이 있고 일본 글자가 둘 이상, 라틴이 max(24, 일본 글자 × 2) 이하일 때만 뺌
        return latin == 0 || japanese < 2 || latin > Math.Max(24, japanese * 2) ? s : LatinWord().Replace(s, " ");
    }

    /// <summary>입력: 글·언어 / 반환: 언어에 맞춘 글 (Carrot localizePromptTextForProfile)</summary>
    /// <remarks>adaptStaticPromptLineForProfile이 고치는 세 줄과 previous·candidate·group 자료 줄은 이 요청 글에 없어 안 씀.
    /// 가나 글자·한글로 줄 빼기도 고정 줄에 한글이 없고 가나가 든 줄은 일본어 용어도 들어 있어 결과가 같아 안 씀 (SfxCodexPrompt.Localize와 같음)</remarks>
    private static string Localize(string text, SfxCodexPrompt.Language lang)
    {
        // 일본어 → 한국어는 그대로
        if (IsJaKo(lang)) return text;
        var lines = new List<string>();
        if (lang.Source == "auto") lines.Add(SfxCodexPrompt.AutoSourceLine);
        foreach (var line in text.Split('\n'))
        {
            // 자료 줄은 그대로, 원문이 일본어가 아닐 때 일본어 용어가 든 줄은 뺌, 나머지는 언어 이름과 jp·ko 키를 바꿈
            if (IsDataLine(line)) lines.Add(line);
            else if (lang.SourceBase == "ja" || !JapaneseTerm().IsMatch(line))
                lines.Add(KeyWord().Replace(NameWord().Replace(line, m => m.Value == "Japanese" ? lang.SourceName : lang.TargetName), m => m.Value == "jp" ? "source" : "target"));
        }
        return ManyBreaks().Replace(string.Join("\n", lines), "\n\n");
    }

    private static bool IsJaKo(SfxCodexPrompt.Language lang) => lang.SourceBase == "ja" && lang.TargetBase == "ko";

    /// <summary>입력: 줄 / 반환: 자료 줄인가 ("- " 목록·"hint N:"·답 꼴의 "source"/"target" 줄 — Carrot isDynamicPromptDataLine)</summary>
    private static bool IsDataLine(string line)
    {
        if (line.StartsWith("- ", StringComparison.Ordinal) || HintLine().IsMatch(line)) return true;
        int i = 0;
        while (i < line.Length && JsText.IsSpace(line[i])) i++;
        var rest = line.AsSpan(i);
        return i > 0 && (rest.StartsWith("\"source\":", StringComparison.Ordinal) || rest.StartsWith("\"target\":", StringComparison.Ordinal));
    }

    private static string Int(int v) => v.ToString(CultureInfo.InvariantCulture);
    private static string Px(double v) => Int((int)JsText.Round(v));

    // JS 정규식과 같게 낱말 경계·숫자는 ASCII (요청 글의 일본어 용어는 다 소문자라 대소문자 무시는 안 씀)
    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9'_-]{0,24}\b", RegexOptions.ECMAScript)]
    private static partial Regex LatinWord();
    [GeneratedRegex(@"\b(?:kana|katakana|hiragana|furigana|ruby|dakuten|sokuon)\b", RegexOptions.ECMAScript)]
    private static partial Regex JapaneseTerm();
    [GeneratedRegex(@"\b(?:Japanese|Korean)\b", RegexOptions.ECMAScript)]
    private static partial Regex NameWord();
    [GeneratedRegex(@"\b(?:jp|ko)\b", RegexOptions.ECMAScript)]
    private static partial Regex KeyWord();
    [GeneratedRegex(@"^hint \d+:", RegexOptions.ECMAScript)]
    private static partial Regex HintLine();
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBreaks();
}
