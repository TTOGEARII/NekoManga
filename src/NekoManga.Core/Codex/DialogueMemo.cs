namespace NekoManga.Core.Codex;

/// <summary>작업 동안 쌓는 대사 문맥: 굳힌 이름·용어, 인물의 말씨, 쪽 요약. 작업이 끝나면 버림</summary>
internal sealed class DialogueMemo
{
    /// <summary>쌓아 두는 용어 수, 요청 하나에 넣는 용어 수</summary>
    internal const int MaxTerms = 200, SentTerms = 60;
    /// <summary>요청 하나에 넣는 말씨 수, 쪽 요약 수</summary>
    internal const int SentVoices = 12, SentScenes = 4;

    private readonly List<DialogueTerm> _terms = [];
    private readonly List<DialogueVoice> _voices = [];
    private readonly List<string> _scenes = [];
    /// <summary>마지막에 받은 쪽의 원문 (같은 쪽을 다시 물었는지 봄)과 그 쪽이 요약을 남겼는지</summary>
    private string? _lastPage;
    private bool _lastHadScene;

    /// <summary>인물의 말씨 (오래된 것부터)</summary>
    public IReadOnlyList<DialogueVoice> Voices => _voices;

    /// <summary>앞 쪽 요약 (오래된 것부터)</summary>
    public IReadOnlyList<string> Scenes => _scenes;

    /// <summary>요청에 넣을 용어를 고름: 이번 쪽 원문에 나온 것이 먼저, 나머지는 쌓인 차례</summary>
    /// <param name="texts">이번 쪽의 원문</param>
    public IReadOnlyList<DialogueTerm> TermsFor(IReadOnlyList<string> texts) =>
        [.. _terms.Where(t => Seen(t.Src, texts)).Concat(_terms.Where(t => !Seen(t.Src, texts))).Take(SentTerms)];

    /// <summary>답의 메모를 쌓음</summary>
    /// <param name="r">읽은 답</param>
    /// <param name="texts">그 쪽의 원문</param>
    /// <param name="userGlossary">사용자 용어집 (그 원문은 안 쌓음)</param>
    public void Take(DialogueResult r, IReadOnlyList<string> texts, IReadOnlyList<(string Source, string Target)> userGlossary)
    {
        foreach (var t in r.Terms)
        {
            // 이 쪽 글에 없는 낱말·사용자가 정한 원문·이미 굳힌 원문은 안 쌓음
            if (!Seen(t.Src, texts) && !Seen(t.Src, r.Reads)) continue;
            if (userGlossary.Any(g => g.Source == t.Src) || _terms.Any(k => k.Src == t.Src)) continue;
            _terms.Add(t);
            if (_terms.Count > MaxTerms) _terms.RemoveAt(0);
        }
        foreach (var v in r.Voices)
        {
            // 같은 인물은 새 말씨로 바꿔 끝에 둠
            _voices.RemoveAll(k => k.Who == v.Who);
            _voices.Add(v);
            if (_voices.Count > SentVoices) _voices.RemoveAt(0);
        }
        string page = string.Join('\n', texts);
        bool again = page == _lastPage;
        if (r.Scene.Length > 0)
        {
            // 같은 쪽을 다시 물은 답이면 앞의 요약을 갈아 끼움
            if (again && _lastHadScene) _scenes[^1] = r.Scene;
            else
            {
                _scenes.Add(r.Scene);
                if (_scenes.Count > SentScenes) _scenes.RemoveAt(0);
            }
        }
        _lastHadScene = r.Scene.Length > 0 || (again && _lastHadScene);
        _lastPage = page;
    }

    /// <summary>낱말이 글들 가운데 어디에든 나오는지</summary>
    private static bool Seen(string word, IReadOnlyList<string> texts) => texts.Any(t => t.Contains(word, StringComparison.Ordinal));
}
