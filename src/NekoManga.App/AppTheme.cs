using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Pen = System.Windows.Media.Pen;
using Application = System.Windows.Application;

namespace NekoManga.App;

/// <summary>일본 흑백 만화풍 테마 (화이트 기본 / 다크 반전)</summary>
/// <remarks>
/// Apply마다 브러시 키를 새 인스턴스로 교체하니 XAML은 DynamicResource로만 받을 것
/// (리소스의 Freezable은 첫 조회 때 얼어서 StaticResource는 옛 색에 묶임)
/// </remarks>
public static class AppTheme
{
    // 종이 흰색 + 먹선 검정 (포인트는 색 대신 굵기·반전)
    private static readonly Dictionary<string, (Color Light, Color Dark)> Palette = new()
    {
        ["NekoBg"] = (C("#FFFFFF"), C("#111111")),
        ["NekoCard"] = (C("#FFFFFF"), C("#111111")),
        ["NekoCardHover"] = (C("#EFEFEF"), C("#242424")),
        ["NekoPink"] = (C("#111111"), C("#F5F5F5")),      // 액센트 = 먹색 (다크는 반전)
        ["NekoPinkSoft"] = (C("#111111"), C("#F5F5F5")),
        ["NekoLavender"] = (C("#111111"), C("#F5F5F5")),
        ["NekoText"] = (C("#111111"), C("#F5F5F5")),
        ["NekoHint"] = (C("#595959"), C("#A3A3A3")),
        ["NekoStroke"] = (C("#111111"), C("#F5F5F5")),    // 굵은 먹선 테두리
        ["NekoCanvas"] = (C("#E8E8E8"), C("#1A1A1A")),    // 이미지 뷰 바닥
    };

    private static readonly Dictionary<string, SolidColorBrush> Brushes = new();

    public static bool IsDark { get; private set; }

    /// <summary>지금 테마의 브러시 (Apply 이후 유효, 얼어 있음)</summary>
    /// <param name="key">팔레트 키</param>
    /// <returns>브러시 (전환 때 교체되니 들고 있지 말고 그릴 때마다 받을 것)</returns>
    /// <remarks>Window.Icon 같은 freezable 소비처는 SnapshotBrush를 쓸 것</remarks>
    public static Brush GetBrush(string key) => Brushes[key];

    /// <summary>현재 테마 색의 스냅샷 브러시 (얼려도 되는 사본)</summary>
    /// <param name="key">팔레트 키</param>
    /// <returns>새 브러시</returns>
    /// <remarks>Window.Icon에 라이브 브러시를 주면 얼어서 다음 테마 전환 때 앱이 죽음</remarks>
    public static SolidColorBrush SnapshotBrush(string key) => new(Brushes[key].Color);

    /// <summary>로고 리소스를 현재 테마 색 스냅샷으로 다시 만듦 (시작·테마 전환 때)</summary>
    public static void RefreshLogo() =>
        Application.Current.Resources["NekoLogo"] = new DrawingImage(
            LogoArt.Build(SnapshotBrush("NekoStroke"), SnapshotBrush("NekoBg")));

    /// <summary>#RRGGBB 글을 Color로 바꿈</summary>
    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>테마 색을 앱 리소스에 적용함 (시작 때 1번 + 전환 때마다)</summary>
    /// <param name="theme">"Light" 또는 "Dark"</param>
    public static void Apply(string theme)
    {
        IsDark = theme == "Dark";
        var res = Application.Current.Resources;

        foreach (var (key, colors) in Palette)
        {
            // 늘 새 인스턴스로 교체 (사전이 조회 때 얼려서 색만 바꿀 수 없음)
            var brush = new SolidColorBrush(IsDark ? colors.Dark : colors.Light);
            brush.Freeze();
            Brushes[key] = brush;
            res[key] = brush;
        }
        res["NekoBgColor"] = IsDark ? Palette["NekoBg"].Dark : Palette["NekoBg"].Light;

        // WPF-UI 컨트롤 테마 + 액센트도 같이 적용
        // 액센트를 먼저 바꾸고 테마 사전을 읽어야 함 (사전의 액센트 브러시는 읽는 순간의 색으로 만들어져,
        // 순서가 바뀌면 강조 버튼 배경이 전 테마 색으로 남아 글씨와 같은 색이 됨)
        var uiTheme = IsDark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light;
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(IsDark ? C("#F5F5F5") : C("#111111"), uiTheme);
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(uiTheme, Wpf.Ui.Controls.WindowBackdropType.None, false);
    }
}
