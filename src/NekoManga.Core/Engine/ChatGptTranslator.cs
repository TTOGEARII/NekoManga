using NekoManga.Core.Codex;

namespace NekoManga.Core.Engine;

/// <summary>대사를 쪽 그림과 함께 ChatGPT(Codex 세션)로 번역하는 번역기. 못 받은 쪽은 감싼 번역기(설정에서 고른 것)에 넘김</summary>
/// <remarks>블록 상자가 붙은 대사 요청만 다룸 (효과음·늦게 넣는 블록은 늘 감싼 번역기로).
/// 사용 한도·만료·잇단 실패면 이 번역기의 수명(= 작업) 동안 더 안 묻고, 거절·못 쓸 답은 그 쪽만 넘김.
/// 답의 줄 안에 적힌 거절(빈 줄도)은 그 줄만 감싼 번역기의 것으로 메움.
/// 줄 검사와 다시 묻기는 부르는 쪽이 함 (<see cref="EmbeddedTranslator.TranslateCheckedAsync"/>)</remarks>
public sealed class ChatGptTranslator : ITranslator, ITranslationReport, IAsyncDisposable
{
    /// <summary>대사 턴의 추론 강도 (재서 맞춘 값 — 설정의 강도는 효과음·제목 것)</summary>
    internal const string Effort = "low";
    /// <summary>잇단 실패(거절 아님)가 이만큼이면 작업에서 끔</summary>
    internal const int FailuresToStop = 2;
    /// <summary>소리 글씨로 답한 줄 앞에 붙이는 표시 (부르는 쪽이 뗌)</summary>
    private const string SfxTag = "<SFX> ";

    /// <summary>이 작업에서 ChatGPT에 더 안 묻는 까닭</summary>
    private enum Stop { Language, Mask, NoSession, UsageLimit, AuthExpired, Failures }

    /// <summary>ChatGPT가 답한 줄들. 부르는 쪽이 이 요청을 누가 답했는지 가름 (감싼 번역기의 답·두 번역기의 줄이 섞인 답은 보통 목록으로 돌려줌)</summary>
    internal sealed class ByChatGpt(IEnumerable<string> lines) : List<string>(lines);

    private readonly AppSettings _s;
    private readonly ITranslator _inner;
    private readonly Func<AppSettings, CancellationToken, Task<IDialogueCodex>> _start;
    private readonly DialogueMemo _memo = new();
    private readonly SemaphoreSlim _one = new(1, 1);
    private IDialogueCodex? _session;
    private Stop? _stop;
    /// <summary>멈춘 까닭에 붙일 글 (서비스가 준 실패 글 등 — 보여 줄 때 지음), 없으면 null</summary>
    private Func<string>? _stopDetail;
    /// <summary>처음부터 안 묻는 까닭(보내기 전 가리기)을 아직 안 알렸는지 (첫 대사 쪽에서 알림)</summary>
    private bool _maskUntold;
    private volatile bool _closed;
    /// <summary>쪽 수: ChatGPT가 다 옮김 · ChatGPT가 일부 줄을 거절해 섞임 · 감싼 번역기가 다 옮김</summary>
    private int _chatPages, _mixedPages, _innerPages;
    private int _failures;
    /// <summary>마지막에 센 쪽의 원문 (같은 쪽을 다시 물으면 두 번 안 셈)</summary>
    private string? _lastPage;
    private Action<string>? _notify;

    private ChatGptTranslator(AppSettings s, ITranslator inner, Func<AppSettings, CancellationToken, Task<IDialogueCodex>> start)
    {
        (_s, _inner, _start) = (s, inner, start);
        // 가리지 않은 쪽 그림이 나가면 안 됨: 처음부터 안 물음
        if (s.SfxSendMask) (_stop, _maskUntold) = (Stop.Mask, true);
        DumpPath = Environment.GetEnvironmentVariable("NEKO_TRANSLATE_DBG") is { Length: > 0 } dump ? dump : null;
    }

