using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using NekoManga.Core;
using Application = System.Windows.Application;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using ListView = System.Windows.Controls.ListView;
using TextBox = System.Windows.Controls.TextBox;

namespace NekoManga.App;

/// <summary>XAML에 적힌 한국어 글을 지금 화면 언어로 바꿈 (번역표에 있는 글만)</summary>
/// <remarks>
/// 요소에 직접 적힌 글 속성(DisplayProperties)만 봄 (스타일 Setter·템플릿이 넣는 글은 안 보임)
/// 코드가 넣는 글은 Loc.T/Loc.F나 Bind로 넣을 것 (언어가 바뀌면 원문에서 다시 번역함)
/// 속성 이름으로 한정함 (문자열 로컬 값을 전부 바꾸면 ComboBox.Text가 번역돼 선택이 풀림)
/// </remarks>
public static class UiText
{
    /// <summary>바꿔 놓은 자리의 (원문, 넣은 글) 기억 (지금 값이 넣은 글일 때만 원문에서 다시 번역)</summary>
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, (string Source, string Shown)>> Sources = new();
    /// <summary>Bind로 넣은 글을 짓는 함수들 (언어가 바뀌면 다시 불러 넣음)</summary>
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, Func<string>>> Makers = new();
    private static bool _hooked;

    /// <summary>true면 이 요소의 글은 번역 안 함 (언어 이름처럼 제 글 그대로 보여야 하는 것)</summary>
    public static readonly DependencyProperty KeepProperty =
        DependencyProperty.RegisterAttached("Keep", typeof(bool), typeof(UiText), new PropertyMetadata(false));
    /// <summary>Keep 값을 넣음</summary>
    public static void SetKeep(DependencyObject d, bool value) => d.SetValue(KeepProperty, value);
    /// <summary>Keep 값을 읽음</summary>
    public static bool GetKeep(DependencyObject d) => (bool)d.GetValue(KeepProperty);

    /// <summary>번역해 넣은 자리의 원문(한국어)을 찾음 (번역된 글을 자르지 않고 원문에서 다시 만들 때 씀)</summary>
    /// <param name="d">요소</param>
    /// <param name="p">글 속성</param>
    /// <returns>원문 (번역한 적 없거나 그 뒤 코드가 다른 글을 넣었으면 null)</returns>
    public static string? SourceOf(DependencyObject d, DependencyProperty p) =>
        Sources.TryGetValue(d, out var known) && known.TryGetValue(p, out var was) && d.ReadLocalValue(p) is string now && now == was.Shown ? was.Source : null;

    /// <summary>코드가 짓는 글을 언어가 바뀔 때 다시 지을 수 있게 넣음</summary>
    /// <param name="d">요소</param>
    /// <param name="p">글 속성</param>
    /// <param name="make">글을 짓는 함수 (지금 한 번 부르고 언어가 바뀔 때마다 다시 부름)</param>
    /// <remarks>
    /// 예: UiText.Bind(BtnUpdate, ContentProperty, () =&gt; Loc.F($"v{v} 업데이트!"))
    /// 그 속성에 글을 넣는 곳은 전부 Bind로 할 것: 직접 넣은 글은 다음 언어 전환 때 make의 글로 덮임
    /// </remarks>
    public static void Bind(DependencyObject d, DependencyProperty p, Func<string> make)
    {
        if (!Makers.TryGetValue(d, out var makers)) { makers = new(); Makers.Add(d, makers); }
        makers[p] = make;
        d.SetValue(p, make());
        if (Sources.TryGetValue(d, out var known)) known.Remove(p);   // 이 자리의 글은 이제 make가 맡음
    }

    /// <summary>언어 고르는 칸을 채우고 지금 언어를 고름 (한국어 / English / 日本語)</summary>
    /// <param name="cmb">언어 콤보</param>
    /// <remarks>이름을 각 언어로 적어 화면 언어를 못 읽어도 찾을 수 있음. 고르면 <see cref="ApplyPicked"/></remarks>
    public static void FillLanguagePicker(ComboBox cmb)
    {
        cmb.Items.Clear();
        foreach (var lang in Loc.Languages)
        {
            var item = new ComboBoxItem { Content = Loc.NativeName(lang), Tag = lang };
            SetKeep(item, true);
            cmb.Items.Add(item);
            if (lang == Loc.Lang) cmb.SelectedItem = item;
        }
    }

