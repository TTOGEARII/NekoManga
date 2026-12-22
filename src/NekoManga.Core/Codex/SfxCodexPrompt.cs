using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Codex;

/// <summary>효과음 하나의 번역 대상</summary>
/// <param name="RegionId">자리 id</param>
/// <param name="Box">쪽 안 자리 (0~1000)</param>
/// <param name="Confidence">감지 점수</param>
/// <param name="RecognizedText">글자 읽기가 읽은 글 (없으면 null)</param>
public sealed record SfxCodexTarget(string RegionId, SfxBox Box, double Confidence, string? RecognizedText);

/// <summary>효과음 Codex 번역 요청의 글 — Carrot 원문 그대로 (sound-effect-translation.cjs·system-prompt·task-sections·work-context·localization, 377709c)</summary>
public static partial class SfxCodexPrompt
{
    private const int GlossaryLimit = 80, CharacterLimit = 40, StoryPages = 6, FeedbackChars = 600;
    // 문맥 예산 — Carrot Codex 번역 길의 기본 ctx(modelPresets DEFAULT_REMOTE_CONTEXT_TOKENS)와 workContextBudget의 상수
    private const int BudgetCtx = 65536, BudgetBaseInput = 6400, BudgetMinHeadroom = 2048;

    private const string GlossaryHeaderKo = "Use these glossary entries for consistency. If the source text matches an entry or alias, prefer the target Korean exactly unless Image 1 clearly proves a different meaning.";
    private const string GlossaryHeaderOther = "Use glossary source terms and aliases for identity and meaning. Stored target values may come from an earlier target language: reuse one exactly only when it is already written in the requested target language; otherwise translate or localize it into the requested target language.";
    private const string CharacterHeaderKo = "Character/name memory. Keep names and speech style consistent when translating dialogue.";
    private const string CharacterHeaderOther = "Character/name memory. Stored display and target names may come from an earlier target language; use them as identity hints and render names and dialogue in the requested target language.";
    internal const string AutoSourceLine = "Automatically identify the source language from the supplied visible text or source strings, separately for mixed-language passages. Do not assume Japanese or any other fixed language. Preserve the original wording when transcribing; translate into the requested target language. Infer reading order from the actual writing and layout.";

    private static readonly string[] SystemLines =
    [
        "You are an OCR and manga-translation engine.",
        "Return only the single JSON object format requested by the user prompt.",
        "Image 1 is the coordinate authority. Geometry accuracy comes before Korean text fit.",
        "Use the full-page context image, glossary, and story memory only to understand speaker, tone, terms, and continuity for the visible Japanese inside Image 1.",
        "Render ordinary speech, captions, labels, and notes in natural horizontal Korean by default.",
    ];

    internal static readonly string[] TaskLines =
    [
        "Task",
        "You are given Image 1, a user-selected crop from a Japanese manga page, plus Image 2, the original full page for context.",
        "Image 1 is the coordinate-authority selected crop.",
        "Use Image 2 only to understand the speaker, surrounding scene, nearby dialogue flow, and whether Image 1 is part of a larger balloon.",
        "Translate the readable Japanese visible inside Image 1 into concise natural Korean.",
        "Read the whole selected crop before deciding the final Japanese source string.",
        "For one speech bubble, caption plate, note, sign, label, or continuous SFX shape, gather its visible columns and lines in natural Japanese reading order.",
        "The bbox coordinates belong to Image 1.",
    ];

    private static readonly string[] ContractLines =
    [
        "Contract sound-effect-translation-v3.",
        "This request has one fixed target only. Image 1 is its enlarged high-detail crop; Image 2 is the whole-page context with the target marked by translucent cyan fill and a magenta outline.",
        "Use the marker to locate the target in the scene. Read the original glyphs from Image 1, not the tinted context image. Ignore unrelated text in the crop margin and elsewhere on the page.",
        "Candidate identity and geometry are fixed. Never add, merge, split, move, or delete a candidate.",
        "Read all glyphs forming this target, including repeated and prolonged lettering. OCR is only a fallible reference; the visible source in Image 1 takes precedence over missing, incomplete or conflicting OCR.",
        "Use the scene, nearby dialogue, glossary and story memory to understand the meaning and tone. For sounds, preserve rhythm, repetition, duration and intensity in natural Korean comic lettering; for an expressive phrase, preserve its meaning rather than forcing it into an onomatopoeia.",
        "Do not mechanically transliterate kana or add an explanation of the scene.",
    ];

