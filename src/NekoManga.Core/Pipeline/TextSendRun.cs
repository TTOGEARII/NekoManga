using System.Globalization;
using System.Text.RegularExpressions;
using NekoManga.Core.Codex;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>보낼 제목·그림 속 글 하나</summary>
/// <param name="Page">그 쪽</param>
/// <param name="RegionId">글 기록의 후보 id (힌트는 보낼 때 기록의 그 후보에서 읽음)</param>
/// <param name="Kind"><see cref="TextKind"/></param>
/// <param name="Box">보낼 상자 (0~1000, 고친 상자면 그 상자) — 결과 블록의 상자도 이것</param>
/// <param name="RecognizedText">읽은 글, 없으면 null</param>
/// <param name="Auto">작업 끝 자동 걸음이 보냄 (창에서 보냈으면 false)</param>
/// <param name="Redo">끝난 것을 다시 보냄 — 옛 결과를 갈아 끼움</param>
/// <param name="Translation">사용자가 손으로 넣은 번역, 없으면 null — 있으면 번역기를 안 거치고 이 글로 지우고 그림</param>
public sealed record TextSend(SfxPageRef Page, string RegionId, string Kind, SfxBox Box, string? RecognizedText, bool Auto, bool Redo, string? Translation = null);

/// <summary>글 보내기의 선택 (모든 종류에 같이 씀)</summary>
/// <param name="Image">결과를 그림으로 그릴지 (아니면 글꼴 글)</param>
/// <param name="EraseSource">원문을 지울지 — 그림이면 Codex 지우기, 글꼴 글이면 내장 지우기</param>
/// <param name="Masks">보내기 전 가리기에서 확인한 쪽들 (원고 경로 → 가림), 가리기를 안 쓰면 null</param>
/// <param name="PlaceUnfitted">글자 자리가 있는 제목의 Codex 지우기가 원본과 안 맞아도 가장 덜 틀린 틀로 넣을 자리 전체를 바꿀지 (글자 둘레에 이음새가 보일 수 있고 그 틀의 둘레 표본이 모자라거나 둘레 오차가 한도를 넘으면 안 넣음 — 실제 실행은 <see cref="From"/>으로 설정을 따름)</param>
/// <param name="ReadBack">그린 그림을 다시 읽혀 글자 수가 번역과 다르면 다시 그릴지 (실제 실행은 <see cref="From"/>으로 설정을 따름)</param>
public sealed record TextRunOptions(bool Image, bool EraseSource, IReadOnlyDictionary<string, SfxApprovedMask>? Masks = null, bool PlaceUnfitted = false, bool ReadBack = true)
{
    /// <summary>입력: 설정·결과 형태·원문 지우기·확인한 가림 / 반환: 실제 실행의 선택 — 맞지 않아도 넣기·그린 글자 수 확인은 설정의 것</summary>
    public static TextRunOptions From(AppSettings s, bool image, bool eraseSource, IReadOnlyDictionary<string, SfxApprovedMask>? masks) =>
        new(image, eraseSource, masks, s.TitlePlaceUnfitted, s.TitleReadback);
}

/// <summary>글 보내기의 결과</summary>
/// <param name="Done">결과를 넣은 수</param>
/// <param name="Refused">거절·실패를 기록에 남긴 수 (다음 작업이 자동으로 안 보냄)</param>
/// <param name="Failed">결과도 거절 기록도 없이 끝난 수 (시간 초과·건너뜀·저장 실패 등 — 멈춰서 손대지 않은 것은 안 셈)</param>
/// <param name="Stopped">끝까지 못 가고 멈췄는지 (사용자 멈춤·로그인·한도·준비 실패·답이 잇달아 안 옴)</param>
/// <param name="Error">멈춘 까닭, 사용자 멈춤이거나 안 멈췄으면 null</param>
/// <param name="Warnings">경고 (앞 500줄)</param>
public sealed record TextRunOutcome(int Done, int Refused, int Failed, bool Stopped, string? Error, IReadOnlyList<string> Warnings);

/// <summary>그린 글자 다시 읽기 한 번의 결과 (진단)</summary>
/// <param name="Sent">읽힌 그림 (회색에 얹은 PNG)</param>
/// <param name="Answer">받은 답 그대로</param>
/// <param name="Read">답에서 읽은 글, 답을 못 썼으면 null</param>
/// <param name="Matches">번역과 글자 수가 같은지 (<see cref="Codex.TextReadback.Matches"/>)</param>
public sealed record TextReadProbe(byte[] Sent, string Answer, string? Read, bool Matches);

/// <summary>제목·그림 속 글 보내기 — 번역(번역기 하나) → 지우기·그림(그림 도구 하나) → 대상마다 모든 걸음이 됐을 때만 기록·파일·결과물에 넣음 (작업 끝 자동 걸음·창이 같이 씀)</summary>
/// <remarks>한 대상의 걸음이 하나라도 안 되면 그 대상은 원문 그대로 둠. 모델 쪽 거절·실패만 기록에 남기고(다음 작업이 자동으로 안 보냄) 로그인·한도·시간 초과·멈춤은 안 남김.
/// Codex 문은 한 번에 서버 하나라 번역기를 놓은 뒤 그림 도구를 엶. 넣기·되돌리기는 <c>TextSendRun.Commit.cs</c></remarks>
public sealed partial class TextSendRun
{
    /// <summary>결과 블록 id의 머리 ("txt-" + 후보 id)</summary>
    internal const string BlockHead = "txt-";
    /// <summary>답 없이 끝난 요청(시간 초과·전송 실패·빈 답)이 잇달아 이만큼이면 남은 것을 안 보냄 (멈춘 서버가 제목마다 TurnTimeout씩 잡지 않게)</summary>
    internal const int PlainFailLimit = 2;
    /// <summary>그린 글자가 번역과 다를 때 다시 그리는 횟수의 상한 (사용자 결정)</summary>
    internal const int Redraws = 2;
    /// <summary>경고가 대상을 가리킬 때 보이는 글의 앞 글자 수</summary>
    private const int LabelChars = 12;
    /// <summary>경고에 보일 읽힌 글의 길이</summary>
    private const int ReadChars = 40;
    /// <summary>그린 글자 다시 읽기의 effort — low는 글자 수를 틀리게 셈</summary>
    private const string ReadEffort = "high";   // loc:none
    /// <summary>그림 하나를 다시 읽히는 횟수의 상한 — 다르게 읽히면 한 번 더 읽혀 하나라도 같으면 받음 (읽는 쪽이 가끔 틀림)</summary>
    private const int Reads = 2;
    /// <summary>보낸 상자를 통째로 글자 자리로 쓸 때의 둘레 여백 바닥 (px) — 작은 상자도 견줄 둘레가 남게</summary>
    private const int WholeBoxMargin = 32;
    /// <summary>글자 자리가 있는 제목을 그 자리로 바짝 잘라 지울지 — 끄면(기본) 2:3·3:2 조각에 글자 자리 밖을 흰색으로 가려 보냄, 가림을 근거에서 빼는 것은 둘 다 같음 (사용자 결정)</summary>
    private const bool TightZone = false;

    /// <summary>번역기를 갈아 끼움 (시험) — 없으면 Codex 세션</summary>
    internal Func<AppSettings, CancellationToken, Task<ISfxPageTranslator>>? TranslatorOverride { get; init; }

    /// <summary>그림 도구를 갈아 끼움 (시험) — 없으면 Codex 그림 세션</summary>
    internal Func<AppSettings, CancellationToken, Task<ISfxImageClient>>? ImageOverride { get; init; }

    /// <summary>내장 지우개를 갈아 끼움 (시험) — 없으면 내장 엔진</summary>
    internal Func<AppSettings, ISfxEraser>? EraserOverride { get; init; }

    /// <summary>글 기록 쓰기를 갈아 끼움 (시험: 기록 쓰기 실패 흉내) — 없으면 그대로 씀</summary>
    internal Action<string, TextSidecar>? WriteOverride { get; init; }

    /// <summary>한 실행의 셈 — 넣은 수·거절·실패·잇단 답 없음·멈춤·경고</summary>
    private sealed class Tally
    {
        internal int Done, Refused, Failed, PlainInRow;
        internal bool Stopped;
        /// <summary>그린 글자 다시 읽기를 이 실행에서 그만뒀는지 (확인이 한 번 안 되면)</summary>
        internal bool ReadbackOff;
        internal string? Error;
        internal readonly List<string> Warnings = [];

        /// <summary>그만둠 — 까닭이 있으면 적음 (사용자 멈춤은 null)</summary>
        internal void Stop(string? error) => (Stopped, Error) = (true, error ?? Error);

        internal TextRunOutcome Outcome() => new(Done, Refused, Failed, Stopped, Error, [.. Warnings.Take(SfxTranslateRun.WarningLimit)]);
    }

