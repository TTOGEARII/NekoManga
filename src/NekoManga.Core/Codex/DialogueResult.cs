using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Codex;

/// <summary>대사 턴의 답을 읽은 것</summary>
/// <param name="Lines">번역, 물은 줄 차례대로 (한 줄로 다듬음, 못 받은 칸은 빈 글)</param>
/// <param name="Sound">소리 글씨로 답한 줄</param>
/// <param name="Reads">모델이 그림에서 읽은 원문</param>
/// <param name="Scene">쪽 요약 (없으면 빈 글)</param>
/// <param name="Terms">이 쪽에서 굳히자는 이름·용어</param>
/// <param name="Voices">이 쪽에서 드러난 말씨</param>
internal sealed record DialogueResult(IReadOnlyList<string> Lines, IReadOnlyList<bool> Sound, IReadOnlyList<string> Reads, string Scene,
    IReadOnlyList<DialogueTerm> Terms, IReadOnlyList<DialogueVoice> Voices)
{
    /// <summary>다음 쪽마다 다시 실리는 글의 길이 한도: 쪽 요약, 용어 메모·말씨 (넘으면 자름), 이름·용어 (넘으면 버림)</summary>
    internal const int SceneChars = 200, NoteChars = 80, NameChars = 60;

    /// <summary>답 글을 읽음</summary>
    /// <param name="answer">턴의 마지막 답</param>
    /// <param name="count">물은 줄 수</param>
    /// <returns>못 쓸 답이면 null (JSON이 아님, 줄이 빠지거나 겹침, 모르는 id, 줄이 다 빔)</returns>
    public static DialogueResult? Parse(string answer, int count)
    {
        try { return Read(answer, count); }
        // 꼴이 어긋난 JSON (같은 칸이 두 번 든 것 등)도 못 쓸 답
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return null; }
    }

    private static DialogueResult? Read(string answer, int count)
    {
        if (JsonNode.Parse(answer) is not JsonObject top || top["lines"] is not JsonArray lines || lines.Count != count) return null;

        var ko = new string?[count];
        var sound = new bool[count];
        var reads = new string[count];
        foreach (var item in lines)
        {
            // id는 1부터 줄 수까지 한 번씩만
            if (item is not JsonObject line || !int.TryParse(Str(line["id"]), out int id) || id < 1 || id > count || ko[id - 1] != null) return null;
            ko[id - 1] = OneLine(Str(line["ko"]));
            sound[id - 1] = Str(line["kind"]) == "sound";
            reads[id - 1] = OneLine(Str(line["read"]));
        }
        // 줄이 다 비었으면 답을 안 준 것
        if (ko.All(k => k!.Length == 0)) return null;

        var memo = top["memo"] as JsonObject;
        var terms = new List<DialogueTerm>();
        foreach (var t in memo?["terms"] as JsonArray ?? [])
        {
            if (terms.Count == DialoguePrompt.MaxTerms) break;
            // 꼴이 다르거나 빈 칸이 있거나 이름이라기엔 너무 긴 항목은 버림
            if (t is not JsonObject term) continue;
            string src = OneLine(Str(term["src"])), to = OneLine(Str(term["ko"]));
            if (src.Length is > 0 and <= NameChars && to.Length is > 0 and <= NameChars) terms.Add(new(src, to, Cut(OneLine(Str(term["note"])), NoteChars)));
        }
        var voices = new List<DialogueVoice>();
        foreach (var v in memo?["voices"] as JsonArray ?? [])
        {
            if (voices.Count == DialoguePrompt.MaxVoices) break;
            if (v is not JsonObject said) continue;
            string who = OneLine(Str(said["who"])), voice = OneLine(Str(said["voice"]));
            if (who.Length is > 0 and <= NameChars && voice.Length > 0) voices.Add(new(who, Cut(voice, NoteChars)));
        }
        return new(ko!, sound, reads, Cut(OneLine(Str(memo?["scene"])), SceneChars), terms, voices);
    }

    /// <summary>글인 값만 꺼냄</summary>
    /// <returns>글이 아니면 빈 글</returns>
    private static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>줄바꿈·겹친 빈칸을 빈칸 하나로</summary>
    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>한도를 넘는 글을 자름</summary>
    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;
}
