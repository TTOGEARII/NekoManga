using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoManga.Core;
using NekoManga.Core.Runtime;
using Color = System.Windows.Media.Color;

namespace NekoManga.App;

/// <summary>추가 기능 카드의 '지금 쓸 수 있는지' 한 줄 — 표시(✓·⚠·…), 글, 모자란 것을 바로 고치는 단추</summary>
public sealed class FeatureLine : DockPanel
{
    private static readonly SolidColorBrush Ready = Frozen(0x30, 0xA4, 0x6C), Missing = Frozen(0xE5, 0x78, 0x0B);

    private readonly TextBlock _mark = new() { Width = 26, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Wpf.Ui.Controls.Button _fix = new() { Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(10, 0, 0, 0), FontSize = 12, Visibility = Visibility.Collapsed };
    private FeatureFix _way;

    public FeatureLine()
    {
        // 글은 상태가 바뀌거나 화면 언어를 바꿀 때마다 창이 다시 넣음
        UiText.SetKeep(_text, true);
        UiText.SetKeep(_fix, true);
        _text.SetResourceReference(TextBlock.ForegroundProperty, "NekoText");
        SetDock(_mark, Dock.Left);
        SetDock(_fix, Dock.Right);
        Children.Add(_mark);
        Children.Add(_fix);
        Children.Add(_text);
        _fix.Click += (_, _) => Fix?.Invoke(_way);
    }

    /// <summary>[로그인]·[번역 설정]·[구성요소]를 누름</summary>
    public event Action<FeatureFix>? Fix;

    /// <summary>지금 보이는 상태의 글 (하네스가 봄)</summary>
    public string Shown => $"{_mark.Text} {_text.Text}" + (_fix.Visibility == Visibility.Visible ? $" [{_fix.Content}]" : "");

    /// <summary>입력: 기능의 상태 / 기능: 줄을 그 상태로 바꿈</summary>
    public void Show(FeatureState state)
    {
        _way = state.Fix;
        _text.Text = state.Text;
        _mark.Text = state.Level switch { FeatureLevel.Ready => "✓", FeatureLevel.Checking => "…", _ => "⚠" };
        if (state.Level == FeatureLevel.Checking) _mark.SetResourceReference(TextBlock.ForegroundProperty, "NekoHint");
        else _mark.Foreground = state.Level == FeatureLevel.Ready ? Ready : Missing;
        _fix.Content = state.Fix switch
        {
            FeatureFix.Login => Loc.T("로그인"),
            FeatureFix.Translate => Loc.T("번역 설정으로"),
            FeatureFix.Components => Loc.T("구성요소로"),
            _ => "",
        };
        _fix.Visibility = state.Fix == FeatureFix.None ? Visibility.Collapsed : Visibility.Visible;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
