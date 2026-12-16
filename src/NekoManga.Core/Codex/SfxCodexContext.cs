using NekoManga.Core.Engine;

namespace NekoManga.Core.Codex;

/// <summary>효과음 번역 요청에 넣는 작품 문맥 (Carrot 작업 문맥 — 용어집·인물 말투·앞 쪽 요지·번역 지침)</summary>
/// <param name="Glossary">용어집 (원문, 번역)</param>
/// <param name="Characters">인물 (이름, 말투)</param>
/// <param name="Story">앞 쪽 (쪽 번호 0부터, 파일 이름, 번역 요지)</param>
/// <param name="Instructions">번역 지침 한 글 (Carrot workInstructions)</param>
public sealed record SfxCodexContext(
    IReadOnlyList<(string Source, string Target)> Glossary,
    IReadOnlyList<(string Name, string Voice)> Characters,
    IReadOnlyList<(int PageIndex, string PageName, string Digest)> Story,
    string Instructions)
{
    private const int GlossaryLimit = 80, StoryPages = 6, DigestChars = 400;

    /// <summary>입력: 설정·작업의 쪽 파일 목록·지금 쪽 번호·쪽 파일 → 대사 번역들(식자 정보가 없으면 null) / 반환: 문맥</summary>
    /// <remarks>용어집 앞 80개, 인물은 전부(말투가 다 있어 Carrot 규칙상 모두 남음), 이야기 = 앞 쪽 가운데 번역이 있는 최근 6쪽</remarks>
    public static SfxCodexContext From(AppSettings s, IReadOnlyList<string> pageFiles, int pageIndex, Func<string, IReadOnlyList<string>?> translationsOf)
    {
        var story = new List<(int, string, string)>();
        for (int i = Math.Min(pageIndex, pageFiles.Count) - 1; i >= 0 && story.Count < StoryPages; i--)
        {
            var digest = Digest(translationsOf(pageFiles[i]) ?? []);
            // 번역이 하나도 없는 쪽은 건너뜀
            if (digest.Length > 0) story.Add((i, Path.GetFileName(pageFiles[i]), digest));
        }
        story.Reverse();
        return new SfxCodexContext(Engine.Glossary.Parse(s.TranslateGlossary).Take(GlossaryLimit).ToList(),
            TranslateGuide.ParseCharacters(s.TranslateCharacters), story, InstructionsOf(s));
    }

    /// <summary>입력: 설정 / 반환: 경칭·효과음·말투 문장(Carrot workInstructionsText) + 작품 메모(4,000자까지)를 줄바꿈으로 이은 글</summary>
    private static string InstructionsOf(AppSettings s)
    {
        var lines = new List<string>
        {
            s.TranslateHonorifics switch
            {
                "Natural" => "호칭과 경칭은 번역 언어와 인물 관계에 맞게 자연스럽게 옮긴다.",   // loc:none
                "Drop" => "호칭에 붙은 경칭은 생략한다.",   // loc:none
                _ => "원문의 호칭과 경칭을 유지한다.",   // loc:none
            },
            "효과음은 번역 언어의 자연스러운 효과음으로 옮긴다.",   // loc:none
            s.TranslateTone == "Literal" ? "원문의 표현과 의미를 살려 직역에 가깝게 번역한다." : "번역 언어에 맞는 자연스러운 대사로 번역한다.",   // loc:none
        };
        var notes = s.TranslateNotes.Trim();
        if (notes.Length > 0) lines.Add(notes.Length > TranslateGuide.MaxNotesChars ? notes[..TranslateGuide.MaxNotesChars] : notes);
        return string.Join("\n", lines);
    }

    /// <summary>입력: 한 쪽의 번역들 / 반환: 줄마다 공백을 줄여 ' / '로 이은 400자 요지 (Carrot compactLines)</summary>
    internal static string Digest(IReadOnlyList<string> lines) =>
        JsText.Cut(string.Join(" / ", lines.Select(JsText.Squash).Where(l => l.Length > 0)), DigestChars);
}
