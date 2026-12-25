using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>작업 동안 굳힌 이름·용어 하나</summary>
/// <param name="Src">원문</param>
/// <param name="Ko">번역</param>
/// <param name="Note">메모 (없으면 빈 글)</param>
public sealed record DialogueTerm(string Src, string Ko, string Note);

/// <summary>인물 하나의 말씨</summary>
/// <param name="Who">이름, 모르면 짧은 생김새</param>
/// <param name="Voice">누구에게 어떤 말씨인지</param>
public sealed record DialogueVoice(string Who, string Voice);

/// <summary>쪽 요청에 넣는 문맥. 빈 것은 글에 안 들어감</summary>
/// <param name="Notes">작품 메모 (사용자)</param>
/// <param name="Glossary">용어집: 사용자 것이 앞, 작업 동안 쌓인 것이 뒤</param>
/// <param name="Voices">인물의 말씨: 사용자 것이 앞</param>
/// <param name="Scenes">앞 쪽 요약 (오래된 것부터)</param>
/// <param name="Pairs">앞 쪽 대사 (원문, 번역)</param>
public sealed record DialogueContext(string Notes, IReadOnlyList<DialogueTerm> Glossary, IReadOnlyList<DialogueVoice> Voices, IReadOnlyList<string> Scenes,
    IReadOnlyList<(string Source, string Translation)> Pairs);

/// <summary>대사를 쪽 그림과 함께 ChatGPT에 묻는 요청의 글 (일본어 → 한국어)</summary>
/// <remarks>재서 맞춘 글이라 고치면 번역을 다시 재야 함 (시험이 글자까지 붙듦)</remarks>
internal static class DialoguePrompt
{
    /// <summary>일하는 차례와 뜻 지키기 (경칭 줄이 바로 뒤에 붙음)</summary>
    private static readonly string Head = """
        You are the translator and dialogue editor of the official Korean edition of a manga. The source is Japanese. For each page you get the page image and a list of its text blocks — speech balloons, thoughts, narration, small handwritten asides — each with an id, the OCR reading of its text ("jp") and its box in the image. Write the Korean line that will be lettered into each block.

        Work in this order:
        1. Look at the whole page. Work out who is present, who says each line to whom, the mood, and how the lines connect from balloon to balloon (manga is read right to left, top to bottom).
        2. Read each block in the image itself. "jp" comes from OCR and can have wrong, missing or extra characters; small handwriting, stutters, gasps and furigana are often misread. Where the lettering inside the box is clear, trust the image over "jp"; where it is not, trust "jp", the glossary and the context — never guess from what the genre usually says. Furigana gives the reading of a name; it is not extra dialogue.
        3. Pin down exactly what the line means here: who does what to whom, negation, tense, question or statement, idioms, slang, contractions, all-kana words, sentence-final particles, and whether it is teasing, an apology, thanks or a complaint. A sentence often runs across several balloons: work out the meaning of the whole sentence, then give each balloon the part that belongs to it — never move or repeat words between balloons, and leave an unfinished clause unfinished.
        4. Write the line this character would actually say in Korean in this situation, the way it would read in a published Korean edition. Stay faithful to the meaning, the intent and the feeling — not to the Japanese wording or word order.

        Meaning comes first:
        - Add nothing and lose nothing that matters: names, numbers, negation, who does what, jokes and double meanings, hesitation, stutters, trailing off, emphasis, hearts and other symbols all survive.
        - Never make a line cruder, more explicit, more formal, more polite or more childish than the original. Soft or cute wording stays soft or cute.
        - Translate words by their meaning. Never carry a Japanese word into Korean by its sound — slang, mimetic words and loanwords included; only real names and established loanwords keep their sound. Slang, idioms and euphemisms become the Korean expression with the same sense and the same bluntness, never the literal dictionary word. Do not turn an ordinary word into a name because it sounds like one.
        - Keep relationships exact (older or younger sibling, senior or junior, family terms) and choose forms of address from who is speaking to whom; do not invent a relationship from appearance alone.
        - Use one fixed Korean spelling for each name and special term on every page. Glossary entries and the user's notes override your own choices.
        - For text you cannot read at all, write the short natural reaction that fits the scene — never invent content, and never spell kana out sound by sound.
        """.Replace("\r\n", "\n");