    /// <summary>턴 하나를 기다리는 한도 (시험이 줄임)</summary>
    internal TimeSpan TurnLimit { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>보낸 글과 받은 답을 적을 파일 (지시문을 고칠 때 확인용), 없으면 null</summary>
    internal string? DumpPath { get; set; }

    /// <summary>보내기 전 가리기 때문에 안 쓸 때의 알림 (설정 칸 이름을 그대로 부름)</summary>
    internal static string MaskNotice => Loc.T("'보내기 전 가리기'가 켜져 있어 대사는 ChatGPT로 보내지 않고 고른 번역기로 번역한다냥.");

    /// <summary>설정에서 켰으면 감싼 번역기를, 아니면 받은 번역기 그대로 돌려줌</summary>
    /// <param name="inner">설정에서 고른 번역기</param>
    /// <param name="start">세션을 여는 자리 (시험의 이음새), 없으면 진짜 세션</param>
    public static ITranslator For(AppSettings s, ITranslator inner, Func<AppSettings, CancellationToken, Task<IDialogueCodex>>? start = null) =>
        s.TranslateDialogueChatGpt ? new ChatGptTranslator(s, inner, start ?? StartSessionAsync) : inner;

    /// <summary>진짜 세션을 엶. Codex가 없으면 받지 않고 던짐 (세션 시작은 없으면 몰래 받음)</summary>
    /// <exception cref="CodexException">설치 안 됨·로그인 없음·띄우기 실패</exception>
    internal static async Task<IDialogueCodex> StartSessionAsync(AppSettings s, CancellationToken ct)
    {
        if (CodexCli.FindExe(s.RuntimeRoot) == null) throw new CodexException(Loc.T("Codex 실행 파일이 아직 없다냥"));
        return await SfxCodexSession.StartAsync(s, ct);
    }

    public bool AnswersVary => true;

    /// <summary>감싼 번역기</summary>
    public ITranslator Inner => _inner;

    /// <summary>이 작업에서 아직 ChatGPT에 묻는지. 아니면 쪽 그림을 지어 줄 까닭이 없음</summary>
    public bool Asking => _stop == null && !_closed;

    /// <summary>알릴 곳 (진행 줄). 감싼 돌려쓰기에도 같이 걺</summary>
    public Action<string>? Notify
    {
        get => _notify;
        set
        {
            _notify = value;
            if (_inner is RotatingTranslator rotating) rotating.Notify = value;
        }
    }

    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct) =>
        _inner.TranslateAsync(texts, sourceLang, targetLang, ct);

    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
    {
        // 블록 상자가 붙은 대사 요청만 다룸 (효과음·늦게 넣는 블록은 늘 감싼 번역기로)
        if (options.Sfx || options.Boxes == null || options.Boxes.Count != texts.Count || texts.Count == 0)
            return await _inner.TranslateAsync(texts, sourceLang, targetLang, options, ct);
        ByChatGpt? lines;
        await _one.WaitAsync(ct);
        try
        {
            // 처음부터 안 묻는 작업이면 첫 대사 쪽에서 까닭을 알림
            if (_maskUntold)
            {
                _maskUntold = false;
                _notify?.Invoke(MaskNotice);
            }
            // 쪽 그림 없이 온 쪽(더 안 묻는 작업·원고를 못 쓴 쪽)은 안 물음
            lines = options.Scan == null ? null : await AskAsync(texts, sourceLang, targetLang, options, ct);
            Count(texts, lines);
        }
        finally { _one.Release(); }
        // 못 받은 쪽은 감싼 번역기로
        if (lines == null) return await _inner.TranslateAsync(texts, sourceLang, targetLang, options, ct);
        if (!lines.Contains("")) return lines;
        // ChatGPT가 거절한 줄만 감싼 번역기의 것으로 메움 (쪽을 통째로 물어 앞뒤 줄을 보고 옮기게 함)
        var theirs = await _inner.TranslateAsync(texts, sourceLang, targetLang, options, ct);
        // 줄 수가 안 맞으면 섞지 않고 그 답 그대로 (부르는 쪽이 다룸)
        if (theirs.Count != lines.Count) return theirs;
        return lines.Select((line, i) => line.Length > 0 ? line : theirs[i]).ToList();
    }