    /// <summary>칸에서 고른 언어를 설정에 적고 바로 적용함 (열린 창의 글도 바뀜)</summary>
    /// <param name="cmb">언어 콤보</param>
    /// <param name="save">false면 설정 파일에는 안 씀 (UI 확인용 데모 창)</param>
    /// <returns>언어가 바뀌었으면 true</returns>
    public static bool ApplyPicked(ComboBox cmb, bool save)
    {
        if ((cmb.SelectedItem as ComboBoxItem)?.Tag is not string lang || lang == Loc.Lang) return false;
        App.Settings.UiLanguage = lang;
        if (save) { try { App.Settings.Save(); } catch { /* 못 써도 이번 실행은 바뀜 (다음 저장 때 같이 적힘) */ } }
        Loc.SetLanguage(lang);
        return true;
    }

    /// <summary>앱 시작 때 한 번 부름 (언어를 정한 뒤, 창을 만들기 전)</summary>
    public static void Init()
    {
        if (_hooked) return;
        _hooked = true;
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(FrameworkContentElement), FrameworkContentElement.LoadedEvent, new RoutedEventHandler(OnLoaded), handledEventsToo: true);
        Loc.Changed += () =>
        {
            var d = Application.Current?.Dispatcher;
            if (d == null) return;
            if (d.CheckAccess()) RetranslateOpenWindows(); else d.InvokeAsync(RetranslateOpenWindows);
        };
    }

    /// <summary>요소가 화면에 올라올 때 그 요소의 글을 바꿈 (Loaded 클래스 처리기)</summary>
    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DependencyObject d) return;
        if (sender is Window w) SetLanguageOf(w);
        ApplyOne(d);
    }

    /// <summary>창(또는 그 일부)의 글을 지금 언어로 바꿈 (여러 번 불러도 됨)</summary>
    /// <param name="root">훑기 시작할 요소</param>
    /// <remarks>창 생성자에서 InitializeComponent() 바로 뒤에 부를 것</remarks>
    public static void Apply(DependencyObject root)
    {
        if (root is Window w) SetLanguageOf(w);
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (!seen.Add(d)) continue;
            ApplyOne(d);
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject c) stack.Push(c);
            if (d is Visual or System.Windows.Media.Media3D.Visual3D)
                for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++) stack.Push(VisualTreeHelper.GetChild(d, i));
            // 트리에 안 달린 것: 도움말·오른쪽 메뉴 요소, 목록의 열 머리 (GridViewColumn은 요소가 아님)
            if (d is FrameworkElement fe)
            {
                if (fe.ToolTip is DependencyObject tip) stack.Push(tip);
                if (fe.ContextMenu is { } menu) stack.Push(menu);
            }
            if (d is ListView { View: GridView gv })
                foreach (var col in gv.Columns) stack.Push(col);
            // 제목 줄의 머리 칸: 논리 트리에 없고 템플릿이 붙기 전엔 시각 트리에도 없음
            if (d is Wpf.Ui.Controls.TitleBar { Header: DependencyObject head }) stack.Push(head);
        }
    }

    /// <summary>언어가 바뀌었을 때 열린 창을 전부 다시 훑음 (바꿔 놓은 자리는 원문에서 다시 번역)</summary>
    public static void RetranslateOpenWindows()
    {
        if (Application.Current == null) return;
        foreach (Window w in Application.Current.Windows) Apply(w);
    }

    /// <summary>창의 글꼴 언어 표시(xml:lang)를 정함 (일본어일 때만 ja-JP를 걸고 아니면 지움)</summary>
    /// <remarks>한국어·영어에선 기본값 그대로 둘 것 (ko-KR을 걸면 글꼴 대체가 달라져 일본어 파일 이름·가오모지 글꼴이 바뀜)</remarks>
    private static void SetLanguageOf(Window w)
    {
        if (Loc.Lang == "ja")
        {
            if (w.Language.IetfLanguageTag != "ja-JP") w.Language = XmlLanguage.GetLanguage("ja-JP");
        }
        else if (w.ReadLocalValue(FrameworkElement.LanguageProperty) != DependencyProperty.UnsetValue) w.ClearValue(FrameworkElement.LanguageProperty);
    }

    /// <summary>요소 하나의 글을 지금 언어로 바꿈 (Bind로 넣은 글은 다시 짓고, 직접 적힌 글은 번역)</summary>
    private static void ApplyOne(DependencyObject d)
    {
        if (GetKeep(d)) return;
        // Bind로 넣은 글은 지금 언어로 다시 지음
        Makers.TryGetValue(d, out var makers);
        if (makers != null)
            foreach (var (property, make) in makers.ToArray())
            {
                var text = make();
                if (d.ReadLocalValue(property) as string != text) d.SetValue(property, text);
            }

        // 돌면서 바꾸면 열거가 깨져서 바꿀 것을 먼저 모음
        List<(DependencyProperty Property, string Value)>? found = null;
        var e = d.GetLocalValueEnumerator();
        while (e.MoveNext())
        {
            var entry = e.Current;
            // 글이 아니거나 빈 글, 읽기 전용, 번역 제외 속성은 건너뜀
            if (entry.Value is not string s || s.Length == 0 || entry.Property.ReadOnly || Skipped(d, entry.Property)) continue;
            if (makers != null && makers.ContainsKey(entry.Property)) continue;   // Bind로 넣은 자리는 위에서 처리함
            (found ??= []).Add((entry.Property, s));
        }
        if (found == null) return;

        Sources.TryGetValue(d, out var known);
        foreach (var (property, now) in found)
        {
            // 지금 값이 우리가 넣은 글이면 원문에서 다시 번역, 다른 글이면(코드가 넣음) 그 글을 원문으로 봄
            // 기억은 지우지 않음: 코드가 잠깐 다른 글을 보였다가 옛 이름표를 도로 넣어도 다시 번역할 수 있어야 함
            bool ours = known != null && known.TryGetValue(property, out var was) && was.Shown == now;
            string source = ours ? known![property].Source : now;
            if (!HasHangul(source)) continue;   // 한글이 없으면 번역할 것이 없음
            var shown = Loc.T(source);
            if (shown == now) continue;   // 번역해도 같으면 그대로
            d.SetValue(property, shown);
            if (shown == source) { known?.Remove(property); continue; }   // 한국어로 돌아왔으니 기억할 것 없음
            if (known == null) { known = new(); Sources.Add(d, known); }
            known[property] = (source, shown);
        }
    }

    /// <summary>화면에 글로 보이는 속성 이름 (PlaceholderText는 WPF-UI 입력 칸의 안내 글)</summary>
    /// <remarks>XAML에 새 종류의 글 속성을 쓰면 여기에 더할 것 (빠뜨리면 번역은 있는데 화면은 한국어로 남음)</remarks>
    private static readonly HashSet<string> DisplayProperties = ["Text", "Content", "ToolTip", "Header", "Title", "PlaceholderText"];

    /// <summary>이 속성을 번역에서 뺄지 정함 (글 속성이 아니거나 TextBox·ComboBox의 Text)</summary>
    /// <returns>빼야 하면 true</returns>
    private static bool Skipped(DependencyObject d, DependencyProperty p) =>
        !DisplayProperties.Contains(p.Name)
        || (p.Name == "Text" && d is System.Windows.Controls.Primitives.TextBoxBase or ComboBox);   // 사용자가 적거나 고른 글

    /// <summary>한글 음절·자모가 하나라도 있는지 (번역표의 열쇠는 한국어 글이라 없으면 찾아볼 것도 없음)</summary>
    /// <param name="s">검사할 글</param>
    /// <returns>있으면 true</returns>
    public static bool HasHangul(string s)
    {
        foreach (char c in s)
            if (c is (>= '가' and <= '힣') or (>= 'ㄱ' and <= 'ㅣ')) return true;
        return false;
    }
}