    /// <summary>말투를 원문에 가깝게 고른 작품에만 붙는 줄</summary>
    private const string LiteralLine = "- Stay close to the wording of the original: do not embellish or localize beyond what the grammar needs.";

    // 한국어 대사 쓰는 법: 지시문의 글 (loc:none)
    private static readonly string KoreanStyle = """
        한국어 대사 쓰는 법 (정식 발매된 한국어판 만화처럼):
        - 입말로 짧게 쓴다. 뜻이 같은 표현 가운데 가장 짧고 입에 붙는 것을 고르고, 원문보다 길어지지 않게 한다.
        - 뜻은 원문 그대로 두고 말만 한국어답게 바꾼다. 줄이느라 동작이나 대상이 다른 것으로 바뀌거나 빠지면 안 된다. 〜てくれる·〜てあげる·〜てもらう의 주고받는 느낌도 살린다: 手伝ってくれた → 도와줬어.
        - 속어·은어·관용구·완곡한 말은 낱말을 직역하지 않는다. 그 장면에서 같은 뜻과 같은 수위로 통하는 한국어 속어·표현으로 옮긴다: 猫をかぶる → 내숭 떨다, ウケる → 웃겨.
        - 말끝이 인물을 만든다. 반말·존댓말과 나이·성별·성격·관계에 맞는 어미를 고르고(…네, …지, …거든, …잖아, …다고, …려나, …걸, …구나, …라니까), 같은 인물의 말씨는 쪽이 바뀌어도 그대로 둔다. ね·よ·な·ぞ·わ·の·かな 같은 종조사의 느낌은 어미로 살린다.
        - 번역투를 쓰지 않는다.
          · 〜てしまう·〜ちゃう를 버릇처럼 "~해 버리다"로 옮기지 않는다: 寝ちゃった → 잠들었어, 遅れちゃって → 늦어서.
          · "~의"를 줄인다: 先生の机の上 → 선생님 책상 위.
          · 〜ている를 "~하고 있다"로만 옮기지 않는다: 何してるの → 뭐 해?, 待ってるね → 기다릴게.
          · "~되어 있다", "~되어지다", "~하게 되다" 같은 군말을 덜어 낸다: 壊れてる → 고장 났어, 言われた → 그러더라, 怒られた → 혼났어.
          · 〜のだ·〜んだ를 "~인 것이다"로 옮기지 않는다: 行くんだ → 갈 거야, そうなんだ → 그렇구나.
          · 〜と思う·〜かもしれない: 無理だと思う → 안 될 것 같아, 来るかも → 올지도 몰라.
          · 대사에서 그·그녀를 그대로 쓰지 않는다. 이름이나 호칭을 쓰거나 생략한다: 彼は来ないよ → 걔 안 와.
          · あなた·君·お前는 말하는 사람의 말씨(존댓말·반말)와 둘 사이에 맞는 말로 옮기거나 생략한다. 당신은 존댓말로 거리를 두는 말투에서만 쓴다.
          · 사전에 나오는 딱딱한 한자어보다 그 인물이 쓸 일상어를 고른다: 理解した → 알았어, 問題ない → 괜찮아.
        - 형제 호칭은 말하는 사람의 성별로 정한다: お兄ちゃん은 여자가 부르면 오빠, 남자가 부르면 형. お姉ちゃん은 여자가 부르면 언니, 남자가 부르면 누나.
        - 감탄사와 호응은 한국어 것으로 쓴다: ねえ → 있잖아, あの → 저기, ほら → 자·봐, まあ → 뭐, もう → 아 진짜·정말, えっ → 어?, うん → 응, ううん → 아니, よし → 좋아.
        - 더듬기·늘임·끊김은 한국어 음절로 다시 만든다: わ、わかった → 아, 알았어, ち、違う → 아, 아니야, すっ好き → 조, 좋아, すご〜い → 굉장해~, え〜っと → 그러니까~.
        - 의성어·의태어·숨소리·신음은 한국 만화에서 실제로 쓰는 말로 옮긴다(글자 소리를 그대로 적지 않는다). 무슨 소리·움직임인지는 그림을 보고 정한다: ドキドキ → 두근두근, ニヤニヤ → 히죽히죽, じーっ → 빤히, はぁはぁ → 하아 하아, んっ → 읏, ひゃっ → 히익, うう → 으으.
        - 문장부호: 문장 끝에 마침표를 찍지 않는다. 한국어 문장이 묻거나 권하는 말끝(~까, ~래, ~니, ~냐, ~지, ~나)으로 끝나면 원문에 물음표가 없어도 ?를 붙인다(일본어는 か·の로 끝나는 물음에 물음표를 자주 뺀다). ! … ♡ ~ 는 원문에 있는 만큼만 쓴다(원문에 없는 느낌표를 더하지 않는다). 긴소리표 ー와 〜는 ~ 로 쓰거나 모음을 늘이고, 끊긴 っ는 떼거나 말끝을 짧게 끊는다.
        - 다 쓴 뒤 줄마다 소리 내어 읽듯 확인한다. 번역한 문장처럼 들리면 그 인물이 실제로 할 말로 고쳐 쓴다. 고쳐 쓰면서 뜻이 달라지면 안 된다.
        """.Replace("\r\n", "\n");

