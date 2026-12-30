using System.IO;
using System.Windows;
using NekoManga.Core;
using NekoManga.Core.Pipeline;

namespace NekoManga.App;

/// <summary>결과 창의 [🔊 제목·글 번역] — 이 창의 쪽들로 제목·글 창을 열고, 고른 상자를 ChatGPT로 보낸 뒤 보던 쪽을 다시 읽음 (메인 창·갤러리·작가 폴더가 같은 창을 씀)</summary>
public partial class ResultWindow
{
    /// <summary>제목·글 창을 여는 중이거나 열려 있음 (연달아 눌러 겹쳐 열지 않게)</summary>
    private bool _sendTextOpening;

    /// <summary>단추의 보임을 맞춤 — 원고를 아는 쪽이 있고 Codex가 준비됐을 때만 (파일만 봄)</summary>
    private void UpdateSendTextButton() =>
        BtnSendText.Visibility = _refs.Any(r => !string.IsNullOrEmpty(r.Source)) && MainWindow.CodexReady(App.Settings) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>[🔊 제목·글 번역]: 저장 안 한 편집을 정리하고 제목·글 창을 엶 → [번역]이면 (가리기를 켰으면 가릴 곳을 확인한 뒤) 보내고 보던 쪽을 다시 읽음</summary>
    private async void BtnSendText_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _loading || _sendTextOpening) return;
        // 작업이 도는 동안은 안 보냄 (작업과 보내기가 같은 결과물·기록을 씀)
        if (JobRunning) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 끝난 뒤에 보내 줘냥"); return; }
        // 보내기가 결과물·기록을 고치니 이 창의 편집을 먼저 저장하거나 버림
        if (!ConfirmDiscard()) return;
        // 위에서 저장했거나 버리기로 한 것 — 끝의 다시 읽기가 보내기 전의 글·손질로 또 묻지 않게 (예라고 하면 보내기가 쓴 기록을 덮음)
        _maskDirty = _letterDirty = _retouchDirty = _retouchFileStale = _dirty = false;
        _sendTextOpening = true;
        bool reload = true;   // 버린 편집이 화면에 남지 않게 끝에 이 쪽을 다시 읽음
        try
        {
            var pages = _refs.Select((r, i) => (Ref: r, Index: i)).Where(x => !string.IsNullOrEmpty(x.Ref.Source))
                .Select(x => new SfxPageRef(x.Ref.OutPath, x.Ref.Source, x.Index)).ToList();
            string target = App.Settings.TranslateTarget;
            SfxReviewDraft draft;
            // 후보를 읽는 동안 창을 잠금 (그사이 [지우기]·쪽 넘김·편집을 받으면 보내기와 같은 그림·기록을 다툼) — 읽기는 못 멈추니 취소 단추는 감춤
            _busy = true;
            BtnLoadCancel.Visibility = Visibility.Collapsed;
            ShowLoading(true, Loc.T("제목·글 후보를 읽는 중이다냥…"));
            try { draft = await Task.Run(() => SfxReviewDraft.Build(pages, sfxKinds: false, codexReady: true, target)); }
            catch (Exception ex) { _statusAfterLoad = Loc.T("제목·글 후보를 읽지 못했다냥: ") + ex.Message; return; }
            finally
            {
                _busy = false;
                ShowLoading(false);
                BtnLoadCancel.Visibility = Visibility.Visible;
                UpdateModeButtons();
                DisposeRunnerIfClosed();
            }
            if (_closed) { reload = false; return; }
            var window = new SfxReviewWindow(draft, false, App.Settings, () => null, MainWindow.SfxLoginCheck ?? MainWindow.SfxLoginProblemAsync) { Owner = this };
            // 보던 쪽을 먼저 보임
            window.StartAt(pages.FindIndex(p => p.PageIndex == _index));
            bool saved = window.ShowDialog() == true;
            // 창에서 원문으로 되돌린 쪽은 결과물이 바뀜 (닫기·취소여도)
            if (window.ChangedResults) MarkSendTextChanged(pages);
            if (!saved || window.Commit is not { } commit) return;
            var options = window.Options;
            if (commit.Selected.Count > 0 && App.Settings.SfxSendMask)
            {
                // 보내기 전에 보낼 쪽마다 가릴 곳을 확인 (닫으면 보내지 않음)
                var mask = new SfxMaskWindow([.. commit.Selected.Select(p => p.Source)], job: true) { Owner = this };
                if (mask.ShowDialog() != true || mask.Approved == null)
                {
                    _statusAfterLoad = Loc.T("그림 보내기를 취소했다냥 — 제목·글 후보는 그대로다냥.");
                    return;
                }
                options = options with { Masks = mask.Approved };
            }
            var sends = MainWindow.TextSends(commit);
            // 보낼 것이 없으면 창의 편집만 저장한 것 ([검토 완료])
            if (sends.Count == 0) { _statusAfterLoad = Loc.T("제목·글 검토를 저장했다냥."); return; }
            reload = false;   // 아래가 끝에서 다시 읽음
            await SendTextAsync(pages, sends, options);
        }
        finally
        {
            _sendTextOpening = false;
            if (reload && !_closed) { InvalidatePrefetch(_index); LoadPage(_index, fit: false); }
        }
    }

    /// <summary>입력: 이 창의 쪽들·보낼 글·창의 선택 / 기능: 보내는 동안 창을 잠그고(취소 받음) 끝나면 바뀐 쪽을 다시 읽고 끝 글·경고를 보임</summary>
    private async Task SendTextAsync(List<SfxPageRef> pages, List<TextSend> sends, SfxRunOptions options)
    {
        _busy = true;
        _redoCts?.Dispose();
        _redoCts = new CancellationTokenSource();
        var ct = _redoCts.Token;
        // 보낼 쪽은 먼저 적어 둠 (도는 중에 창을 닫으면 메인 창이 이 목록을 바로 읽음 — 끝난 뒤에 적으면 넣은 제목이 목록에 안 비침)
        foreach (var send in sends) ChangedSources.Add(send.Page.Source);
        ShowLoading(true, Loc.T("제목·글 번역 준비 중이다냥…"));
        TextRunOutcome? outcome = null;
        string? failed = null;
        try
        {
            using var alive = LongWork.Start();
            using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();
            var settings = App.Settings.ShallowClone();
            var progress = new Progress<string>(t => { if (!_closed) ShowLoading(true, t); });
            var run = MainWindow.TextRunFactory?.Invoke() ?? new TextSendRun();
            var textOptions = TextRunOptions.From(settings, options.Image, options.EraseSource, options.Masks);
            outcome = await Task.Run(() => run.RunAsync(settings, pages, sends, textOptions, progress, ct), CancellationToken.None);
        }
        catch (Exception ex) { failed = Loc.T("제목·글 번역 실패: ") + ex.Message; }
        finally
        {
            _busy = false;
            ShowLoading(false);
            UpdateModeButtons();
            DisposeRunnerIfClosed();
        }
        // 보낸 쪽은 결과물이 바뀌었을 수 있음 (실패·멈춤이어도 그 전의 것은 들어감)
        MarkSendTextChanged([.. sends.Select(t => t.Page)]);
        if (_closed) return;
        string end = failed ?? MainWindow.TextEndText(outcome!);
        _dirty = false;
        _statusAfterLoad = end;
        LoadPage(_index, fit: false);
        if (outcome?.Warnings is { Count: > 0 } warnings) new NoticeWindow(Loc.F($"제목·글 번역 경고 {warnings.Count}개"), end, warnings) { Owner = this }.ShowDialog();
    }

    /// <summary>입력: 결과물이 바뀌었을 수 있는 쪽들 / 기능: 메인 창이 다시 읽게 적고, 보는 파일을 다시 정하고('원본 그대로' 사본이 png가 됨), 미리 읽어 둔 것을 버림</summary>
    private void MarkSendTextChanged(IReadOnlyList<SfxPageRef> pages)
    {
        foreach (var p in pages)
        {
            int i = p.PageIndex;
            if (i < 0 || i >= _refs.Count) continue;
            ChangedSources.Add(p.Source);
            InvalidatePrefetch(i);
            if (_closed) continue;
            string view = ResolveView(_refs[i]);
            if (!string.Equals(view, _refs[i].ViewPath, StringComparison.OrdinalIgnoreCase)) SetViewPath(i, view);
        }
    }
}
