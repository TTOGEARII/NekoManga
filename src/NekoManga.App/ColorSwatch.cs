using System.Windows;
using System.Windows.Media;
using Border = System.Windows.Controls.Border;      // UseWindowsForms와 이름이 겹쳐 WPF 쪽으로 고정
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using TextBox = System.Windows.Controls.TextBox;

namespace NekoManga.App;

/// <summary>색 칸(#RRGGBB TextBox) 옆의 색 조각 (누르면 색 고르기 창을 띄워 칸에 적음)</summary>
/// <remarks>UseWindowsForms와 Brush·Color가 겹쳐 WPF 쪽을 using으로 두고 WinForms는 전체 이름을 씀</remarks>
internal static class ColorSwatch
{
    /// <summary>"#RRGGBB" 글(# 생략 가능)을 색으로 바꿈</summary>
    /// <param name="text">색 글</param>
    /// <param name="color">결과 색 (실패하면 검정)</param>
    /// <returns>색 글이면 true (빈 글·auto 등은 false)</returns>
    public static bool TryParse(string? text, out Color color)
    {
        color = Colors.Black;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        if (!t.StartsWith('#')) t = "#" + t;
        if (t.Length != 7 || !t[1..].All(Uri.IsHexDigit)) return false;
        color = Color.FromRgb(Convert.ToByte(t[1..3], 16), Convert.ToByte(t[3..5], 16), Convert.ToByte(t[5..7], 16));
        return true;
    }

    /// <summary>색 고르기 창을 띄워 고른 색을 칸에 #RRGGBB로 적음 (취소하면 그대로)</summary>
    /// <param name="owner">창의 주인</param>
    /// <param name="box">색 칸 (지금 색에서 시작, 색이 아니면 검정)</param>
    public static void Pick(Window owner, TextBox box)
    {
        using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
        var cur = TryParse(box.Text, out var c) ? c : Colors.Black;
        dlg.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
        var handle = new System.Windows.Forms.NativeWindow();
        handle.AssignHandle(new System.Windows.Interop.WindowInteropHelper(owner).Handle);
        try
        {
            if (dlg.ShowDialog(handle) == System.Windows.Forms.DialogResult.OK)
                box.Text = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
        }
        finally { handle.ReleaseHandle(); }
    }

    /// <summary>조각을 칸의 색으로 칠함 (빈 칸이나 색이 아닌 글이면 비움)</summary>
    public static void Paint(Border swatch, TextBox box) =>
        swatch.Background = TryParse(box.Text, out var c) ? new SolidColorBrush(c) : Brushes.Transparent;
}