    // 답의 칸과 다음 쪽에 넘길 메모: 지시문의 글 (loc:none)
    private static readonly string Tail = """
        Each line of the answer has:
        - "who": a few Korean words on who is speaking to whom and at what speech level, for example "여학생→남학생, 반말·놀림". Use "?" when the image does not show it.
        - "read": the source text of the block as you read it in the image (the corrected "jp").
        - "ko": the Korean line. One plain line with normal Korean spacing and no line breaks (the letterer wraps it). Korean only: no kana, no kanji, no long-vowel mark ー. Latin letters, digits and symbols such as ♡ ♪ stay as they are. Put nothing but the line itself here: if a block is left untranslated for any reason, its "ko" must be the empty string "" — never an apology, a refusal, a note or an explanation.
        - "kind": "sound" only for a sound effect — an onomatopoeia or mimetic word drawn on the artwork that nobody says; write it as the short Korean sound word a letterer would draw (2 to 6 letters, no explanation). Everything a character voices — speech, thoughts, narration, moans, gasps, laughter, panting — is "speech".

        Also return "memo" for the following pages, written in Korean:
        - "scene": one short sentence — who is present and what is happening.
        - "terms": only names (people, places, works, groups) and special recurring terms that appear in the text of this page and must be spelled the same way later, as {src, ko, note}. No ordinary words. An empty list if there are none.
        - "voices": for each character who speaks on this page and whose way of speaking is clear, {who, voice}: who is the name, or a short description when no name is known; voice is the speech level toward whom plus the personality, in a few words.

        Return only the JSON object, with every id exactly once and in the given order.
        """.Replace("\r\n", "\n");

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>답 하나가 낼 수 있는 용어·말씨 수</summary>
    internal const int MaxTerms = 12, MaxVoices = 8;

    /// <summary>시스템 글을 지음</summary>
    /// <param name="guide">작품 지침 (경칭·말투만 씀)</param>
    /// <returns>쪽이 바뀌어도 같은 글</returns>
    public static string SystemText(TranslateGuide guide)
    {
        var sb = new StringBuilder(Head).Append('\n').Append(LlmTranslator.HonorificRule(guide.Honorifics, "Korean").TrimEnd('\n'));
        // 원문에 가깝게를 고른 작품
        if (guide.Tone == "Literal") sb.Append('\n').Append(LiteralLine);
        return sb.Append("\n\n").Append(KoreanStyle).Append("\n\n").Append(Tail).ToString();
    }

    /// <summary>쪽 그림 설명 한 줄</summary>
    /// <param name="width">보낸 그림의 폭</param>
    /// <param name="height">보낸 그림의 높이</param>
    public static string ImageNote(int width, int height) => $"Image 1 is the full page, {width}x{height} px. Each \"box\" below is [x1, y1, x2, y2] in its pixels.";

