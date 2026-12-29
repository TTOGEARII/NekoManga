using System.ComponentModel;
using System.IO;
using System.Windows;
using NekoManga.Core;
using NekoManga.Core.Pipeline;

namespace NekoManga.App;

/// <summary>검수가 고친 줄 하나의 행 — 지금 그려진 쪽(전·후)이 또렷함</summary>
public sealed class ReviewedRow(ReviewedLine line) : INotifyPropertyChanged
{
    private const double Faded = 0.5;
    private bool _restored;

    public ReviewedLine Line => line;
    public string Page => Path.GetFileNameWithoutExtension(line.OutPath);
    public string Source => line.Source;
    public string Before => line.Before;
    public string After => line.After;
    public string BeforeTag => Loc.T("전");
    public string AfterTag => Loc.T("후");
    public double BeforeOpacity => _restored ? 1 : Faded;
    public double AfterOpacity => _restored ? Faded : 1;
    public FontWeight BeforeWeight => _restored ? FontWeights.SemiBold : FontWeights.Normal;
    public FontWeight AfterWeight => _restored ? FontWeights.Normal : FontWeights.SemiBold;
    public string ButtonText => _restored ? Loc.T("고친 글로") : Loc.T("전의 글로");

    /// <summary>전의 글로 되돌려져 있는지</summary>
    public bool Restored
    {
        get => _restored;
        set
        {
            if (_restored == value) return;
            _restored = value;
            PropertyChanged?.Invoke(this, new(null));   // 모든 칸
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>화 전체 검수가 고친 줄을 화째로 보고, 줄마다 전의 글과 고친 글을 오감 (바꾸는 규칙은 Core ReviewedLines)</summary>
public partial class ReviewedWindow
{
    private readonly List<ReviewedRow> _lines;
    private readonly AppSettings _settings;
    private bool _busy, _closeWhenIdle;

    /// <summary>결과물이 바뀌었는지 (닫은 뒤 메인 창이 썸네일을 새로 읽게)</summary>
    public bool Changed { get; private set; }

    /// <param name="lines">보일 줄들 (비어 있지 않음)</param>
    /// <param name="settings">다시 식자할 설정 (사본)</param>
    public ReviewedWindow(IReadOnlyList<ReviewedLine> lines, AppSettings settings)
    {
        InitializeComponent();
        UiText.Apply(this);
        UiText.SetKeep(BtnAll, true);
        _settings = settings;
        _lines = [.. lines.Select(l => new ReviewedRow(l))];
        ListLines.ItemsSource = _lines;
        TxtStatus.Text = Loc.F($"고친 줄 {_lines.Count}개");
        ShowAll();
    }

    /// <summary>묶음 단추를 지금 상태에 맞춤 (하나라도 고친 글이면 모두 전의 글로)</summary>
    private void ShowAll() => BtnAll.Content = _lines.Any(r => !r.Restored) ? Loc.T("모두 전의 글로") : Loc.T("모두 고친 글로");

    private async void Row_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ReviewedRow row) await PutAsync([row], restore: !row.Restored);
    }

    private async void BtnAll_Click(object sender, RoutedEventArgs e)
    {
        bool restore = _lines.Any(r => !r.Restored);
        await PutAsync([.. _lines.Where(r => r.Restored != restore)], restore);
    }

    /// <summary>줄들을 바꾸고 그 장들을 다시 식자함 (뒤에서 돌고, 그동안 단추를 막음)</summary>
    private async Task PutAsync(IReadOnlyList<ReviewedRow> rows, bool restore)
    {
        if (_busy || rows.Count == 0) return;
        _busy = true;
        ListLines.IsEnabled = BtnAll.IsEnabled = false;
        TxtStatus.Text = Loc.T("다시 식자하는 중이다냥…");
        string said;
        try
        {
            var lines = rows.Select(r => r.Line).ToList();
            int n = await Task.Run(() => ReviewedLines.Put(lines, restore, _settings));
            Changed |= n > 0;
            said = n < rows.Count ? Loc.F($"{n}줄을 바꿨다냥 — 그사이 고친 줄 {rows.Count - n}개는 그대로 뒀다냥")
                : restore ? Loc.F($"{n}줄을 전의 글로 되돌렸다냥") : Loc.F($"{n}줄을 고친 글로 바꿨다냥");
        }
        catch (Exception ex)
        {
            Changed = true;   // 여러 장 가운데 앞 장은 바뀌었을 수 있음
            said = Loc.T("바꾸지 못했다냥: ") + ex.Message;
        }
        // 화면은 파일의 지금 글에 맞춤 (일부만 됐을 수 있음)
        var now = await Task.Run(() => _lines.Select(r => r.Line.OutPath).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p => p, Read, StringComparer.OrdinalIgnoreCase));
        foreach (var row in _lines)
            if (now[row.Line.OutPath] is { } sc) row.Restored = row.Line.IsRestoredIn(sc);
        _busy = false;
        ListLines.IsEnabled = BtnAll.IsEnabled = true;
        TxtStatus.Text = said;
        ShowAll();
        if (_closeWhenIdle) Close();
    }

    private static LetterSidecar? Read(string outPath)
    {
        try { return LetterSidecar.Load(outPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>다시 식자하는 중이면 끝난 뒤 닫음 (메인 창이 결과물을 너무 일찍 읽지 않게)</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_busy) return;
        e.Cancel = true;
        _closeWhenIdle = true;
    }
}