    private static readonly string[] AnswerLines =
    [
        "Return exactly one JSON object containing an items array with one item and only these keys:",
        "regionId, verdict, confirmedSource, translation, confidence",
        "verdict must be exactly \"sound\", \"reaction\", or \"uncertain\". Use uncertain only for an unreadable/non-text target or ordinary dialogue; OCR uncertainty alone is not sufficient.",
        "confirmedSource is the Japanese text read from Image 1. translation is one coherent, concise Korean translation; it must be empty for uncertain candidates. confidence is a number from 0 to 1.",
        "Do not return bbox, coordinates, explanations, or any regionId not listed here.",
        "Fixed target (bbox is a full-page locator only):",
    ];

    /// <summary>입력: 원문·번역 언어 코드 / 반환: 시스템 글 (Codex baseInstructions — Carrot regionCropMode 갈래)</summary>
    public static string SystemPrompt(string sourceLang, string targetLang) =>
        Localize(string.Join("\n\n", SystemLines), Language.Of(sourceLang, targetLang));

    /// <summary>입력: 대상·문맥·언어·몇 번째 시도·다시 보내는 까닭 / 반환: 사용자 글</summary>
    /// <exception cref="InvalidOperationException">문맥을 다 덜어도 지침·인물 말투를 담을 자리가 모자랄 때</exception>
    public static string UserPrompt(SfxCodexTarget t, SfxCodexContext ctx, string sourceLang, string targetLang, int attempt, string? feedback)
    {
        var lang = Language.Of(sourceLang, targetLang);
        int tries = attempt != 0 ? attempt : 1;
        var why = JsText.Trim(LineBreaks().Replace(feedback ?? "", " "));
        if (why.Length > FeedbackChars) why = why[..FeedbackChars];
        var lines = new List<string>(TaskLines);
        lines.AddRange(WorkContext(Budget(ctx), lang.TargetBase == "ko"));
        lines.AddRange(ContractLines);
        lines.Add("Visual-reading attempt=" + tries.ToString(CultureInfo.InvariantCulture) + ".");
        // 두 번째부터는 앞 답이 걸린 까닭을 알림
        if (tries > 1 && why.Length > 0)
        {
            lines.Add("- Validation failure: " + why);
            lines.Add("Read Image 1 again and correct that problem; do not simply repeat the rejected answer.");
        }
        lines.AddRange(AnswerLines);
        lines.Add($"- regionId={t.RegionId} bbox={Num(t.Box.X)},{Num(t.Box.Y)},{Num(t.Box.W)},{Num(t.Box.H)} optionalHayaiOcrHint={OcrHint(JsText.Trim(t.RecognizedText ?? ""))} detectorConfidence={Num(t.Confidence)}");
        return Localize(string.Join("\n", lines), lang);
    }