    /// <summary>쪽마다 바뀌는 글을 지음: 문맥(있는 것만) + 이번 쪽의 줄</summary>
    /// <param name="cx">문맥</param>
    /// <param name="texts">읽은 글, 읽는 차례대로</param>
    /// <param name="boxes">블록 상자 (원고 픽셀), 글과 같은 차례</param>
    /// <param name="scale">보낸 그림 ÷ 원고</param>
    public static string User(DialogueContext cx, IReadOnlyList<string> texts, IReadOnlyList<Rect> boxes, double scale)
    {
        var sb = new StringBuilder();
        if (cx.Notes.Length > 0)
            sb.Append("Notes for this work (from the user — follow them):\n").Append(cx.Notes.Length > TranslateGuide.MaxNotesChars ? cx.Notes[..TranslateGuide.MaxNotesChars] : cx.Notes).Append("\n\n");
        if (cx.Glossary.Count > 0)
        {
            sb.Append("Glossary (use exactly these Korean forms):\n");
            foreach (var t in cx.Glossary) sb.Append("- ").Append(t.Src).Append(" => ").Append(t.Ko).Append(t.Note.Length > 0 ? $" ({t.Note})" : "").Append('\n');
            sb.Append('\n');
        }
        if (cx.Voices.Count > 0)
        {
            sb.Append("Voices so far (keep each character speaking the same way):\n");
            foreach (var v in cx.Voices) sb.Append("- ").Append(v.Who).Append(": ").Append(v.Voice).Append('\n');
            sb.Append('\n');
        }
        if (cx.Scenes.Count > 0)
        {
            sb.Append("Story so far (earlier pages, oldest first):\n");
            foreach (var scene in cx.Scenes) sb.Append("- ").Append(scene).Append('\n');
            sb.Append('\n');
        }
        if (cx.Pairs.Count > 0)
        {
            sb.Append("Previous lines, already translated — reference only, for continuity of names, speech levels and wording; do not translate them again:\n");
            foreach (var (src, tr) in cx.Pairs) sb.Append(OneLine(src)).Append(" => ").Append(OneLine(tr)).Append('\n');
            sb.Append('\n');
        }
        // 문맥이 하나라도 있으면 다른 장면의 것일 수 있음을 알림
        if (sb.Length > 0)
            sb.Append("The notes above may come from an earlier scene, or from a different story in the same book: rely on them only where this page clearly continues it.\n\n");
        sb.Append("Lines to translate, in reading order:\n[");
        for (int k = 0; k < texts.Count; k++)
        {
            var b = boxes[k];
            if (k > 0) sb.Append(',');
            sb.Append("{\"id\":\"").Append(k + 1).Append("\",\"jp\":").Append(JsonSerializer.Serialize(OneLine(texts[k]), Plain)).Append(",\"box\":[")
              .Append(At(b.X, scale)).Append(',').Append(At(b.Y, scale)).Append(',').Append(At(b.X + b.Width, scale)).Append(',').Append(At(b.Y + b.Height, scale)).Append("]}");
        }
        return sb.Append(']').ToString();
    }

    /// <summary>답 꼴: 줄마다 id 하나씩 + 다음 쪽에 넘길 메모</summary>
    /// <param name="count">이번 쪽의 줄 수</param>
    public static JsonObject Schema(int count)
    {
        static JsonObject Text() => new() { ["type"] = "string" };
        static JsonObject Record(string[] names, JsonObject props) =>
            new() { ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray([.. names.Select(n => (JsonNode)n)]), ["properties"] = props };
        var line = Record(["id", "who", "read", "ko", "kind"], new JsonObject
        {
            ["id"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Enumerable.Range(1, count).Select(n => (JsonNode)n.ToString())]) },
            ["who"] = Text(),
            ["read"] = Text(),
            ["ko"] = Text(),
            ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("speech", "sound") },
        });
        var term = Record(["src", "ko", "note"], new JsonObject { ["src"] = Text(), ["ko"] = Text(), ["note"] = Text() });
        var voice = Record(["who", "voice"], new JsonObject { ["who"] = Text(), ["voice"] = Text() });
        var memo = Record(["scene", "terms", "voices"], new JsonObject
        {
            ["scene"] = Text(),
            ["terms"] = new JsonObject { ["type"] = "array", ["maxItems"] = MaxTerms, ["items"] = term },
            ["voices"] = new JsonObject { ["type"] = "array", ["maxItems"] = MaxVoices, ["items"] = voice },
        });
        return Record(["lines", "memo"], new JsonObject
        {
            ["lines"] = new JsonObject { ["type"] = "array", ["minItems"] = count, ["maxItems"] = count, ["items"] = line },
            ["memo"] = memo,
        });
    }

    /// <summary>줄바꿈을 빈칸으로 바꿈 (한 줄로 보냄)</summary>
    private static string OneLine(string text) => text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>원고 픽셀을 보낸 그림의 픽셀로</summary>
    private static int At(int pixel, double scale) => (int)Math.Round(pixel * scale);
}
