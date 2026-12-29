using System.Windows;
using System.Windows.Media;
using NekoManga.Core;
using NekoManga.Core.Pipeline;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace NekoManga.App;

/// <summary>요약 띠의 한 줄</summary>
public sealed class SummaryRow(JobNote note)
{
    private static readonly Brush Good = Frozen(0x30, 0xA4, 0x6C), Info = Frozen(0x8B, 0x8D, 0x98), Look = Frozen(0xE5, 0x78, 0x0B);

    public JobNote Note => note;
    public string Text => note.Text;
    public string Mark => note.Kind switch { JobNoteKind.Good => "✓", JobNoteKind.Look => "⚠", _ => "·" };
    public Brush MarkBrush => note.Kind switch { JobNoteKind.Good => Good, JobNoteKind.Look => Look, _ => Info };
    public string GoText => note.Go switch
    {
        JobNoteGo.Page => Loc.T("그 장으로"),
        JobNoteGo.Sounds => Loc.T("🔊 열기"),
        JobNoteGo.TranslateSettings or JobNoteGo.FeatureSettings => Loc.T("설정 열기"),
        JobNoteGo.Redrawn => Loc.T("골라 보기"),
        JobNoteGo.Reviewed => Loc.T("고친 줄 보기"),
        _ => "",
    };
    public Visibility GoVisible => note.Go == JobNoteGo.None ? Visibility.Collapsed : Visibility.Visible;

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

// 작업 끝 요약 — 목록 위의 띠에 무엇이 됐고 무엇이 왜 안 됐는지 보임 (글을 짓는 규칙은 Core JobSummary)
public partial class MainWindow
{
    private int _summaryGen;
    /// <summary>닫을지 묻는 동안 끝난 작업의 요약 (안 닫기로 하면 보임)</summary>
    private IReadOnlyList<JobNote>? _heldSummary;

    /// <summary>입력: 끝난 러너 / 반환: 번역기 요약·가린 원본 언어·다시 그린 글자 자리의 줄</summary>
    private static IEnumerable<JobNote> RunnerNotes(PipelineRunner runner)
    {
        // 고른 대로 안 된 것이 있으면 설정으로 갈 수 있게
        if (runner.TranslatorNote is { } said)
            yield return !runner.TranslatorNoteLook ? new(JobNoteKind.Good, said)
                : new(JobNoteKind.Look, said, runner.TranslatorNoteAtChatGpt ? JobNoteGo.FeatureSettings : JobNoteGo.TranslateSettings);
        if (runner.SourceNote is { } source) yield return new(JobNoteKind.Info, source);
        if (runner.RedrawnSpots > 0)
            yield return runner.RedrawnFiles is [var first, ..]
                ? new(JobNoteKind.Good, Loc.F($"글자 지운 자리 {runner.RedrawnSpots}곳을 SDXL로 다시 그렸다냥 — 마음에 안 드는 곳은 결과 창의 손질 탭에서 지운 그대로로 바꿀 수 있다냥"), JobNoteGo.Redrawn, first)
                : new(JobNoteKind.Good, Loc.F($"글자 지운 자리 {runner.RedrawnSpots}곳을 SDXL로 다시 그렸다냥"));
    }

    /// <summary>입력: 기능마다의 줄, 작업에 든 장 / 기능: 장 이야기를 앞에 붙여 요약 띠로 보임</summary>
    private void ShowSummary(IEnumerable<JobNote> notes, IReadOnlyList<FileRow> rows)
    {
        List<JobNote> all = [.. JobSummary.Pages([.. rows.Select(r => new JobPage(r.Path, r.Done, r.Error, r.Warning, r.Untranslated))]), .. notes];
        ShowNotes(all);
        if (SfxKindsOn) AddSoundsWaiting(all);
    }

    /// <summary>요약 띠에 줄들을 보임 (별일 없이 끝났으면 안 보임, 닫을지 묻는 중이면 답을 보고)</summary>
    private void ShowNotes(IReadOnlyList<JobNote> all)
    {
        if (_closeAfterStop || !JobSummary.Worth(all)) return;
        if (_closeAsking) { _heldSummary = all; return; }
        ListSummary.ItemsSource = all.Select(n => new SummaryRow(n)).ToList();
        BoxSummary.Visibility = Visibility.Visible;
    }

    /// <summary>닫을지 묻기가 끝남 — 안 닫기로 했으면 그동안 끝난 작업의 요약을 보임</summary>
    private void ReleaseHeldSummary(bool closing)
    {
        var held = _heldSummary;
        _heldSummary = null;
        if (!closing && held != null) ShowNotes(held);
    }

    /// <summary>효과음을 창에서 골라 번역하는 방식이면 남은 후보 수를 세어 덧붙임 (다음에 할 일이 거기 있음)</summary>
    private async void AddSoundsWaiting(List<JobNote> all)
    {
        int gen = ++_summaryGen;
        var pages = SfxPages();
        var settings = App.Settings;
        int waiting;
        try { waiting = await Task.Run(() => CountLauncher(pages, true, settings).Pending); }
        catch (Exception) { return; }   // 못 세면 안 알림 (🔊 단추는 그대로)
        // 그사이 새 작업을 시작했거나 띠를 닫았으면 안 덧붙임
        if (waiting == 0 || gen != _summaryGen) return;
        ShowNotes([.. all, new(JobNoteKind.Info, Loc.F($"효과음·글 후보 {waiting}개가 남아 있다냥 — 🔊 창에서 골라 번역할 수 있다냥"), JobNoteGo.Sounds)]);
    }

    /// <summary>요약 띠를 거둠 (닫기 단추·새 작업·목록이나 언어가 바뀜 — 남아 있으면 지난 이야기임)</summary>
    private void HideSummary()
    {
        _summaryGen++;
        _heldSummary = null;
        BoxSummary.Visibility = Visibility.Collapsed;
        ListSummary.ItemsSource = null;
    }

    private void BtnSummaryClose_Click(object sender, RoutedEventArgs e) => HideSummary();

    /// <summary>줄의 단추 — 그 장을 고르거나, 결과 창·고친 줄 창·🔊 창·설정의 그 탭을 엶</summary>
    private void SummaryGo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SummaryRow { Note: var note }) return;
        switch (note.Go)
        {
            case JobNoteGo.Page:
                if (_rows.FirstOrDefault(r => string.Equals(r.Path, note.Page, StringComparison.OrdinalIgnoreCase)) is not { } row) return;
                FileList.SelectedItem = row;
                FileList.ScrollIntoView(row);
                break;
            case JobNoteGo.Redrawn:
                OpenResultFor(_rows.FirstOrDefault(r => string.Equals(r.Path, note.Page, StringComparison.OrdinalIgnoreCase)), onRetouch: true);
                break;
            case JobNoteGo.Reviewed:
                Reviewed_Click(sender, e);
                break;
            case JobNoteGo.Sounds:
                BtnSfx_Click(sender, e);
                break;
            case JobNoteGo.TranslateSettings:
                OpenSettings(SettingsWindow.TranslateTab);
                break;
            case JobNoteGo.FeatureSettings:
                OpenSettings(SettingsWindow.FeaturesTab);
                break;
        }
    }
}