    /// <summary>입력: 자리 id / 반환: 답 꼴 (Codex outputSchema — 한 항목, id는 이 자리만)</summary>
    public static JsonObject Schema(string regionId)
    {
        if (string.IsNullOrEmpty(regionId)) throw new ArgumentException("A fixed sound-effect target is required", nameof(regionId));
        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("items"),
            ["properties"] = new JsonObject
            {
                ["items"] = new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 1,
                    ["maxItems"] = 1,
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("regionId", "verdict", "confirmedSource", "translation", "confidence"),
                        ["properties"] = new JsonObject
                        {
                            ["regionId"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(regionId) },
                            ["verdict"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("sound", "reaction", "uncertain") },
                            ["confirmedSource"] = new JsonObject { ["type"] = "string" },
                            ["translation"] = new JsonObject { ["type"] = "string" },
                            ["confidence"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 },
                        },
                    },
                },
            },
        };
    }

    /// <summary>입력: 보내는 크롭 크기·크롭의 원래 크기 / 반환: 그림 1 설명 (Carrot은 'Original page size' 자리에 크롭의 원래 크기를 넣음)</summary>
    public static string Image1Note(int w, int h, int srcW, int srcH) =>
        "Image 1: the selected manga crop. Use it as the geometry authority." + Size(w, h)
        + (srcW > 0 && srcH > 0 ? $" Original page size is {Int(srcW)}x{Int(srcH)} px." : "");

    /// <summary>입력: 보내는 쪽 그림 크기 / 반환: 그림 2 설명</summary>
    public static string Image2Note(int w, int h) =>
        "Image 2: the original full manga page for selected-region context only. Use it to understand speaker, surrounding scene, nearby dialogue flow, and whether Image 1 is part of a larger balloon. Do not use it as the coordinate authority, and do not output text visible only outside Image 1." + Size(w, h);

    private static string Size(int w, int h) => w > 0 && h > 0 ? $" It is {Int(w)}x{Int(h)} px." : "";
    private static string Int(int v) => v.ToString(CultureInfo.InvariantCulture);
    private static string Num(double v) => JsText.Number(double.IsFinite(v) ? v : 0);

    /// <summary>입력: 다듬은 읽기 글 / 반환: 힌트 칸의 글 (없음 · 글자 없음 → 무시 · 그 밖 → 참고)</summary>
    private static string OcrHint(string hint) =>
        hint.Length == 0 ? "NONE (read the image yourself)"
        : !JsText.HasLetterOrNumber(hint) ? JsText.Stringify(hint) + " (IGNORE: no readable source text; read Image 1 yourself)"
        : JsText.Stringify(hint) + " (independent reading; reconcile with Image 1 and preserve supported repetition)";

    /// <summary>입력: (예산을 지난) 문맥·번역 언어가 한국어인가 / 반환: 작품 문맥 줄들 (Carrot buildWorkContextSection, regionCropMode)</summary>
    internal static IEnumerable<string> WorkContext(SfxCodexContext c, bool targetKo)
    {
        yield return "Work glossary and story memory";
        yield return "Use these notes only as translation context for the visible Japanese inside Image 1.";
        yield return "Glossary and character entries are stronger than story memory. Story memory may contain earlier OCR or translation mistakes, so use it only for context unless the visible source text supports it.";
        var glossary = c.Glossary.Where(g => JsText.Trim(g.Target).Length > 0).Take(GlossaryLimit).ToList();
        if (glossary.Count > 0)
        {
            yield return targetKo ? GlossaryHeaderKo : GlossaryHeaderOther;
            yield return "When a glossary term is written as kanji with furigana/ruby, the kanji and ruby are one term. Translate that term once using the glossary target, and do not treat ruby as an extra name after particles like の.";
            foreach (var g in glossary) yield return GlossaryLine(g);
        }
        if (c.Characters.Count > 0)
        {
            yield return targetKo ? CharacterHeaderKo : CharacterHeaderOther;
            // 앞 40명 + 그 뒤는 말투 있는 인물만
            foreach (var ch in c.Characters.Where((ch, i) => i < CharacterLimit || HasVoice(ch))) yield return CharacterLine(ch);
        }
        if (c.Story.Count > 0)
        {
            yield return "Recent story context from previous pages. Use it only to resolve pronouns, omitted subjects, relationships, tone, and continuity for Image 1.";
            foreach (var p in c.Story.TakeLast(StoryPages)) yield return StoryLine(p);
        }
        yield return RulesLine(c.Instructions);
    }

    private static string GlossaryLine((string Source, string Target) g) => $"- [term] {JsText.Sanitize(g.Source, 80)} => {JsText.Sanitize(g.Target, 80)}";

    private static string CharacterLine((string Name, string Voice) c) =>
        $"- {JsText.Sanitize(c.Name, 80)}: sourceNames={JsText.Sanitize("", 160)} targetName={JsText.Sanitize(c.Name, 80)} speechStyle={JsText.Stringify(c.Voice.Length > 0 ? c.Voice : "custom")}";

    private static string StoryLine((int PageIndex, string PageName, string Digest) p) =>
        $"- {(p.PageIndex >= 0 ? $"p{Int(p.PageIndex + 1)} " : "")}{JsText.Sanitize(p.PageName)}: {JsText.Sanitize(p.Digest)}";

    /// <summary>입력: 지침 글 / 반환: 지침 줄 (비면 빈 줄)</summary>
    private static string RulesLine(string instructions) =>
        JsText.Trim(instructions).Length > 0
            ? "Work translation instructions (take precedence over default wording and style guidance; preserve the required response format and block identities):\n- workInstructions=" + JsText.Stringify(instructions)
            : "";

    private static bool HasVoice((string Name, string Voice) c) => JsText.Trim(c.Voice).Length > 0;

    /// <summary>문맥 예산 (Carrot prunePromptWorkContextForBudget — From이 짓는 문맥에서 걸리는 갈래만)</summary>
    /// <returns>남는 자리가 2,048 토큰 아래면 앞 쪽 요지 → 용어집 → 말투 없는 인물 차례로 뺀 문맥</returns>
    /// <exception cref="InvalidOperationException">다 빼도 모자란데 지침이나 말투 있는 인물이 있을 때</exception>
    internal static SfxCodexContext Budget(SfxCodexContext ctx)
    {
        var c = ctx;
        if (Headroom(c) < BudgetMinHeadroom && c.Story.Count > 0) c = c with { Story = [] };
        if (Headroom(c) < BudgetMinHeadroom && c.Glossary.Count > 0) c = c with { Glossary = [] };
        if (Headroom(c) < BudgetMinHeadroom && c.Characters.Any(ch => !HasVoice(ch))) c = c with { Characters = c.Characters.Where(HasVoice).ToList() };
        // 덜어도 모자라면 지침·말투를 잘라 보내지 않고 멈춤 (Carrot)
        if (Headroom(c) < BudgetMinHeadroom && (JsText.Trim(ctx.Instructions).Length > 0 || ctx.Characters.Any(HasVoice)))
            throw new InvalidOperationException(Loc.T("번역 지침과 인물 말투를 다 담을 자리가 모자라다냥. 인물 메모나 작품 메모를 줄여 줘냥."));
        return c;
    }

    /// <summary>입력: 문맥 / 반환: 남는 출력 자리 (토큰 = 글자 수 ÷ 2 올림, 머리글은 늘 한국어 판·이야기는 일반 판 — Carrot 예산 그대로)</summary>
    private static int Headroom(SfxCodexContext c)
    {
        int tokens = Tokens(string.Join("\n", "Work glossary and story memory", "Do not output these notes as records.", RulesLine(c.Instructions)));
        if (c.Glossary.Count > 0) tokens += Tokens(string.Join("\n", c.Glossary.Select(GlossaryLine).Prepend(GlossaryHeaderKo)));
        if (c.Characters.Count > 0) tokens += Tokens(string.Join("\n", c.Characters.Select(CharacterLine).Prepend(CharacterHeaderKo)));
        if (c.Story.Count > 0)
            tokens += Tokens(string.Join("\n", c.Story.Select(StoryLine).Prepend("Recent story context from previous pages. Use it only to resolve pronouns, omitted subjects, relationships, tone, and continuity. Do not output these notes as records.")));
        return Math.Max(0, BudgetCtx - BudgetBaseInput - tokens);
    }

    private static int Tokens(string text) => (text.Length + 1) / 2;

    /// <summary>입력: 글·언어 / 반환: 언어에 맞춘 글 (Carrot localizePromptTextForProfile — 효과음 요청 글에서 걸리는 갈래만)</summary>
    /// <remarks>고정 줄에는 한글이 없고 가나가 든 줄은 일본어 용어도 들어 있어, 한글 줄 빼기·가나 글자 보기는 결과가 같아 안 씀</remarks>
    private static string Localize(string text, Language lang)
    {
        var lines = new List<string>();
        if (lang.Source == "auto") lines.Add(AutoSourceLine);
        foreach (var line in text.Split('\n'))
        {
            // 자료 줄("- …")은 그대로, 원문이 일본어가 아닐 때 일본어 용어가 든 줄은 뺌, 나머지는 언어 이름을 바꿈
            if (line.StartsWith("- ", StringComparison.Ordinal)) lines.Add(line);
            else if (lang.SourceBase == "ja" || !JapaneseTerm().IsMatch(line))
                lines.Add(NameWord().Replace(line, m => m.Value == "Japanese" ? lang.SourceName : lang.TargetName));
        }
        return string.Join("\n", lines);
    }

    // JS 정규식과 같게 낱말 경계는 ASCII (요청 글의 일본어 용어는 다 소문자라 대소문자 무시는 안 씀)
    [GeneratedRegex(@"\b(?:kana|katakana|hiragana|furigana|ruby|dakuten|sokuon)\b", RegexOptions.ECMAScript)]
    private static partial Regex JapaneseTerm();
    [GeneratedRegex(@"\b(?:Japanese|Korean)\b", RegexOptions.ECMAScript)]
    private static partial Regex NameWord();
    [GeneratedRegex("[\r\n]+")]
    private static partial Regex LineBreaks();

    /// <summary>요청 글의 언어 (Carrot resolvePromptLanguageProfile)</summary>
    internal sealed record Language(string Source, string SourceBase, string TargetBase, string SourceName, string TargetName)
    {
        private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
        {
            ["ja"] = "Japanese", ["ko"] = "Korean", ["en"] = "English", ["zh-Hans"] = "Simplified Chinese", ["zh-Hant"] = "Traditional Chinese",
            ["zh"] = "Simplified Chinese", ["ar"] = "Arabic", ["bg"] = "Bulgarian", ["bn"] = "Bengali", ["ca"] = "Catalan", ["cs"] = "Czech",
            ["da"] = "Danish", ["de"] = "German", ["el"] = "Greek", ["es"] = "Spanish", ["fa"] = "Persian", ["fi"] = "Finnish", ["fil"] = "Filipino",
            ["fr"] = "French", ["he"] = "Hebrew", ["hi"] = "Hindi", ["hr"] = "Croatian", ["hu"] = "Hungarian", ["id"] = "Indonesian", ["it"] = "Italian",
            ["ka"] = "Georgian", ["km"] = "Khmer", ["lo"] = "Lao", ["mn"] = "Mongolian", ["ms"] = "Malay", ["my"] = "Burmese", ["nl"] = "Dutch",
            ["no"] = "Norwegian", ["pl"] = "Polish", ["pt"] = "Portuguese", ["pt-BR"] = "Brazilian Portuguese", ["ro"] = "Romanian", ["ru"] = "Russian",
            ["sk"] = "Slovak", ["sr"] = "Serbian", ["sv"] = "Swedish", ["sw"] = "Swahili", ["ta"] = "Tamil", ["te"] = "Telugu", ["th"] = "Thai",
            ["tr"] = "Turkish", ["uk"] = "Ukrainian", ["ur"] = "Urdu", ["vi"] = "Vietnamese",
        };

        private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "zh-Hans", ["zh-SG"] = "zh-Hans", ["zh-TW"] = "zh-Hant", ["zh-HK"] = "zh-Hant", ["zh-MO"] = "zh-Hant",
        };

        /// <summary>입력: 설정의 원문·번역 언어 / 반환: 언어 (원문이 이상하면 자동 감지, 번역이 이상하면 한국어)</summary>
        public static Language Of(string source, string target)
        {
            string src = Code(source, "auto"), tgt = Code(target, "ko");
            return new Language(src, Base(src), Base(tgt), NameOf(src), NameOf(tgt));
        }

        /// <summary>입력: 언어 코드·대신할 값 / 반환: 꼴을 맞춘 코드 (첫 마디 소문자, 넉 자 글자 마디는 첫 자만 대문자, 두 자 글자 마디는 대문자) — 틀린 꼴이면 대신할 값</summary>
        private static string Code(string? value, string fallback)
        {
            var text = JsText.Trim(value ?? "");
            if (text.Length == 0) return fallback;
            var canonical = string.Join("-", text.Split('-').Select((sub, i) =>
                i == 0 ? sub.ToLowerInvariant()
                : sub.Length == 4 && sub.All(char.IsAsciiLetter) ? char.ToUpperInvariant(sub[0]) + sub[1..].ToLowerInvariant()
                : sub.Length == 2 && sub.All(char.IsAsciiLetter) ? sub.ToUpperInvariant()
                : sub.ToLowerInvariant()));
            return canonical.Length <= 40 && CodeShape().IsMatch(canonical) ? canonical : fallback;
        }

        private static string Base(string code) => Code(code, "auto").Split('-')[0].ToLowerInvariant();

        private static string NameOf(string code)
        {
            if (code == "auto") return "automatically detected source-language";
            if (Names.TryGetValue(code, out var name)) return name;
            if (Alias(code) is { } alias && Names.TryGetValue(alias, out name)) return name;
            return Names.TryGetValue(Base(code), out name) ? name : code.ToUpperInvariant();
        }

        private static string? Alias(string code)
        {
            if (Aliases.TryGetValue(code, out var direct)) return direct;
            var subs = code.Split('-');
            if (subs[0] != "zh") return null;
            return subs.Contains("Hant") || subs.Any(s => s is "TW" or "HK" or "MO") ? "zh-Hant" : "zh-Hans";
        }
    }

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-zA-Z0-9]{1,16})*\z")]
    private static partial Regex CodeShape();
}