    /// <summary>번역을 마친 것 하나</summary>
    /// <param name="Strokes">보낸 가림 획 (가리기를 안 쓰면 null)</param>
    /// <param name="ZoneHints">제목 지우기가 글자 자리를 지을 줄 상자 (0~1000), 안 쓰면 null</param>
    /// <param name="Work">ChatGPT가 일부 줄만 번역했으면 번역된 줄의 상자 (0~1000 — 지우기·그림·숨길 대사를 이 상자로), 아니면 null</param>
    /// <param name="Spare">일부 줄만 번역했을 때 원문으로 남길 줄의 상자 (0~1000 — 지울 자리에서 뺌), 아니면 null</param>
    private sealed record Translated(TextSend Send, TextCodexItem Item, IReadOnlyList<SfxMaskStroke>? Strokes, Zone? ZoneHints, SfxBox? Work = null,
        IReadOnlyList<SfxBox>? Spare = null);

    /// <summary>제목 지우기의 글자 자리</summary>
    /// <param name="Lines">글자 자리를 지을 상자 (0~1000)</param>
    /// <param name="MinMargin">둘레 여백의 바닥 (px)</param>
    /// <param name="Texts">줄 상자마다 읽은 글 (상자 없는 글자 덩어리는 빈 글), 줄 상자가 아니면 (보낸 상자 하나) null</param>
    /// <param name="PageW">원고 폭 (px — 줄 상자를 픽셀로 볼 때)</param>
    /// <param name="PageH">원고 높이 (px)</param>
    /// <param name="Ring">보낸 상자 둘레에 견줄 띠를 열지 (상자 없는 글자 덩어리가 낀 제목·일부 줄만 번역된 제목 — 줄 여백만으로는 둘레가 모자람)</param>
    private sealed record Zone(IReadOnlyList<SfxBox> Lines, int MinMargin, IReadOnlyList<string>? Texts = null, int PageW = 0, int PageH = 0, bool Ring = false);

    /// <summary>한 쪽에서 보낼 것 하나</summary>
    /// <param name="Hints">글자 읽기 힌트 (쪽 픽셀)</param>
    /// <param name="ZoneHints">제목 지우기가 글자 자리를 지을 줄 상자 (0~1000), 안 쓰면 null</param>
    /// <param name="AutoSource">원문 언어를 못 박지 않고 물을지 (원문 언어가 아니라 남은 글)</param>
    /// <param name="Typed">손으로 넣은 번역으로 지은 답 (번역기를 안 거침), 안 넣었으면 null</param>
    private sealed record Target(TextSend Send, IReadOnlyList<TextOcrHint> Hints, Zone? ZoneHints, bool AutoSource, TextCodexItem? Typed);

