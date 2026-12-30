// 메인 창 부분: 번역 검수 표(CSV) 내보내기·들여오기 + 화 전체 검수 (ChapterReview)
// 들여오기·검수는 고친 장을 지금 설정으로 다시 식자해 결과물을 덮음 (--reletter와 같은 길)
using System.IO;
using System.Text;
using System.Windows;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;

namespace NekoManga.App;

public partial class MainWindow
{
    /// <summary>[번역 표] 단추: 왼쪽 클릭에도 메뉴를 엶 (ContextMenu는 오른쪽 클릭에만 열려서)</summary>
    private void BtnReviewSheet_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu } el) { menu.PlacementTarget = el; menu.IsOpen = true; }
    }


    /// <summary>[번역 표] 메뉴가 열릴 때 체크 칸을 설정에 맞춤</summary>
    private void ReviewMenu_Opened(object sender, RoutedEventArgs e) => MnuReviewSkipSound.IsChecked = App.Settings.ReviewSheetSkipSound;

    /// <summary>[풍선 밖 효과음 빼고 내보내기] 체크를 바로 저장함</summary>
    private void ReviewSkipSound_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ReviewSheetSkipSound = MnuReviewSkipSound.IsChecked;
        try { App.Settings.Save(); }
        catch (Exception ex) { TxtStatus.Text = Loc.F($"설정 저장 실패: {ex.Message}"); }   // 못 써도 이번 실행에는 반영됨
    }

    /// <summary>식자가 끝난 장의 번역 블록을 CSV로 내보냄 (엑셀용 UTF-8 BOM)</summary>
    private void ReviewExport_Click(object sender, RoutedEventArgs e)
    {
        var pages = new List<(string OutPath, IReadOnlyList<TextBlockInfo> Blocks)>();
        foreach (var row in _rows)
        {
            var outPath = OutPathOf(row);   // 작업 설정의 출력 폴더를 따름 (결과 보기와 같은 길)
            try { if (LetterSidecar.Load(outPath) is { Blocks.Count: > 0 } sc) pages.Add((outPath, sc.Blocks)); }
            catch { }   // 잠기거나 깨진 사이드카는 그 장을 표에서 뺌
        }
        if (pages.Count == 0) { TxtStatus.Text = Loc.T("내보낼 번역이 없다냥 — 식자까지 끝난 장이 없다냥"); return; }
        bool skipSound = App.Settings.ReviewSheetSkipSound;
        var (rowCount, skipped) = ReviewSheet.Count(pages, skipSound);
        // 효과음을 빼고 남는 줄이 없으면 파일을 안 만듦
        if (rowCount == 0) { TxtStatus.Text = Loc.T("내보낼 줄이 없다냥 — 풍선 밖 효과음뿐이다냥"); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Loc.T("CSV 파일") + "|*.csv",
            FileName = Loc.T("번역 검수표") + ".csv",
            InitialDirectory = Path.GetDirectoryName(pages[0].OutPath),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, ReviewSheet.Write(pages, skipSound), new UTF8Encoding(true));
            TxtStatus.Text = skipped > 0
                ? Loc.F($"번역 검수 표를 저장했다냥: {pages.Count}장 {rowCount}블록 (풍선 밖 효과음 {skipped}줄은 뺐다냥) — 엑셀에서 '번역' 칸만 고쳐 들여오라냥")
                : Loc.F($"번역 검수 표를 저장했다냥: {pages.Count}장 {rowCount}블록 — 엑셀에서 '번역' 칸만 고쳐 들여오라냥");
        }
        catch (Exception ex) { TxtStatus.Text = Loc.T("검수 표 저장 실패다냥: ") + ex.Message; }
    }

    /// <summary>검수 표를 적용하는 중 (결과 창을 못 열게 막음 — 목록 더블클릭은 단추를 꺼도 옴)</summary>
    private bool _sheetImporting;

    /// <summary>검수 표(CSV)를 들여와 번역 글만 바꾸고 그 장들을 다시 식자함</summary>
    private async void ReviewImport_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 끝난 뒤에 적용해 줘냥"); return; }
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("CSV 파일") + "|*.csv|" + Loc.T("모든 파일") + "|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        List<ReviewSheet.Row> rows;
        try { rows = ReviewSheet.Parse(File.ReadAllText(dlg.FileName)); }
        catch (Exception ex) { TxtStatus.Text = Loc.T("검수 표를 읽지 못했다냥: ") + ex.Message; return; }
        if (rows.Count == 0) { TxtStatus.Text = Loc.T("검수 표에 번역 줄이 없다냥"); return; }

        TxtStatus.Text = Loc.T("검수 표를 적용하는 중이다냥…");
        // 적용 중엔 [시작]·결과 창을 막음 (같은 결과물을 동시에 쓰거나 결과 창이 옛 블록으로 덮는 것 방지)
        BtnReviewSheet.IsEnabled = false; BtnRun.IsEnabled = false; BtnViewResult.IsEnabled = false; BtnEditThis.IsEnabled = false;
        var settings = App.Settings.ShallowClone();   // 적용 중 설정이 바뀌어도 이 묶음은 한 설정으로
        int pages = 0, blocks = 0, missing = 0, failed = 0, mismatch = 0;
        var failures = new List<string>();
        // 작업으로 잡음 (그동안 다시 렌더링·업데이트를 안 받고, 창을 닫으면 쪽 사이에서 멈춘 뒤 닫힘 — 식자 도중에 끊기지 않게)
        var cts = _cts = new CancellationTokenSource();
        var jobDone = _jobDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sheetImporting = true;
        try
        {
            await Task.Run(() =>
            {
                foreach (var group in rows.GroupBy(r => r.OutPath, StringComparer.OrdinalIgnoreCase))
                {
                    if (cts.IsCancellationRequested) break;   // 창을 닫는 중 — 남은 장은 그대로 둠
                    try
                    {
                        var sc = LetterSidecar.Load(group.Key);
                        if (sc == null) { missing++; continue; }
                        var (applied, changed, mismatched) = ReviewSheet.Apply(sc.Blocks, group);
                        mismatch += mismatched;
                        if (changed == 0) continue;   // 바뀐 줄이 없으면 다시 식자 안 함
                        (sc with { Blocks = applied }).SaveAndRender(group.Key, settings);   // 임시 파일에 먼저 그림: 실패하면 사이드카·결과물 모두 그대로
                        pages++; blocks += changed;
                    }
                    catch (Exception ex) { failed++; if (failures.Count < 3) failures.Add(Path.GetFileName(group.Key) + ": " + ex.Message); }
                }
            });
        }
        finally
        {
            _cts = null;
            _sheetImporting = false;
            BtnReviewSheet.IsEnabled = true; BtnRun.IsEnabled = true; BtnViewResult.IsEnabled = true; BtnEditThis.IsEnabled = true;
            jobDone.TrySetResult();
            NekoManga.Core.Runtime.MemoryTrim.App.Request();   // 다시 식자하며 쓴 메모리를 돌려줌
        }
        TxtStatus.Text = Loc.F($"검수 표 적용: {pages}장 {blocks}블록을 고쳐 다시 식자했다냥 (결과를 못 찾은 장 {missing}, 원문이 안 맞아 건너뛴 줄 {mismatch}, 실패 {failed})")
                       + (failures.Count > 0 ? " — " + string.Join(" / ", failures) : "");
        RefreshThumbsAfterReletter();
        ShowPreview(FileList.SelectedItem as FileRow);   // 큰 미리보기도 새 결과물로
    }

    /// <summary>[번역 표] → 화 전체 검수: 목록의 장 전부를 한 화로 보고 고침</summary>
    /// <remarks>도는 동안 [시작]·결과 창을 막음. [멈추기]는 답 대기 중이면 그대로, 다시 식자 중이면 하던 장까지 하고 멈춤</remarks>
    private async void ChapterReview_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 끝난 뒤에 해 줘냥"); return; }
        var cts = _cts = new CancellationTokenSource();
        var jobDone = _jobDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);   // 도는 중에 창을 닫으면 멈추고 닫음 (OnClosing)
        BtnReviewSheet.IsEnabled = false; BtnRun.IsEnabled = false; BtnViewResult.IsEnabled = false; BtnEditThis.IsEnabled = false;
        BtnStop.IsEnabled = true;
        HideSummary();
        try
        {
            using var alive = LongWork.Start();
            var note = await ChapterReviewAsync(_rows.Select(OutPathOf).ToList(), App.Settings.ShallowClone(), cts.Token);
            TxtStatus.Text = note.Text;
            ShowNotes([note]);
            RefreshThumbsAfterReletter();
            ShowPreview(FileList.SelectedItem as FileRow);   // 큰 미리보기도 새 결과물로
        }
        catch (OperationCanceledException) { TxtStatus.Text = Loc.T("화 전체 검수를 멈췄다냥 — 결과는 그대로다냥"); }
        finally
        {
            _cts = null;
            BtnReviewSheet.IsEnabled = true; BtnRun.IsEnabled = true; BtnViewResult.IsEnabled = true; BtnEditThis.IsEnabled = true;
            BtnStop.IsEnabled = false;
            NekoManga.Core.Runtime.MemoryTrim.App.Request();   // 다시 식자하며 쓴 메모리를 돌려줌
            jobDone.TrySetResult();
        }
    }

    /// <summary>[번역 표] → 검수가 고친 줄 보기, 요약 띠의 [고친 줄 보기]: 목록의 장에서 검수가 고친 줄을 모아 창으로 보임</summary>
    private async void Reviewed_Click(object sender, RoutedEventArgs e) => await ShowReviewedAsync();

    private bool _reviewedOpening;   // 고친 줄을 모으는 중 (두 번 눌러 창이 겹치지 않게)

    private async Task ShowReviewedAsync()
    {
        if (_reviewedOpening) return;
        if (OtherWorkRuns() is { } busy) { TxtStatus.Text = busy; return; }
        var outPaths = _rows.Select(OutPathOf).ToList();
        IReadOnlyList<ReviewedLine> lines;
        _reviewedOpening = true;
        try { lines = await Task.Run(() => ReviewedLines.Of(outPaths)); }
        finally { _reviewedOpening = false; }
        // 읽는 사이 작업을 시작했거나 결과 창을 열었으면 안 엶 (창의 저장과 여기의 고침이 서로 덮음)
        if (OtherWorkRuns() is { } since) { TxtStatus.Text = since; return; }
        if (lines.Count == 0) { TxtStatus.Text = Loc.T("검수가 고친 줄이 없다냥"); return; }
        var window = new ReviewedWindow(lines, App.Settings.ShallowClone()) { Owner = this };
        window.ShowDialog();
        if (!window.Changed) return;
        NekoManga.Core.Runtime.MemoryTrim.App.Request();   // 다시 식자하며 쓴 메모리를 돌려줌
        RefreshThumbsAfterReletter();
        ShowPreview(FileList.SelectedItem as FileRow);
    }

    /// <summary>화 전체 검수가 도는 중이면 true (결과 창을 못 열게 막음)</summary>
    private bool _chapterReviewing;

    /// <summary>화 전체 검수의 몸통 (메뉴와, 설정 TranslateChapterReview를 켠 작업 끝의 자동 검수가 같이 씀)</summary>
    /// <param name="outPaths">검수할 결과 파일 경로들</param>
    /// <param name="settings">이 검수가 쓸 설정 (복사본)</param>
    /// <returns>요약의 한 줄 — 상태 줄에도 그 글을 씀 (번역기 오류는 던지지 않고 이 줄로 알림, 사용자가 멈춘 것만 던짐)</returns>
    private async Task<JobNote> ChapterReviewAsync(IReadOnlyList<string> outPaths, AppSettings settings, CancellationToken ct)
    {
        // 결과 창이 열려 있으면 안 함: 창이 제 블록을 들고 있어 검수 뒤에 창이 저장하면 고침이 말없이 사라짐
        if (OwnedWindows.OfType<ResultWindow>().Any()) return new(JobNoteKind.Look, Loc.T("화 전체 검수: 결과 창이 열려 있어 하지 않았다냥 — 창을 닫고 [📑 번역 표]에서 돌려 줘냥"));
        // 지시문을 받는 LLM 번역기만 가능, 아니면 다른 번역기로 넘기지 않고 알림
        if (TranslatorFactory.Create(settings) is not IChatModel model)
            return new(JobNoteKind.Look, Loc.T("화 전체 검수는 LLM 번역기로만 된다냥 — 설정 → 번역에서 번역 방식과 API 키를 확인해 줘냥"), JobNoteGo.TranslateSettings);
        var status = new Progress<string>(t => TxtStatus.Text = t);
        ChapterReview.Report r;
        _chapterReviewing = true;   // 도는 동안 결과 창을 못 열게 함 (OpenResultFor), 사용자 고침과 검수 고침이 서로 덮지 않게
        try { r = await Task.Run(() => ChapterReview.RunOnResultsAsync(model, outPaths, settings, status, ct), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new(JobNoteKind.Look, Loc.T("화 전체 검수를 못 했다냥 — 결과는 그대로다냥: ") + ex.Message); }
        finally { _chapterReviewing = false; }

        // 식자 정보를 못 읽어 뺀 장은 어느 길로 끝나든 알림 (json을 못 읽었거나 식자 전 원고가 없는 장)
        string unreadable = r.Unreadable > 0 ? Loc.F($" · 식자 정보나 식자 전 원고를 못 읽은 {r.Unreadable}장은 뺐다냥") : "";
        var missed = r.Unreadable > 0 ? JobNoteKind.Look : JobNoteKind.Info;
        if (r.Lines == 0) return new(missed, Loc.T("화 전체 검수: 검수할 번역이 없다냥 — 식자까지 끝난 장이 없다냥") + unreadable);
        if (r.Open == 0) return new(missed, Loc.T("화 전체 검수: 고칠 수 있는 줄이 없다냥 — 내가 고친 글이거나, 이 기능 전에 번역한 결과다냥(다시 번역하면 된다냥)") + unreadable);
        string text = r.Stopped
            ? (r.Changed > 0 ? Loc.F($"화 전체 검수를 멈췄다냥 — 그 전에 {r.Changed}줄은 고쳐 다시 식자했다냥(결과 창 식자 탭의 ↻ 표시)") : Loc.T("화 전체 검수를 멈췄다냥 — 결과는 그대로다냥"))
            : r.Changed > 0
            ? Loc.F($"화 전체 검수: {r.Pages}장 {r.Lines}줄 가운데 {r.Changed}줄을 고쳐 다시 식자했다냥 — 결과 창 식자 탭의 ↻ 표시에서 전의 글을 보고 되돌릴 수 있다냥")
            : r.TooMany ? Loc.T("화 전체 검수: 번역기가 줄을 너무 많이 고치려 해서 쓰지 않았다냥 — 결과는 그대로다냥")
            : r.Unread ? Loc.T("화 전체 검수: 번역기의 답을 읽지 못했다냥 — 결과는 그대로다냥. 다시 해 보라냥")
            : r.Failures.Count > 0 ? Loc.T("화 전체 검수: 고친 장을 다시 식자하지 못했다냥 — 결과는 그대로다냥")
            : Loc.F($"화 전체 검수: {r.Pages}장 {r.Lines}줄을 봤다냥 — 고칠 줄이 없다냥");
        text += unreadable;
        if (r.Changed > 0 && r.TooMany) text += Loc.T(" · 일부는 너무 많이 고치려 해서 쓰지 않았다냥");
        if (r.Changed > 0 && r.Unread) text += Loc.T(" · 일부 답은 읽지 못했다냥");
        if (r.Rejected > 0) text += Loc.F($" · 못 쓰는 답 {r.Rejected}줄은 버렸다냥");
        if (r.Skipped > 0) text += Loc.F($" · 다른 언어로 번역된 {r.Skipped}장은 뺐다냥");
        if (r.Failures.Count > 0) text += Loc.F($" · 다시 식자하지 못한 장 {r.Failures.Count}: ") + string.Join(" / ", r.Failures.Take(3));
        // 고친 줄이 있으면 바로 보러 가게
        return new(r.TooMany || r.Unread || r.Failures.Count > 0 || r.Unreadable > 0 ? JobNoteKind.Look : JobNoteKind.Good, text, r.Changed > 0 ? JobNoteGo.Reviewed : JobNoteGo.None);
    }

    /// <summary>다시 식자한 결과물의 썸네일을 새로 읽음 (ViewPath가 결과물인 행만)</summary>
    private void RefreshThumbsAfterReletter()
    {
        foreach (var r in _rows)
            if (!string.Equals(r.ViewPath, r.Path, StringComparison.OrdinalIgnoreCase)) _ = LoadThumbAsync(r);
    }
}
