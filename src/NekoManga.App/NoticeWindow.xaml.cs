using System.Runtime.InteropServices;
using System.Windows;
using NekoManga.Core;

namespace NekoManga.App;

/// <summary>한 일의 끝을 알리는 창 — 위에 끝 상태, 아래에 경고들 (경고가 없으면 끝 상태만)</summary>
public partial class NoticeWindow
{
    private readonly string _all;

    /// <param name="title">창 이름</param>
    /// <param name="head">위의 굵은 글 (끝 상태)</param>
    /// <param name="lines">경고들 (비면 목록 칸이 없음)</param>
    public NoticeWindow(string title, string head, IReadOnlyList<string> lines)
    {
        InitializeComponent();
        UiText.Apply(this);
        Title = Bar.Title = title;
        TxtHead.Text = head;
        ListLines.ItemsSource = lines;
        if (lines.Count == 0) BoxLines.Visibility = Visibility.Collapsed;
        _all = string.Join(Environment.NewLine, lines.Prepend(head));
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>글 전부를 클립보드에 (다른 프로그램이 쥐고 있으면 단추의 글로 알림)</summary>
    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_all);
            BtnCopy.Content = Loc.T("복사했다냥");
        }
        catch (ExternalException) { BtnCopy.Content = Loc.T("복사하지 못했다냥"); }
    }
}