    /// <summary>고른 제목·그림 속 글을 보냄</summary>
    /// <param name="chapter">화의 모든 쪽 (앞 쪽 문맥)</param>
    /// <param name="sends">보낼 것 (쪽 차례)</param>
    /// <param name="status">상태 줄 글</param>
    /// <returns>결과 (던지지 않음 — 실패·멈춤도 결과로, 넣은 것은 남음)</returns>
    public async Task<TextRunOutcome> RunAsync(AppSettings s, IReadOnlyList<SfxPageRef> chapter, IReadOnlyList<TextSend> sends, TextRunOptions options,
        IProgress<string>? status, CancellationToken ct)
    {
        // 그린 글자 수 확인을 껐으면 이 실행은 처음부터 안 읽힘
        var tally = new Tally { ReadbackOff = !options.ReadBack };
        // 보낼 것이 없으면 세션을 안 띄움
        if (sends.Count == 0) return tally.Outcome();
        try
        {
            // 가리기를 켰는데 확인 없이 온 실행은 아무것도 안 보냄
            if (s.SfxSendMask && options.Masks == null)
            {
                tally.Stop(Loc.T("그림을 보내기 전에 가릴 곳을 먼저 확인해야 한다냥 — 다시 시작해 줘냥."));
                return tally.Outcome();
            }
            // 원본 언어가 자동이면 이 화를 읽었던 언어로 요청함 (식자 정보의 원문으로 가림 — 못 가리면 ChatGPT가 글자를 보고 가림)
            s = SourceLanguage.Pin(s, chapter.Select(p => p.OutPath));
            var (translated, halt) = await TranslateAsync(s, chapter, sends, options, tally, status, ct);
            // 로그인·한도·준비 실패면 그리지 않음
            if (!halt && translated.Count > 0) await FinishAsync(s, sends, translated, options, tally, status, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { tally.Stop(null); }
        catch (Exception ex) { tally.Stop(ex.Message); }   // 뜻밖의 오류도 결과로
        return tally.Outcome();
    }

    /// <summary>쪽마다 보낼 것을 골라 하나씩 번역함 — 번역기에 물을 것이 있을 때만 번역기 하나를 열고 다 쓰면 놓음 (손으로 넣은 번역은 안 물음)</summary>
    /// <returns>번역한 것, 로그인·한도·준비 실패로 그만뒀는지</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private async Task<(List<Translated> Items, bool Halt)> TranslateAsync(AppSettings s, IReadOnlyList<SfxPageRef> chapter, IReadOnlyList<TextSend> sends,
        TextRunOptions options, Tally tally, IProgress<string>? status, CancellationToken ct)
    {
        var done = new List<Translated>();
        ct.ThrowIfCancellationRequested();
        // 쪽마다 보낼 것부터 고름 (가림·기록·끝난 것·끝난 효과음과의 겹침) — 하나도 없으면 번역기를 안 띄움
        var plan = new List<(SfxPageRef Page, List<Target> Targets, IReadOnlyList<SfxMaskStroke>? Strokes, int Skipped)>();
        foreach (var group in sends.GroupBy(x => x.Page))
        {
            var list = group.ToList();
            var chosen = Sendable(group.Key, list, options, tally, out var masked);
            plan.Add((group.Key, chosen, masked, list.Count - chosen.Count));
        }
        if (plan.All(p => p.Targets.Count == 0)) return (done, false);
        // 손으로 넣은 번역뿐이면 번역기를 안 띄움
        ISfxPageTranslator? translator = null;
        if (plan.Any(p => p.Targets.Any(x => x.Typed == null)))
        {
            try { translator = await (TranslatorOverride?.Invoke(s, ct) ?? StartSession(s, ct)); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                tally.Stop(ex.Message);
                return (done, true);
            }
        }
        await using (translator)
        {
            if (translator != null) tally.Warnings.AddRange(translator.StartWarnings);
            var files = chapter.Select(p => p.Source).ToList();
            int tried = 0;
            bool stopped = false;   // 답이 잇달아 안 와 번역기에 더 안 물음
            foreach (var (page, targets, strokes, skipped) in plan)
            {
                ct.ThrowIfCancellationRequested();
                tried += skipped;
                // 가림·기록·겹침으로 하나도 못 보내는 쪽
                if (targets.Count == 0) continue;
                // 번역기에 물을 것이 있는 쪽만 문맥을 지음
                SfxCodexPage? request = null;
                if (!stopped && targets.Any(x => x.Typed == null))
                {
                    int index = files.FindIndex(f => string.Equals(f, page.Source, StringComparison.OrdinalIgnoreCase));
                    if (index < 0) index = page.PageIndex;
                    request = new SfxCodexPage(page.Source, Path.GetFileName(page.Source), index,
                        SfxCodexContext.From(s, files, index, f => SfxTranslateRun.DialogueOf(chapter, f)), strokes);
                }
                for (int k = 0; k < targets.Count; k++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (send, hints, zoneHints, autoSource, typed) = targets[k];
                    tried++;
                    // 손으로 넣은 번역은 번역기를 안 거침 (번역기가 멈춘 뒤에도 받음)
                    if (typed != null)
                    {
                        CodexDump.Text(page.Source, send.RegionId, send.Kind, typed, null);
                        done.Add(new Translated(send, typed, strokes, zoneHints));
                        continue;
                    }
                    // 답이 잇달아 안 오면 남은 것을 번역기에 안 보냄
                    if (!stopped && tally.PlainInRow >= PlainFailLimit)
                    {
                        StopSending(tally);
                        stopped = true;
                    }
                    if (stopped) continue;
                    status?.Report(Loc.F($"제목·글을 번역하는 중이다냥 ({tried}/{sends.Count})"));
                    TextCodexPageResult result;
                    try { result = await translator!.TranslateTextsAsync(request!, [new TextCodexTarget(send.RegionId, send.Kind, send.Box, hints, autoSource)], ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (CodexException ex) when (ex.AuthExpired || ex.UsageLimit)
                    {
                        tally.Stop(ex.Message);
                        return (done, true);
                    }
                    catch (CodexException ex)
                    {
                        Unsent(send, ex.Message, tally);
                        tally.PlainInRow++;
                        continue;
                    }
                    catch (InvalidOperationException ex)
                    {
                        // 원고를 못 읽음 등 쪽 전체가 안 되는 실패 — 이 쪽의 남은 것은 안 보냄
                        foreach (var (rest, _, _, _, _) in targets.Skip(k)) Unsent(rest, ex.Message, tally);
                        tried += targets.Count - k - 1;
                        break;
                    }
                    var item = result.Items.FirstOrDefault(x => x.RegionId == send.RegionId).Item;
                    var miss = result.Misses.FirstOrDefault(m => m.RegionId == send.RegionId);
                    if (item != null)
                    {
                        CodexDump.Text(page.Source, send.RegionId, send.Kind, item, null);
                        tally.PlainInRow = 0;
                        // ChatGPT가 번역하지 않은 줄은 지우지도 덮지도 않음 — 번역된 줄만 떼어 낼 수 없으면 원문 그대로 (사용자 결정)
                        var (zone, work, spare, blocked) = Partial(item, zoneHints);
                        if (blocked) Refuse(send, Loc.T("ChatGPT가 제목의 일부만 번역했는데 그 줄만 떼어 넣을 수 없었다냥"), tally, null, item.Source);
                        else done.Add(new Translated(send, item, strokes, zone, work, spare));
                    }
                    // 글 없음·쓸 수 없는 답은 거절로 남김 (답은 온 것)
                    else if (miss is { Refused: true })
                    {
                        CodexDump.Text(page.Source, send.RegionId, send.Kind, null, miss.Reason);
                        Refuse(send, miss.Reason, tally);
                        tally.PlainInRow = 0;
                    }
                    // 시간 초과·전송 실패·빈 답은 안 남김
                    else
                    {
                        Unsent(send, miss?.Reason ?? Loc.T("Codex가 빈 답을 돌려줬다냥."), tally);
                        tally.PlainInRow++;
                    }
                }
            }
        }
        return (done, false);
    }

    /// <summary>한 쪽에서 보낼 것을 고름 — 가림 확인·기록·식자 정보·끝난 것·끝난 결과나 같이 보낸 것과의 겹침을 보고, 못 보낼 것은 경고하고 뺌 (늘 못 지울 상자만 거절로 남김)</summary>
    /// <param name="strokes">보낼 가림 획 (가리기를 안 쓰면 null)</param>
    /// <returns>보낼 것</returns>
    private List<Target> Sendable(SfxPageRef page, List<TextSend> sends, TextRunOptions options, Tally tally,
        out IReadOnlyList<SfxMaskStroke>? strokes)
    {
        strokes = null;
        string name = Path.GetFileName(page.Source);
        try
        {
            // 가리기를 쓰면 이 쪽의 확인을 봄 — 확인 안 했거나 그 뒤 원고가 바뀐 쪽은 건너뜀
            if (options.Masks != null)
            {
                if (!options.Masks.TryGetValue(page.Source, out var approved))
                    return Skip(sends, Loc.F($"{name}: 가릴 곳을 확인하지 않은 쪽이라 제목·글을 보내지 않았다냥."), tally);
                if (!string.Equals(SfxMaskStore.Fingerprint(page.Source), approved.Fingerprint, StringComparison.OrdinalIgnoreCase))
                    return Skip(sends, Loc.F($"{name}: 가릴 곳을 확인한 뒤에 원고 그림이 바뀌어 제목·글을 보내지 않았다냥."), tally);
                strokes = approved.Strokes;
            }
            var record = TextSidecar.Load(page.OutPath, page.Source);
            if (record == null) return Skip(sends, Loc.F($"{name}: 제목·글 기록을 찾지 못했다냥."), tally);
            // 식자 정보를 치워 둔 쪽은 넣을 때 거절되니 보내지 않음 (EnsureForLayers와 같은 조건)
            if (PipelineRunner.LoadLetterRecordWaitingOutLock(page.OutPath) == null && File.Exists(LetterSidecar.AsidePathFor(page.OutPath)) && LetterSidecar.AsideCarries(page.OutPath))
                return Skip(sends, Loc.F($"{name}: 제목·글을 보내지 못했다냥: {LetterSidecar.AsideRefusal}"), tally);
            var size = SizeOf(page);
            List<SfxBlock>? finished = null;
            List<SfxBox>? edited = null;
            var list = new List<Target>();
            foreach (var send in sends)
            {
                // 경고가 가리킬 글 — 옮긴 찾은 상자는 보낸 것에 읽은 글이 없어 기록의 후보 글로 (손 상자만 손으로 그린 상자)
                var region = record.Regions.Concat(record.ManualRegions).FirstOrDefault(g => g.Id == send.RegionId);
                string? found = region?.RecognizedText;
                // 끝난 것은 다시 보내기로만
                if (!send.Redo && record.ResolvedRegions.Any(d => d.RegionId == send.RegionId))
                {
                    tally.Warnings.Add(Loc.F($"{name}: {Label(send, found)} — 이미 끝나 다시 보내지 않았다냥."));
                    tally.Failed++;
                    continue;
                }
                // 자동은 번역 뒤에 고치거나 넣은 대사와 겹치면 안 보냄 — 거절로 안 남겨 창 후보로 둠 (번역 때 고르기와 같은 규칙)
                if (send.Auto && (edited ??= EditedDialogue(page)).Any(b => SfxPending.Hides(send.Box, b)))
                {
                    tally.Warnings.Add(Loc.F($"{name}: {Label(send, found)} — 고치거나 넣은 대사와 겹쳐 자동으로 넣지 않았다냥 — 🔊 창에서 보낼 수 있다냥"));
                    tally.Failed++;
                    continue;
                }
                // 끝난 효과음 결과와 겹치면 안 보냄 (두 그림이 포개지지 않게) — 자동도 거절로 안 남겨 창 후보로 둠
                if (Spots(finished ??= FinishedSfx(page), send.Auto, false).Any(b => SfxPending.Hides(send.Box, b)))
                {
                    tally.Warnings.Add(Loc.F($"{name}: {Label(send, found)} — 끝난 효과음과 겹쳐 보내지 않았다냥."));
                    tally.Failed++;
                    continue;
                }
                // 다른 후보의 끝난 글 결과와 겹쳐도 안 보냄
                if (Spots(FinishedText(record, send.RegionId), send.Auto, true).Any(b => SfxPending.Hides(send.Box, b)))
                {
                    tally.Warnings.Add(Loc.F($"{name}: {Label(send, found)} — 끝난 제목·글과 겹쳐 보내지 않았다냥."));
                    tally.Failed++;
                    continue;
                }
                // 같이 보낸 것 가운데 앞서 받은 것과 겹쳐도 안 보냄
                if (!send.Auto && list.Any(x => SfxPending.Hides(send.Box, x.Send.Box)))
                {
                    tally.Warnings.Add(Loc.F($"{name}: {Label(send, found)} — 같이 고른 다른 제목·글과 겹쳐 보내지 않았다냥."));
                    tally.Failed++;
                    continue;
                }
                var zoneHints = ZoneHints(record, send, size);
                // 그림 + Codex 지우기에서 늘 못 지울 상자는 번역을 묻기 전에 거절로 남김
                if (options.Image && options.EraseSource && EraseSkip(send, strokes, zoneHints, sends) is { } skip)
                {
                    Refuse(send, skip.Message, tally, Why(skip, false), found);
                    continue;
                }
                // 원문 언어가 아니라 남은 글은 언어를 못 박지 않고 물음
                list.Add(new Target(send, Hints(record, send.RegionId, size), zoneHints, region?.Origin == Engine.ArtBlock.NotSource, TypedItem(send, size)));
            }
            return list;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // 기록이 쥐였거나 깨짐·원고를 못 읽음 — 기록을 덮지 않고 이 쪽은 건너뜀
            strokes = null;
            return Skip(sends, Loc.F($"{name}: 제목·글을 보내지 못했다냥: {ex.Message}"), tally);
        }
    }

    /// <summary>입력: 보낼 것·쪽 크기 / 반환: 손으로 넣은 번역으로 지은 답 — 원문은 비우고 방향은 보낸 상자의 모양(쪽 픽셀로 세로가 더 길면 세로쓰기), 번역을 안 넣었으면 null</summary>
    private static TextCodexItem? TypedItem(TextSend send, (int W, int H) size)
    {
        if (TextUserTranslation.Clean(send.Translation) is not { } text) return null;
        bool vertical = send.Box.H * size.H > send.Box.W * size.W;
        return new TextCodexItem("", text, vertical ? "vertical" : "horizontal", null, new SfxBox(0, 0, 1000, 1000), null, "ordinary");   // loc:none
    }

    /// <summary>한 쪽을 통째로 건너뜀 — 경고 한 줄, 모두 실패로 셈</summary>
    /// <returns>빈 목록</returns>
    private static List<Target> Skip(List<TextSend> sends, string warning, Tally tally)
    {
        tally.Warnings.Add(warning);
        tally.Failed += sends.Count;
        return [];
    }

    /// <summary>이 쪽에 얹히는 끝난 효과음 결과 블록 — 기록이 없거나 꺼졌거나 깨졌으면 빈 목록</summary>
    /// <exception cref="IOException">기록이 끝내 쥐여 있음</exception>
    private static List<SfxBlock> FinishedSfx(SfxPageRef page)
    {
        SfxSidecar? sfx;
        try { sfx = SfxSidecar.Load(page.OutPath, page.Source); }
        catch (InvalidDataException) { return []; }   // 깨진 기록은 그리는 길에서도 없는 셈
        return sfx == null || sfx.Off ? [] : [.. sfx.Blocks];
    }

    /// <summary>입력: 쪽 / 반환: 지금 식자 정보에서 고치거나 넣은 보이는 대사의 상자 (0~1000 — 효과음 블록·숨긴 것은 뺌, 고침은 번역 때 고르기와 같은 기준), 식자 정보가 없거나 못 읽으면 빈 목록</summary>
    private static List<SfxBox> EditedDialogue(SfxPageRef page) =>
        SfxPending.LetterOf(page.OutPath, page.Source) is { } letter
            ? [.. letter.Blocks.Where(b => !b.Sfx && !b.Hidden && (b.IsEdited() || b.Added || b.ManualRect)).Select(b => DialogueBox(b, letter))]
            : [];

    /// <summary>입력: 글 기록·보낼 후보 id / 반환: 다른 후보의 끝난 글 결과 블록</summary>
    private static IEnumerable<SfxBlock> FinishedText(TextSidecar record, string regionId) => record.Blocks.Where(b => b.RegionId != regionId);

    /// <summary>끝난 결과 블록에서 겹침을 볼 상자 — 창은 그릴 상자와 넓힌 캔버스의 원문 상자, 자동은 번역 때 고르기(<see cref="TitleSend.Choose"/>)와 같은 상자 (효과음은 그릴 상자, 글은 원문 상자)</summary>
    /// <param name="auto">자동 보내기인지</param>
    /// <param name="text">글 결과인지 (아니면 효과음 결과)</param>
    private static IEnumerable<SfxBox> Spots(IEnumerable<SfxBlock> blocks, bool auto, bool text) =>
        blocks.SelectMany(b => auto ? new[] { text ? b.SourceBox ?? b.Box : b.Box } : b.SourceBox is { } source ? new[] { b.Box, source } : [b.Box]);

    /// <summary>그림 + Codex 지우기에서 보내기 전에 정해지는 못 지움 (길쭉함·지울 자리 없음) — 지우기 걸음과 같은 바탕·가림·곁 상자로 봄</summary>
    /// <param name="strokes">보낼 가림 획, 가리기를 안 쓰면 null</param>
    /// <param name="zoneHints">제목 지우기가 글자 자리를 지을 줄 상자 (0~1000), 안 쓰면 null</param>
    /// <param name="sends">같이 보내는 것 (지우기가 비켜 둘 곁 상자)</param>
    /// <returns>못 지우는 까닭 (건너뜀 오류), 지울 만하거나 미리 못 보면 null</returns>
    private static SfxDrawException? EraseSkip(TextSend send, IReadOnlyList<SfxMaskStroke>? strokes, Zone? zoneHints, IReadOnlyList<TextSend> sends)
    {
        try
        {
            using var baseBgr = ReadBase(send.Page);
            using var censor = SfxCodexEraseStage.CensorOf(send.Page.OutPath, baseBgr.Width, baseBgr.Height);
            using var mask = strokes is { Count: > 0 } ? SendMask(strokes, SourceSize(send.Page.Source), baseBgr.Size()) : null;
            using var zoned = ZoneMask(zoneHints, send.Box, mask, baseBgr.Size(), out var zone);
            return SfxCodexEraseStage.SkipBeforeSending(send.Box, censor, zoned ?? mask, KeepBoxes(send, sends), baseBgr.Width, baseBgr.Height, nativeShape: send.Kind == TextKind.Title,
                zone: zone, tight: TightZone);
        }
        catch (Exception)
        {
            // 미리 못 보면(바탕·원고·기록을 못 읽음 등) 지우기 걸음이 판정함
            return null;
        }
    }

    /// <summary>원고 그림의 크기 (가림 획의 좌표계 — 보내는 그림과 같음)</summary>
    /// <exception cref="InvalidDataException">원고를 못 읽음</exception>
    private static Size SourceSize(string source)
    {
        using var sheet = ImgIo.Read(source, ImreadModes.Color);
        if (sheet.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(source)}"));
        return sheet.Size();
    }

    /// <summary>입력: 글 기록·후보 id·쪽 크기 / 반환: 그 후보의 묶음 조각(Hints)을 쪽 픽셀로 바꾼 글자 읽기 힌트 (손 상자·힌트 없는 후보는 빈 목록)</summary>
    private static IReadOnlyList<TextOcrHint> Hints(TextSidecar record, string regionId, (int W, int H) size)
    {
        var region = record.Regions.Concat(record.ManualRegions).FirstOrDefault(g => g.Id == regionId);
        if (region?.Hints is not { } hints) return [];
        return [.. hints.Select(h => h.Box.ToPixels(size.W, size.H) is { } r ? new TextOcrHint(r, h.Text) : null).OfType<TextOcrHint>()];
    }

    /// <summary>원고의 픽셀 크기 (식자 정보에 적힌 값, 없으면 그림을 읽음)</summary>
    /// <exception cref="InvalidDataException">원고를 못 읽음</exception>
    private static (int W, int H) SizeOf(SfxPageRef page)
    {
        if (SfxPending.LetterOf(page.OutPath, page.Source) is { SrcW: > 0, SrcH: > 0 } sc) return (sc.SrcW, sc.SrcH);
        using var img = ImgIo.Read(page.Source);
        if (img.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(page.Source)}"));
        return (img.Width, img.Height);
    }

    /// <summary>번역한 것마다 지우고 그린 뒤 다 됐으면 넣음 — 그림 도구(그림일 때)나 내장 지우개(글꼴 글을 지울 때)를 하나만 열고 다 쓰면 놓음</summary>
    /// <param name="sends">이번에 보낸 모든 것 (지우기가 건드리지 않을 곁 상자)</param>
    /// <exception cref="OperationCanceledException">멈춤 (넣은 것은 남음)</exception>
    private async Task FinishAsync(AppSettings s, IReadOnlyList<TextSend> sends, List<Translated> items, TextRunOptions options, Tally tally,
        IProgress<string>? status, CancellationToken ct)
    {
        ISfxImageClient? client = null;
        ISfxEraser? eraser = null;
        tally.PlainInRow = 0;   // 새 서버
        try
        {
            if (options.Image)
            {
                try { client = await (ImageOverride?.Invoke(s, ct) ?? StartImages(s, ct)); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // 그릴 수 없으면 번역한 것도 넣지 않음 (다 되거나 하나도 안 됨)
                    tally.Failed += items.Count;
                    tally.Stop(ex.Message);
                    return;
                }
            }
            else if (options.EraseSource)
            {
                try { eraser = EraserOverride?.Invoke(s) ?? new SfxOnnxEraser(s); }
                catch (Exception ex)
                {
                    tally.Warnings.Add(Loc.F($"제목·글 원문 지우기를 준비하지 못했다냥: {ex.Message}"));
                    tally.Failed += items.Count;
                    return;
                }
            }
            for (int i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                // 그림 도구의 답이 잇달아 안 오면 남은 것을 안 그림
                if (tally.PlainInRow >= PlainFailLimit)
                {
                    StopSending(tally);
                    return;
                }
                if (client != null || eraser != null) status?.Report(Loc.F($"제목·글을 그리는 중이다냥 ({i + 1}/{items.Count})"));
                // 로그인·한도면 남은 것도 같으니 그만둠
                int at = i + 1;
                if (!await OneAsync(s, sends, items[i], options, client, eraser, tally, n => status?.Report(Loc.F($"글자가 달라 다시 그리는 중이다냥 ({at}/{items.Count} · {n}번째)")), ct)) return;
            }
        }
        finally
        {
            if (client != null) await client.DisposeAsync();
            eraser?.Dispose();
        }
    }

    /// <summary>번역한 것 하나를 지우고 그린 뒤 다 됐으면 넣음 — 걸음이 하나라도 안 되면 원문 그대로 (모델 쪽 거절·실패만 기록에 남김)</summary>
    /// <returns>계속해도 되는지 (로그인 만료·사용 한도면 false)</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private async Task<bool> OneAsync(AppSettings s, IReadOnlyList<TextSend> sends, Translated it, TextRunOptions options, ISfxImageClient? client, ISfxEraser? eraser,
        Tally tally, Action<int>? redrawing, CancellationToken ct)
    {
        var (send, item, strokes, zoneHints, work, spare) = it;
        // 일부 줄만 번역된 제목은 번역된 줄의 상자로 지우고 그림 (기록의 보낸 상자는 그대로)
        var at = work == null ? send : send with { Box = work };
        SfxImageRun.Drawn? drawn = null;
        ErasedPiece? piece = null;
        Size baseSize = default;
        bool drawing = false;   // 그림 걸음에 들어섰는지 (실패의 경고 글을 가름)
        try
        {
            bool excluded = false;
            // 그림·Codex 지우기는 가린 원고로
            using var sheet = client != null ? Masked(send.Page.Source, strokes, at.Box, out excluded) : null;
            // 지우기를 먼저 함 — 못 지우면 나누기·그림 요청을 안 씀 (두 걸음은 서로의 결과를 안 씀)
            if (options.EraseSource) (piece, baseSize) = await EraseAsync(at, item, strokes, zoneHints, sheet, client, eraser, sends, options.PlaceUnfitted, ct, spare);
            try
            {
                if (sheet != null)
                {
                    drawing = true;
                    drawn = await DrawAsync(s, client!, sheet, at, item, excluded, tally, redrawing, ct);
                }
            }
            catch
            {
                // 그림이 안 되면 지운 조각은 버림 (어느 예외든)
                piece?.Dispose();
                piece = null;
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CodexException ex) when (ex.AuthExpired || ex.UsageLimit)
        {
            tally.Stop(ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is SfxImageRefusedException or SfxDrawException)
        {
            // 그림 도구의 거절·쓸 수 없는 그림·못 지움은 거절로 남김 (답은 온 것) — 경고에는 글 길의 까닭과 다음 할 일
            Refuse(send, ex.Message, tally, Why(ex, !options.PlaceUnfitted && zoneHints != null, drawing), item.Source);
            tally.PlainInRow = 0;
            return true;
        }
        catch (CodexException ex)
        {
            // 시간 초과·전송 실패는 안 남김
            Unsent(send, ex.Message, tally, item.Source);
            tally.PlainInRow++;
            return true;
        }
        catch (Exception ex)
        {
            // 원고·바탕을 못 읽음 등
            Unsent(send, ex.Message, tally, item.Source);
            return true;
        }
        using (piece)
        {
            try { Commit(s, send, item, drawn, piece, baseSize, tally.Warnings, work); }
            catch (Exception ex)
            {
                Unsent(send, ex.Message, tally, item.Source);
                return true;
            }
            // 원본과 안 맞은 채 넣은 지우기는 둘레 오차가 뚜렷할 때만 이음새가 보일 수 있다고 알림 (사용자 결정)
            if (piece is { Forced: true, ContextError: > SfxCodexEraseStage.SeamWarnAbove })
            {
                string label = Label(send, item.Source);
                tally.Warnings.Add(Loc.F($"{Path.GetFileName(send.Page.Source)}: {label} — 원본과 잘 맞지 않지만 넣었다냥 — 글자 둘레에 이음새가 보일 수 있다냥."));
            }
        }
        tally.Done++;
        return true;
    }

    /// <summary>번역을 그림으로 그림 — 길거나 큰 조각은 먼저 모양 묶음과 조각마다의 글을 묻고, 단색 바탕은 그 조각이 안 쓰는 채널로</summary>
    /// <param name="sheet">가린 원고 (BGR)</param>
    /// <param name="excluded">상자 안에 가린 자리가 있는지</param>
    /// <returns>투명 레이어와 놓일 상자</returns>
    private static async Task<SfxImageRun.Drawn> DrawAsync(AppSettings s, ISfxImageClient client, Mat sheet, TextSend send, TextCodexItem item, bool excluded, Tally tally,
        Action<int>? redrawing, CancellationToken ct)
    {
        // 바탕 채널·나누기는 여백 없는 상자 조각으로
        using var crop = new Mat(sheet, SfxDrawPlan.PixelRect(send.Box, sheet.Width, sheet.Height));
        var plan = await PlanAsync(client, crop, send, item, tally, ct);
        var matte = TitleMatte.Channel(crop);
        string? defects = null;
        for (int redraw = 0; ; redraw++)
        {
            if (redraw > 0) redrawing?.Invoke(redraw + 1);
            var drawn = await SfxImageRun.DrawAsync(client, sheet, send.Box, send.RegionId, item.Source, item.Translation, item.Direction, null, ct, matte, plan?.Style, excluded, defects, plan?.Parts);
            // 잇단 실패는 그림이 끝나야 끊음 (먼저 끝나는 지우기·나누기로는 안 끊음)
            tally.PlainInRow = 0;
            // 그린 글자를 다시 읽혀 번역과 견줌 — 같게 읽혔거나 확인을 못 했으면 그 그림을 씀
            string? read = await ReadBackAsync(s, client, drawn, send, item, tally, ct);
            if (read == null) return drawn;
            // 다시 그려도 다르면 넣지 않음 (사용자 결정)
            if (redraw == Redraws) throw new SfxDrawException(Loc.F($"그린 글자가 번역과 달랐다냥: {read}")) { ReadAs = read };
            // 다음 그림에는 읽힌 글을 결함으로 알림
            defects = TextReadback.Defect(send.RegionId, read, item.Translation);
        }
    }

    /// <summary>그린 글자를 다시 읽혀 번역과 견줌 — 그림만 보여 주고 읽힌 글을 받음, 다르게 읽히면 한 번 더 읽힘</summary>
    /// <returns>번역과 다르게 읽힌 글 (마지막 읽기), 같게 읽혔거나 견줄 글자가 없거나 확인을 못 했으면 null</returns>
    /// <exception cref="CodexException">로그인 만료·사용 한도</exception>
    private static async Task<string?> ReadBackAsync(AppSettings s, ISfxImageClient client, SfxImageRun.Drawn drawn, TextSend send, TextCodexItem item, Tally tally, CancellationToken ct)
    {
        if (tally.ReadbackOff || !TextReadback.Checkable(item.Translation)) return null;
        try
        {
            byte[] sent = TextReadback.Flatten(drawn.Png);
            string? read = null;
            for (int i = 0; i < Reads; i++)
            {
                string answer = await AskReadAsync(s, client, sent, send.RegionId, item.Direction == "vertical", ct);   // loc:none
                read = null;
                try { read = TextReadback.TextOf(answer, send.RegionId); }
                finally { CodexDump.Readback(send.Page.Source, send.RegionId, item.Translation, sent, answer, read); }
                // 한 번이라도 번역과 같게 읽히면 그 그림을 씀
                if (TextReadback.Matches(read, item.Translation)) return null;
            }
            return read;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CodexException ex) when (ex.AuthExpired || ex.UsageLimit) { throw; }
        catch (Exception ex) when (ex is CodexException or InvalidDataException or NotSupportedException)
        {
            // 확인을 못 하면 그림은 그대로 쓰고 이 실행에서는 더 안 물음 (멈춘 서버가 그림마다 기다리게 하지 않게)
            tally.ReadbackOff = true;
            tally.Warnings.Add(Loc.F($"{Path.GetFileName(send.Page.Source)}: {Label(send, item.Source)} — 그린 글자를 확인하지 못해 그대로 넣는다냥: {ex.Message}"));
            return null;
        }
    }

    /// <summary>입력: 설정·그림 도구·읽힐 그림·그림 id·세로쓰기인지 / 반환: 다시 읽기 턴의 답 (번역 언어의 글자를 단·줄마다 하나씩 읽힘)</summary>
    private static Task<string> AskReadAsync(AppSettings s, ISfxImageClient client, byte[] sent, string regionId, bool vertical, CancellationToken ct) =>
        client.InspectAsync(SfxRegionPlan.Instructions, TextReadback.Prompt(SfxCodexPrompt.Language.Of(s.TranslateSource, s.TranslateTarget).TargetName, regionId, vertical), sent, ReadEffort, ct);

    /// <summary>그린 레이어 하나를 다시 읽혀 번역과 견줌 (진단 — 진짜 계정이면 사용량이 듦)</summary>
    /// <param name="layerPng">그린 레이어 PNG</param>
    /// <param name="regionId">그림 id (후보 id)</param>
    /// <param name="expected">번역</param>
    /// <param name="vertical">세로쓰기인지</param>
    /// <exception cref="CodexException">Codex 없음·턴 실패</exception>
    /// <exception cref="InvalidDataException">레이어를 못 읽음</exception>
    public async Task<TextReadProbe> ReadBackOneAsync(AppSettings s, byte[] layerPng, string regionId, string expected, bool vertical, CancellationToken ct)
    {
        byte[] sent = TextReadback.Flatten(layerPng);
        await using var client = await (ImageOverride?.Invoke(s, ct) ?? StartImages(s, ct));
        string answer = await AskReadAsync(s, client, sent, regionId, vertical, ct);
        string? read = null;
        // 못 쓰는 답은 받은 그대로 돌려줌
        try { read = TextReadback.TextOf(answer, regionId); }
        catch (InvalidDataException) { }
        return new TextReadProbe(sent, answer, read, read != null && TextReadback.Matches(read, expected));
    }

    /// <summary>나누기 단계 — 조각이 길거나 크면 모양 묶음 설명과 조각마다의 글을 물음 (실패는 경고만 남기고 그것 없이)</summary>
    /// <param name="crop">여백 없는 상자 조각 (가린 원고)</param>
    /// <returns>읽은 나누기 답, 안 물었거나 못 얻었으면 null</returns>
    /// <exception cref="CodexException">로그인 만료·사용 한도</exception>
    private static async Task<SfxRegionPlanResult?> PlanAsync(ISfxImageClient client, Mat crop, TextSend send, TextCodexItem item, Tally tally, CancellationToken ct)
    {
        // 보낸 상자를 통째로 그리니 블록은 조각 전체
        var whole = new SfxBox(0, 0, 1000, 1000);
        if (!SfxRegionPlan.Needs(crop.Width, crop.Height, whole)) return null;
        try
        {
            Cv2.ImEncode(".png", crop, out var png);
            string prompt = SfxRegionPlan.Prompt(crop.Width, crop.Height, send.RegionId, item.Source, item.Translation, whole);
            var answer = await client.InspectAsync(SfxRegionPlan.Instructions, prompt, png, ct);
            CodexDump.Plan(send.Page.Source, send.RegionId, png, prompt, answer);
            return SfxRegionPlan.Read(answer, send.RegionId, item.Translation);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CodexException ex) when (ex.AuthExpired || ex.UsageLimit) { throw; }
        catch (Exception ex)
        {
            // 답 꼴이 틀림·시간 초과 등은 거절이 아님 — 설명 없이 그림
            if (ex is CodexException) tally.PlainInRow++;
            string label = Label(send, item.Source);
            tally.Warnings.Add(Loc.F($"{Path.GetFileName(send.Page.Source)}: {label} — 모양 나누기를 못 해 묶음 설명 없이 그린다냥: {ex.Message}"));
            return null;
        }
    }

    /// <summary>원문을 지운 조각을 만듦 — 그림 도구가 있으면 Codex 지우기(가림·검열 자리를 흰색으로), 없으면 내장 지우기</summary>
    /// <param name="zoneHints">제목 지우기가 글자 자리를 지을 줄 상자 (0~1000), 안 쓰면 null</param>
    /// <param name="sheet">가린 원고 (그림 도구가 있을 때), 아니면 null</param>
    /// <param name="placeUnfitted">글자 자리가 있는 제목의 Codex 지우기가 안 맞아도 넣을지</param>
    /// <param name="spare">원문으로 남길 줄의 상자 (ChatGPT가 번역하지 않은 줄 — 지울 자리에서 뺌), 없으면 null</param>
    /// <returns>조각과 그것을 만든 식자 전 원고의 크기</returns>
    /// <exception cref="SfxDrawException">못 지움 (지울 자리 없음·안 지워짐·글자를 못 찾음 등)</exception>
    private static async Task<(ErasedPiece Piece, Size Base)> EraseAsync(TextSend send, TextCodexItem item, IReadOnlyList<SfxMaskStroke>? strokes, Zone? zoneHints,
        Mat? sheet, ISfxImageClient? client, ISfxEraser? eraser, IReadOnlyList<TextSend> sends, bool placeUnfitted, CancellationToken ct,
        IReadOnlyList<SfxBox>? spare = null)
    {
        using var baseBgr = ReadBase(send.Page);
        var keep = KeepBoxes(send, sends);
        if (spare != null) keep.AddRange(spare);
        // 글꼴 글은 내장 지우기
        if (client == null)
        {
            var found = SfxEraseStage.EraseOne(eraser!, baseBgr, send.Box, keep) ?? throw new SfxDrawException(Loc.T("원문 글자를 찾지 못했다냥."));
            return (found, baseBgr.Size());
        }
        using var censor = SfxCodexEraseStage.CensorOf(send.Page.OutPath, baseBgr.Width, baseBgr.Height);
        using var mask = SendMask(strokes, sheet!.Size(), baseBgr.Size());
        // 제목은 글자 자리 밖도 가려 보냄
        using var zoned = ZoneMask(zoneHints, send.Box, mask, baseBgr.Size(), out var zone);
        // 제목은 그림 모델이 제 꼴로 내는 2:3·3:2 조각으로 지움 — 바짝 자르기를 켜면 글자 자리가 있는 제목은 그 자리로
        var piece = await SfxCodexEraseStage.EraseOneAsync(client, baseBgr, censor, zoned ?? mask, send.Box, item.Source, keep, ct, nativeShape: send.Kind == TextKind.Title,
            zone: zone, tight: TightZone, placeUnfitted: placeUnfitted);
        return (piece, baseBgr.Size());
    }

    /// <summary>지울 바탕 — 식자 전 원고, 식자 정보가 없는 쪽은 지금 결과 그림 (넣을 때 EnsureForLayers가 base로 삼을 그림)</summary>
    /// <returns>BGR 그림 (호출자가 해제)</returns>
    /// <exception cref="Exception">식자 정보가 잠김·깨짐·base 없음, 그림을 못 읽음</exception>
    private static Mat ReadBase(SfxPageRef page)
    {
        string path = PipelineRunner.LoadLetterRecordWaitingOutLock(page.OutPath) != null
            ? (LetterSidecar.Load(page.OutPath) ?? throw new FileNotFoundException(Loc.T("식자 정보나 식자 전 원고가 없다냥."))).BasePath
            : File.Exists(page.OutPath) ? page.OutPath : PipelineRunner.AsIsPathFor(page.OutPath, page.Source);
        var img = File.Exists(path) ? ImgIo.Read(path, ImreadModes.Color) : new Mat();
        if (!img.Empty()) return img;
        img.Dispose();
        throw new InvalidDataException(Loc.F($"결과 이미지를 읽지 못했다냥: {Path.GetFileName(path)}"));
    }

    /// <summary>지우지 않을 곁 상자 — 그 쪽의 다른 효과음·글 결과와 이번에 같이 보낸 다른 글 (서로 겹치는 것은 뺌 — 둘 다 자동이면 둠)</summary>
    /// <exception cref="Exception">글 기록을 못 읽음</exception>
    private static List<SfxBox> KeepBoxes(TextSend send, IReadOnlyList<TextSend> sends)
    {
        var page = send.Page;
        // 같이 보내 서로 겹친 것은 곁 상자로 안 둠 — 둘 다 넣히면 겹친 자리를 둘 다 지우고, 한쪽이 거절되면 그 원문의 겹친 자리도 지워짐
        // 둘 다 자동이면 곁 상자로 둠 (자동끼리는 같이 보내도 안 거르니 거절된 쪽 원문이 반쯤 지워지지 않게)
        var keep = sends.Where(o => o.Page == page && o.RegionId != send.RegionId
                && ((send.Auto && o.Auto) || (!SfxPending.Hides(send.Box, o.Box) && !SfxPending.Hides(o.Box, send.Box))))
            .Select(o => o.Box).ToList();
        try
        {
            if (SfxSidecar.Load(page.OutPath, page.Source) is { } sfx) keep.AddRange(sfx.Blocks.Select(b => b.SourceBox ?? b.Box));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }   // 못 읽는 효과음 기록은 그리는 길에서도 없는 셈
        if (TextSidecar.Load(page.OutPath, page.Source) is { } text) keep.AddRange(text.Blocks.Where(b => b.RegionId != send.RegionId).Select(b => b.SourceBox ?? b.Box));
        return keep;
    }

    /// <summary>원고를 읽어 가린 자리를 흰색으로 칠함 (보내는 그림만 — 파일은 안 고침)</summary>
    /// <param name="box">보낼 상자</param>
    /// <param name="excluded">상자 안에 가린 픽셀이 있는지</param>
    /// <returns>BGR 그림 (호출자가 해제)</returns>
    /// <exception cref="InvalidDataException">원고를 못 읽음</exception>
    private static Mat Masked(string source, IReadOnlyList<SfxMaskStroke>? strokes, SfxBox box, out bool excluded)
    {
        excluded = false;
        var sheet = ImgIo.Read(source, ImreadModes.Color);
        if (sheet.Empty())
        {
            sheet.Dispose();
            throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(source)}"));
        }
        if (strokes is { Count: > 0 })
        {
            using var mask = SfxMask.Rasterize(sheet.Width, sheet.Height, strokes);
            SfxMask.ApplyWhite(sheet, mask);
            excluded = SfxMask.Touches(mask, box);
        }
        return sheet;
    }

    /// <summary>Codex 지우기에 넘길 가림 (식자 전 원고 크기 8UC1)</summary>
    /// <param name="source">원고 크기 (획의 좌표계)</param>
    /// <returns>가림, 획이 없거나 칠한 픽셀이 없으면 null</returns>
    private static Mat? SendMask(IReadOnlyList<SfxMaskStroke>? strokes, Size source, Size baseSize)
    {
        if (strokes is not { Count: > 0 }) return null;
        var mask = SfxMask.Rasterize(source.Width, source.Height, strokes);
        if (Cv2.CountNonZero(mask) == 0)
        {
            mask.Dispose();
            return null;
        }
        if (mask.Size() == baseSize) return mask;
        var sized = new Mat();
        Cv2.Resize(mask, sized, baseSize, 0, 0, InterpolationFlags.Nearest);
        mask.Dispose();
        return sized;
    }

    /// <summary>입력: 글 기록·보낼 것 / 반환: 제목 지우기가 글자 자리를 지을 상자 (0~1000) — 찾은 그대로의 제목은 줄 상자, 고친 상자·손 상자·줄 상자 없는 제목은 보낸 상자 하나, 그림 속 글은 null</summary>
    private static Zone? ZoneHints(TextSidecar record, TextSend send, (int W, int H) size)
    {
        // 그림 속 글은 상자를 통째로 보냄
        if (send.Kind != TextKind.Title) return null;
        // 고친 상자·손 상자는 줄 상자가 그 상자의 글을 다 덮는지 모름
        var hints = record.RegionOverrides.Any(o => o.RegionId == send.RegionId) ? null : record.Regions.FirstOrDefault(g => g.Id == send.RegionId)?.Hints;
        // 쓸 줄 상자가 없으면 보낸 상자 하나를 글자 자리로 (상자 밖 그림은 가려 보냄)
        return hints is { Count: > 0 }
            ? new Zone([.. hints.Select(h => h.Box)], TitleZone.MinMargin, [.. hints.Select(h => h.Text)], size.W, size.H, hints.Any(h => string.IsNullOrWhiteSpace(h.Text)))
            : new Zone([send.Box], WholeBoxMargin);
    }

    /// <summary>입력: 번역 답·글자 자리 / 반환: 번역된 줄만 남긴 글자 자리·그 줄들의 상자·원문으로 남길 줄 (다 번역됐거나 가릴 수 없으면 받은 그대로·null·null), 번역된 줄만 떼어 낼 수 없으면 Blocked</summary>
    /// <remarks>줄 상자의 글을 아는 제목만 가림 — 그림 속 글·손 상자·고친 상자·손으로 넣은 번역은 전처럼 (<see cref="TextCoverage"/>).
    /// 번역된 줄의 상자는 줄에 바짝 붙어 견줄 둘레가 모자라니 그 상자 둘레에 띠를 엶</remarks>
    private static (Zone? Zone, SfxBox? Work, IReadOnlyList<SfxBox>? Spare, bool Blocked) Partial(TextCodexItem item, Zone? zone)
    {
        if (zone?.Texts is not { } texts) return (zone, null, null, false);
        var boxes = zone.Lines.Select(b => SfxDrawPlan.PixelRect(b, zone.PageW, zone.PageH)).ToList();
        var got = TextCoverage.Of(boxes, texts, item.Source);
        if (got.Kind == TextCoverage.Kind.All) return (zone, null, null, false);
        if (got.Kind == TextCoverage.Kind.None) return (zone, null, null, true);
        var work = SfxBox.FromPixels(got.Box.X, got.Box.Y, got.Box.Right, got.Box.Bottom, zone.PageW, zone.PageH);
        var read = zone with { Lines = [.. got.Lines.Select(i => zone.Lines[i])], Texts = [.. got.Lines.Select(i => texts[i])], Ring = true };
        // 원문으로 남길 자리 = 안 번역된 줄의 상자에서 번역된 줄의 상자를 뺀 것 (넓은 상자가 번역된 줄에 걸쳐도 그 글자는 지움)
        var taken = got.Lines.Select(i => boxes[i]).ToList();
        var spare = Enumerable.Range(0, boxes.Count).Where(i => !got.Lines.Contains(i)).SelectMany(i => Minus(boxes[i], taken))
            .Select(r => SfxBox.FromPixels(r.X, r.Y, r.Right, r.Bottom, zone.PageW, zone.PageH)).ToList();
        return (read, work, spare, false);
    }

    /// <summary>입력: 상자·뺄 상자들 / 반환: 상자에서 뺄 상자들과 겹친 자리를 뺀 네모들 (안 겹치면 상자 그대로)</summary>
    internal static List<Rect> Minus(Rect box, IReadOnlyList<Rect> cuts)
    {
        var left = new List<Rect> { box };
        foreach (var cut in cuts)
        {
            var next = new List<Rect>();
            foreach (var p in left)
            {
                var both = p & cut;
                if (both.Width <= 0 || both.Height <= 0) { next.Add(p); continue; }
                // 겹친 자리의 위·아래 띠와 그 사이의 왼쪽·오른쪽 조각
                Rect[] parts =
                [
                    new(p.X, p.Y, p.Width, both.Y - p.Y), new(p.X, both.Bottom, p.Width, p.Bottom - both.Bottom),
                    new(p.X, both.Y, both.X - p.X, both.Height), new(both.Right, both.Y, p.Right - both.Right, both.Height),
                ];
                next.AddRange(parts.Where(q => q.Width > 0 && q.Height > 0));
            }
            left = next;
        }
        return left;
    }

    /// <summary>제목 지우기에 넘길 가림과 글자 자리 상자 — 글자 자리 밖에 사용자 가림을 더함 (식자 전 원고 크기 8UC1)</summary>
    /// <param name="zoneHints">글자 자리를 지을 줄 상자 (0~1000), 안 쓰면 null</param>
    /// <param name="box">보내는 제목 상자 (0~1000) — 줄 끝을 늘려도 이 밖으로는 안 늘림</param>
    /// <param name="user">사용자 가림 (안 고침), 없으면 null</param>
    /// <param name="bounds">글자 자리를 품는 쪽 픽셀 상자, 줄 상자가 없으면 null</param>
    /// <returns>합친 가림 (호출자가 해제), 줄 상자가 없으면 null — 그때는 사용자 가림만 씀</returns>
    private static Mat? ZoneMask(Zone? zoneHints, SfxBox box, Mat? user, Size baseSize, out Rect? bounds)
    {
        bounds = zoneHints == null ? null : TitleZone.Bounds(zoneHints.Lines, box, baseSize.Width, baseSize.Height, zoneHints.MinMargin);
        var mask = zoneHints == null ? null : TitleZone.Mask(zoneHints.Lines, box, baseSize.Width, baseSize.Height, zoneHints.MinMargin);
        // 줄 여백만으로 견줄 둘레가 모자란 제목은 상자 둘레의 띠도 보임 (사용자 가림은 그 위에도 얹힘)
        if (mask != null && zoneHints!.Ring)
        {
            var ring = TitleZone.OpenRing(mask, box, baseSize.Width, baseSize.Height, WholeBoxMargin);
            bounds = bounds is { } lines ? lines | ring : ring;
        }
        if (mask == null || user == null) return mask;
        try { Cv2.BitwiseOr(mask, user, mask); }
        catch { mask.Dispose(); throw; }
        return mask;
    }

    /// <summary>못 넣은 것 — 원문 그대로 두고 경고만 (기록에 안 남김)</summary>
    /// <param name="source">답의 원문 (경고가 대상을 가리킬 글), 아직 없으면 null</param>
    private static void Unsent(TextSend send, string reason, Tally tally, string? source = null)
    {
        tally.Warnings.Add(Kept(send, reason, source));
        tally.Failed++;
    }

    /// <summary>모델 쪽 거절·실패 — 원문 그대로 두고 그 상자를 글 기록의 거절로 남김 (다음 작업이 자동으로 안 보냄), 못 남기면 경고만</summary>
    /// <param name="reason">기록에 남길 까닭 (원래 글)</param>
    /// <param name="shown">경고에 보일 까닭, 없으면 reason</param>
    /// <param name="source">답의 원문 (경고가 대상을 가리킬 글), 아직 없으면 null</param>
    private void Refuse(TextSend send, string reason, Tally tally, string? shown = null, string? source = null)
    {
        var page = send.Page;
        string name = Path.GetFileName(page.Source);
        tally.Warnings.Add(Kept(send, shown ?? reason, source));
        try
        {
            var record = TextSidecar.Load(page.OutPath, page.Source) ?? throw new InvalidDataException(Loc.F($"{name}: 제목·글 기록을 찾지 못했다냥."));
            WriteText(page.OutPath, record with { Refused = [.. record.Refused, new TextRefusal(send.Box, reason, DateTime.UtcNow)] });
            tally.Refused++;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            tally.Warnings.Add(Loc.F($"{name}: 거절된 제목·글을 기록하지 못했다냥: {ex.Message}"));
            tally.Failed++;
        }
    }

    /// <summary>안 넣은 까닭의 경고 — 대상은 후보 id 대신 종류와 글로 가리킴 (다시 보낸 것은 앞 결과가 남았다고 함)</summary>
    /// <param name="source">답의 원문 (경고가 대상을 가리킬 글), 아직 없으면 null</param>
    private static string Kept(TextSend send, string reason, string? source = null)
    {
        string file = Path.GetFileName(send.Page.Source), label = Label(send, source);
        // 다시 보낸 것은 원문이 아니라 앞 결과가 그대로 남음
        return send.Redo ? Loc.F($"{file}: {label} — 앞 결과를 그대로 뒀다냥: {reason}") : Loc.F($"{file}: {label} — 원문 그대로 뒀다냥: {reason}");
    }

    /// <summary>입력: 보낸 것·답의 원문 (없으면 null) / 반환: 경고가 가리킬 대상 — 종류 이름과 글 앞 몇 자 (읽은 글 → 답의 원문 → 손으로 넣은 번역 → 손으로 그린 상자)</summary>
    internal static string Label(TextSend send, string? source = null)
    {
        string text = Short(send.RecognizedText) ?? Short(source) ?? Short(send.Translation) ?? Loc.T("손으로 그린 상자");
        return Loc.F($"{TextKind.Shown(send.Kind)} 「{text}」");
    }

    /// <summary>입력: 글 / 반환: 빈칸을 한 칸으로 줄이고 앞 LabelChars자만 남긴 글 (넘치면 …), 비었으면 null</summary>
    private static string? Short(string? text, int max = LabelChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var info = new StringInfo(Regex.Replace(text.Trim(), @"\s+", " "));
        return info.LengthInTextElements <= max ? info.String : info.SubstringByTextElements(0, max) + "…";
    }

    /// <summary>입력: 그림·지우기의 거절·못 지움, 설정을 켜면 넣을 대상인지 (글자 자리가 있는 제목인데 넣기를 끔), 그림 걸음의 실패인지 / 반환: 경고에 보일 까닭과 다음 할 일 (효과음 글·서버 로그 대신)</summary>
    internal static string Why(Exception ex, bool offerPlacing, bool drawing = false)
    {
        string why = ex switch
        {
            SfxImageRefusedException { Sexual: true } => Loc.T("ChatGPT가 성인 내용이라 그림을 막았다냥"),
            SfxImageRefusedException => Loc.T("ChatGPT가 그림을 내지 않았다냥"),
            SfxDrawException { Skip: SfxEraseSkip.NoFit or SfxEraseSkip.Misaligned } => offerPlacing
                ? Loc.T("지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥")
                : Loc.T("지운 바탕이 원본과 안 맞아 넣지 않았다냥"),
            SfxDrawException { Skip: SfxEraseSkip.Unchanged } => Loc.T("ChatGPT가 원문을 지우지 않았다냥"),
            SfxDrawException { Skip: SfxEraseSkip.Uncovered or SfxEraseSkip.ShapeMismatch } => Loc.T("받은 그림을 쓸 수 없었다냥"),
            SfxDrawException { Skip: SfxEraseSkip.TooLong } => Loc.T("상자가 너무 길쭉해 지울 수 없었다냥"),
            SfxDrawException { Skip: SfxEraseSkip.NoRoom } => Loc.T("가림·다른 결과를 빼면 지울 자리가 없었다냥"),
            SfxDrawException { ReadAs: { } read } => Loc.F($"그린 글자가 번역과 달라 넣지 않았다냥 (읽힌 글: {Short(read, ReadChars) ?? "—"})"),
            // 그림 걸음의 까닭 없는 실패(빈 그림·바탕 못 찾음 등)는 효과음 글 대신
            SfxDrawException { Skip: null } when drawing => Loc.T("받은 그림을 쓸 수 없었다냥"),
            _ => ex.Message,
        };
        return Loc.F($"{why} — 🔊 창에서 다시 보낼 수 있다냥");
    }

    /// <summary>답이 잇달아 안 와 남은 것을 안 보냄 — 경고와 멈춘 까닭으로</summary>
    private static void StopSending(Tally tally)
    {
        var why = Loc.T("ChatGPT 답이 잇달아 오지 않아 남은 제목·글은 보내지 않았다냥.");
        tally.Warnings.Add(why);
        tally.Stop(why);
    }

    /// <summary>Codex 번역 세션을 띄움 (설치된 것만)</summary>
    private static async Task<ISfxPageTranslator> StartSession(AppSettings s, CancellationToken ct)
    {
        NeedCodex(s);
        return await SfxCodexSession.StartAsync(s, ct);
    }

    /// <summary>Codex 그림 세션을 띄움 (설치된 것만, 그림이 나오는 Carrot 설정)</summary>
    private static async Task<ISfxImageClient> StartImages(AppSettings s, CancellationToken ct)
    {
        NeedCodex(s);
        return await SfxCodexImage.StartAsync(s, s.SfxCodexModel, s.SfxCodexEffort, ct, CodexImageMode.Carrot);
    }

    /// <summary>Codex가 설치돼 있어야 함 — 세션 시작은 없으면 몰래 받으므로 그 전에 막음</summary>
    /// <exception cref="CodexException">설치 안 됨</exception>
    private static void NeedCodex(AppSettings s)
    {
        if (CodexCli.FindExe(s.RuntimeRoot) == null) throw new CodexException(Loc.T("Codex 실행 파일이 아직 없다냥"));
    }

    /// <summary>작업 끝 자동 걸음이 보낼 것 — 글 기록의 자동 후보 가운데 안 끝나고 안 거절된 것 (쪽 차례, 상자·종류·손으로 넣은 번역은 사용자가 고친 것)</summary>
    /// <remarks>기록을 못 읽는 쪽(쥐임·깨짐)과 꺼 둔 기록(번역본 가져오기)은 건너뜀</remarks>
    public static IReadOnlyList<TextSend> AutoSends(IReadOnlyList<SfxPageRef> pages)
    {
        var sends = new List<TextSend>();
        foreach (var page in pages)
        {
            TextSidecar? record;
            try { record = TextSidecar.Load(page.OutPath, page.Source); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            // 번역본 가져오기가 꺼 둔 기록은 안 보냄 (넣으면 그 쪽의 글 층이 다시 켜짐)
            if (record == null || record.Off) continue;
            foreach (var c in TextPending.Of(record, VisibleDialogue(page)))
                if (c.Auto && !c.Done && !c.Refused) sends.Add(new TextSend(page, c.RegionId, c.Kind, c.Box, c.RecognizedText, true, false, c.UserTranslation));
        }
        return sends;
    }

    /// <summary>작업 끝 알림용 셈 — 쪽마다 글 기록을 한 번 읽어 원문으로 둔 제목 후보와 다른 언어로 넣은 끝난 결과를 같이 셈 (못 읽는 기록은 건너뜀, 자동으로 다시 보내지는 않음)</summary>
    /// <param name="target">지금 목표 언어</param>
    /// <param name="countTitles">제목 후보도 셀지 (로그인이 안 돼 묶음을 안 고른 작업만)</param>
    /// <returns>자동 걸음이 고를 수 있던 제목 후보 수 (제목 쪽에서 찾은 안 끝나고 안 거절되고 안 뺀 제목, 한 작업의 자동 상한까지 — 꺼진 기록은 안 셈)와 지금 목표 언어와 다른 언어로 넣은 끝난 결과 수</returns>
    public static (int TitleCandidates, int OtherLanguage) JobNotes(IReadOnlyList<SfxPageRef> pages, string target, bool countTitles)
    {
        int titles = 0, other = 0;
        foreach (var page in pages)
        {
            TextSidecar? record;
            try { record = TextSidecar.Load(page.OutPath, page.Source); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            if (record == null) continue;
            // 끝난 후보·제목은 대사에 안 가려지니 대사를 안 읽음 (꺼진 기록은 다른 언어 표시가 없음)
            var candidates = TextPending.Of(record, [], target);
            other += candidates.Count(c => c.OtherLanguage);
            if (countTitles && !record.Off) titles += candidates.Count(c => c.Kind == TextKind.Title && !c.Done && !c.Refused && FoundOnTitlePage(record, c.RegionId));
        }
        return (Math.Min(titles, TitleBudget.PerJob), other);
    }

    /// <summary>입력: 글 기록·후보 id / 반환: 제목 쪽에서 찾은 후보인지 (자동 걸음이 고르는 묶음 — 손 상자·종류를 제목으로 고친 그림 속 글은 아님)</summary>
    private static bool FoundOnTitlePage(TextSidecar record, string regionId) =>
        record.Regions.Any(g => g.Id == regionId && g.TitlePage);

    /// <summary>보이는 대사 블록의 상자 (0~1000) — 숨김·효과음 블록은 뺌, 식자 정보가 없으면 빈 목록</summary>
    private static IReadOnlyList<SfxBox> VisibleDialogue(SfxPageRef page) =>
        SfxPending.LetterOf(page.OutPath, page.Source) is { } letter ? [.. letter.Blocks.Where(b => !b.Sfx && !b.Hidden).Select(b => DialogueBox(b, letter))] : [];

    /// <summary>자동 걸음이 쓸 가림 — 보내기 전 가리기 저장소에서 확인한 쪽만 (지문은 확인한 때의 것)</summary>
    /// <param name="sources">원고 경로들</param>
    /// <returns>원고 경로 → 확인한 가림, 가리기를 안 쓰면 null (저장소를 못 읽으면 빈 것 — 어느 쪽도 안 보냄)</returns>
    public static IReadOnlyDictionary<string, SfxApprovedMask>? StoreMasks(AppSettings s, IEnumerable<string> sources)
    {
        if (!s.SfxSendMask) return null;
        SfxMaskStore? store;
        try { store = SfxMaskStore.Load(SfxMaskStore.DefaultPath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { store = null; }
        var masks = new Dictionary<string, SfxApprovedMask>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            // 확인 안 된 쪽은 빼서 실행이 건너뛰게
            if (TitleSend.ConfirmedStrokes(store, source) is not { } strokes) continue;
            string key; try { key = Path.GetFullPath(source); } catch { key = source; }
            masks[source] = new SfxApprovedMask(store!.Pages[key].Fingerprint, strokes);
        }
        return masks;
    }
}