    /// <summary>쪽 하나를 ChatGPT에 물음</summary>
    /// <returns>번역 (줄 차례대로 — ChatGPT가 거절한 줄은 빈 글), 못 받았으면 null (감싼 번역기로 넘김)</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private async Task<ByChatGpt?> AskAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions o, CancellationToken ct)
    {
        if (!Asking) return null;
        // 재서 맞춘 짝(일본어 → 한국어)만
        if (!LangCode.IsJapanese(sourceLang) || LangCode.Primary(targetLang) != "ko")
            return StopAsking(Stop.Language, null, Loc.T("ChatGPT 대사 번역은 일본어 → 한국어만 된다냥 — 고른 번역기로 번역한다냥."));
        var session = _session;
        if (session == null)
        {
            try { session = await _start(_s, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            // 설치 안 됨·로그인 없음·다른 창이 쥠: 다시 띄워 보지 않음
            catch (Exception ex) { return StopAsking(Stop.NoSession, () => ex.Message, Loc.F($"ChatGPT를 쓸 수 없어 대사는 고른 번역기로 번역한다냥: {ex.Message}")); }
            _session = session;
            // 여는 사이에 닫혔으면 연 것도 닫음 (아무도 안 닫을 세션이 Codex 문을 쥐지 않게)
            if (_closed)
            {
                await CloseSessionAsync();
                return null;
            }
            foreach (var warning in session.StartWarnings) _notify?.Invoke(warning);
        }

        var (width, height) = o.ScanSize;
        double scale = o.PageSize.Width > 0 ? (double)width / o.PageSize.Width : 1.0;
        var turn = new DialogueTurn(DialoguePrompt.SystemText(o.Guide), o.Scan!, DialoguePrompt.ImageNote(width, height),
            DialoguePrompt.User(Context(o, texts), texts, o.Boxes!, scale), DialoguePrompt.Schema(texts.Count), Effort);
        string answer;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TurnLimit);
        try { answer = await session.AskDialogueAsync(turn, limit.Token); }
        catch (CodexException ex) when (ex.UsageLimit || ex.AuthExpired)
        {
            Dump(turn, ex.Message);
            return StopAsking(ex.UsageLimit ? Stop.UsageLimit : Stop.AuthExpired, null, Loc.F($"ChatGPT를 더 쓸 수 없어 남은 쪽은 고른 번역기로 번역한다냥: {ex.Message}"));
        }
        catch (Exception ex)
        {
            // 멈춤이면 넘기지 않고 던짐 (멈춘 뒤에 다른 오류로 끝난 턴도 — 한도를 넘긴 것만 실패로 셈)
            ct.ThrowIfCancellationRequested();
            Dump(turn, ex.Message);
            // 빈 답·내용 때문에 막힌 턴은 거절로 봄: 그 쪽만 넘기고 실패로 안 셈
            if (ex is CodexException failed && (failed.EmptyAnswer || LlmRefusal.SaysBlocked(failed.Message)))
            {
                _failures = 0;
                return Skip();
            }
            // 시간 초과·턴 실패·끊긴 통로: 잇달아 나면 작업에서 끔 (멈춘 서버를 쪽마다 기다리지 않게)
            bool timedOut = ex is OperationCanceledException;
            if (++_failures >= FailuresToStop)
                return StopAsking(Stop.Failures, () => timedOut ? Loc.T("시간 초과") : ex.Message,
                    Loc.F($"ChatGPT 요청이 잇달아 실패해 남은 쪽은 고른 번역기로 번역한다냥: {(timedOut ? Loc.T("시간 초과") : ex.Message)}"));
            return Skip();
        }
        Dump(turn, answer);
        _failures = 0;
        var read = DialogueResult.Parse(answer, texts.Count);
        // 거절·못 쓸 답은 그 쪽만 넘김
        if (read == null) return Skip();
        // 답 꼴은 지키면서 줄 안에 거절을 적거나 비운 줄: 그 글을 말풍선에 넣지 않음
        var declined = read.Lines.Select((line, i) => LlmRefusal.Declines(texts[i], line)).ToArray();
        int refused = declined.Count(d => d);
        if (refused == texts.Count) return Skip();
        if (refused > 0) _notify?.Invoke(Loc.F($"ChatGPT가 이 쪽의 {refused}줄을 번역하지 않아 그 줄은 고른 번역기로 번역한다냥."));
        // 앞 쪽 문맥을 끈 설정이면 쌓지 않음 (다음 쪽에 아무것도 안 넘김)
        if (_s.TranslateCarryContext) _memo.Take(read, texts, o.Glossary);
        return new ByChatGpt(read.Lines.Select((line, i) => declined[i] ? "" : o.MarkSfx && read.Sound[i] ? SfxTag + line : line));
    }

    /// <summary>요청에 넣을 문맥: 사용자의 것이 앞, 작업 동안 쌓인 것이 뒤</summary>
    private DialogueContext Context(TranslateOptions o, IReadOnlyList<string> texts)
    {
        var glossary = o.Glossary.Select(g => new DialogueTerm(g.Source, g.Target, "")).Concat(_memo.TermsFor(texts)).ToList();
        var mine = o.Guide.Characters.Take(TranslateGuide.MaxCharacters).Select(c => new DialogueVoice(c.Name, c.Voice)).ToList();
        // 사용자가 적은 인물은 작업이 알아낸 말씨로 덮지 않음
        var voices = mine.Concat(_memo.Voices.Where(v => mine.All(m => m.Who != v.Who))).ToList();
        return new(o.Guide.Notes, glossary, voices, [.. _memo.Scenes], o.Context);
    }

    /// <summary>이 작업에서 더 안 묻게 하고 알림</summary>
    /// <param name="detail">요약의 까닭에 붙일 글을 짓는 함수 (없으면 null)</param>
    /// <param name="notice">진행 줄에 띄울 글</param>
    /// <returns>늘 null (이 쪽도 감싼 번역기로)</returns>
    private ByChatGpt? StopAsking(Stop stop, Func<string>? detail, string notice)
    {
        (_stop, _stopDetail) = (stop, detail);
        _notify?.Invoke(notice);
        return null;
    }

    /// <summary>이 쪽만 감싼 번역기로 넘긴다고 알림</summary>
    private ByChatGpt? Skip()
    {
        _notify?.Invoke(Loc.T("ChatGPT가 이 쪽의 답을 주지 않아 고른 번역기로 번역한다냥."));
        return null;
    }

    /// <summary>쪽을 누가 옮겼는지 셈 (같은 쪽을 다시 물은 부름은 안 셈)</summary>
    /// <param name="lines">ChatGPT의 답 (거절한 줄은 빈 글), 못 받았으면 null</param>
    private void Count(IReadOnlyList<string> texts, ByChatGpt? lines)
    {
        string page = string.Join('\n', texts);
        if (page == _lastPage) return;
        _lastPage = page;
        if (lines == null) _innerPages++;
        else if (lines.Contains("")) _mixedPages++;
        else _chatPages++;
    }

    /// <summary>보낸 글과 받은 답(이나 실패 글)을 파일에 덧붙임</summary>
    private void Dump(DialogueTurn turn, string answer)
    {
        if (DumpPath == null) return;
        try
        {
            File.AppendAllText(DumpPath, $"=== ChatGPT {_s.SfxCodexModel} (dialogue, effort {turn.Effort}, image {turn.PageJpeg.Length} bytes)\n"   // loc:none
                + $"--- system\n{turn.SystemText}\n--- image note\n{turn.ImageNote}\n--- user\n{turn.User}\n--- answer\n{answer}\n\n");   // loc:none
        }
        catch (Exception) { }
    }

    public string? Summary()
    {
        // 섞인 쪽(ChatGPT가 일부 줄을 거절해 그 줄만 고른 번역기가 옮긴 쪽)이 있을 때만 따로 셈
        string? mine = _chatPages + _mixedPages + _innerPages == 0 ? null
            : (_mixedPages == 0
                ? Loc.F($"대사 번역: ChatGPT {_chatPages}쪽 · 고른 번역기 {_innerPages}쪽")
                : Loc.F($"대사 번역: ChatGPT {_chatPages}쪽 · ChatGPT가 일부만 옮긴 쪽 {_mixedPages}쪽 · 고른 번역기 {_innerPages}쪽"))
              + (_stop is { } stop ? $" ({Reason(stop)})" : "");
        string? theirs = (_inner as ITranslationReport)?.Summary();
        return mine == null ? theirs : theirs == null ? mine : mine + " · " + theirs;
    }

    /// <summary>더 안 물은 까닭의 글 (요약에 붙임)</summary>
    private string Reason(Stop stop)
    {
        string reason = stop switch
        {
            Stop.Language => Loc.T("일본어 → 한국어만"),
            Stop.Mask => Loc.T("보내기 전 가리기 켜짐"),
            Stop.UsageLimit => Loc.T("사용 한도"),
            Stop.AuthExpired => Loc.T("로그인 만료"),
            Stop.Failures => Loc.T("요청 실패"),
            _ => Loc.T("ChatGPT를 못 씀"),
        };
        return _stopDetail?.Invoke() is { Length: > 0 } detail ? $"{reason}: {detail}" : reason;
    }

    /// <summary>세션을 닫음 (Codex 문을 놓음). 닫은 뒤에 온 요청은 감싼 번역기로 감</summary>
    public async ValueTask DisposeAsync()
    {
        _closed = true;
        await CloseSessionAsync();
    }

    /// <summary>쥔 세션이 있으면 닫음 (두 번 불러도 한 번만)</summary>
    private async ValueTask CloseSessionAsync()
    {
        var held = Interlocked.Exchange(ref _session, null);
        if (held != null) await held.DisposeAsync();
    }
}
