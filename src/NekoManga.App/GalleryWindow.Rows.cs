using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoManga.Core;
using NekoManga.Core.Gallery;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace NekoManga.App;

// 갤러리 창의 카드·상세·줄 (보기 모델) — 글은 여기서 짓고 창은 묶기만 함

/// <summary>목록의 카드 하나 = 작품 하나</summary>
internal sealed class GalleryCard(GalleryInfo info) : INotifyPropertyChanged
{
    private BitmapSource? _cover;
    private bool _selected, _picked;

    /// <summary>작품</summary>
    internal GalleryInfo Info { get; } = info;
    /// <summary>제목</summary>
    public string Title => GalleryTexts.TitleOf(Info);
    /// <summary>작가·언어·쪽 수</summary>
    public string Sub { get; } = GalleryTexts.SubOf(info);
    /// <summary>받기·번역 상태의 꼬리표 (없으면 빈 글)</summary>
    public string State { get; private set; } = "";
    /// <summary>상태 꼬리표가 있는지</summary>
    public bool HasState => State.Length > 0;
    /// <summary>상태 꼬리표의 색</summary>
    public Brush StateBrush { get; private set; } = GalleryTexts.Blue;
    /// <summary>한국어판이 있는지</summary>
    public bool HasKorean => Info.KoreanEdition != null;
    /// <summary>한국어판 꼬리표의 글 (템플릿 안의 글은 UiText가 못 바꿔서 카드가 줌)</summary>
    public string KoreanLabel => Loc.T("한국어판 있음");

    /// <summary>표지 (뒤에서 읽어 채움)</summary>
    public BitmapSource? Cover { get => _cover; set { _cover = value; Notify(nameof(Cover)); } }
    /// <summary>상세에 보이는 카드인지</summary>
    public bool Selected { get => _selected; set { if (_selected == value) return; _selected = value; Notify(nameof(Selected)); } }
    /// <summary>한 번에 받으려고 고른 카드인지</summary>
    public bool Picked { get => _picked; set { if (_picked == value) return; _picked = value; Notify(nameof(Picked)); } }
    /// <summary>고르기 칸의 도움말</summary>
    public string PickTip => Loc.T("여러 작품을 골라 한 번에 받을 수 있다냥 (Shift를 누르고 누르면 앞서 고른 것부터 여기까지)");

    /// <summary>입력: 줄의 작품·받은 작품 (없으면 null) / 기능: 상태 꼬리표를 맞춤</summary>
    internal void Show(GalleryJob? job, GalleryHeld? held)
    {
        (State, StateBrush) = GalleryTexts.CardState(job, held);
        foreach (var name in new[] { nameof(State), nameof(HasState), nameof(StateBrush) }) Notify(name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>상세의 한 묶음 (작가들·태그들 …)</summary>
/// <param name="Label">묶음의 이름</param>
/// <param name="Chips">누를 수 있는 글들</param>
internal sealed record GalleryFact(string Label, IReadOnlyList<GalleryChip> Chips);

/// <summary>상세에서 누를 수 있는 글 하나</summary>
/// <param name="Text">보이는 글</param>
/// <param name="Query">누르면 찾기 칸에 넣을 글 (작품을 여는 것이면 빈 글)</param>
/// <param name="OpenId">누르면 열 작품 번호 (찾는 것이면 null)</param>
/// <param name="Edge">테두리 색</param>
internal sealed record GalleryChip(string Text, string Query, int? OpenId, Brush Edge);

/// <summary>찾기 칸 아래에 뜨는 자동 완성의 한 줄</summary>
internal sealed class GallerySuggestRow(GallerySuggestion suggestion)
{
    private readonly (string Mark, Brush Edge, string Label) _kind = GalleryTexts.KindOf(suggestion.Name.Kind);

    /// <summary>고르면 넣을 것</summary>
    internal GallerySuggestion Suggestion { get; } = suggestion;
    /// <summary>이름 앞의 표시 (빼는 말이면 −, 성별이 있으면 ♀·♂)와 그 색</summary>
    public string Mark => (Suggestion.Text.StartsWith('-') ? "− " : "") + _kind.Mark;
    public Brush Edge => _kind.Edge;
    /// <summary>이름</summary>
    public string Name => Suggestion.Name.Name;
    /// <summary>오른쪽의 글 (종류 · 작품 수)</summary>
    public string Side => Suggestion.Name.Works > 0 ? $"{_kind.Label} · {Suggestion.Name.Works:N0}" : _kind.Label;
    /// <summary>숨길 태그를 고르는 자리에서 보이는 글</summary>
    public string Text => Mark + Name;
    /// <summary>지울 수 있는 줄이 아님 (저장한 말의 줄과 같은 틀을 씀)</summary>
    public bool CanDrop => false;
    public string? MarkTip => null;
    public string? DropTip => null;
}

/// <summary>빈 찾기 칸 아래에 뜨는 한 줄 = 저장했거나 최근에 찾은 말</summary>
internal sealed class GalleryPastRow(string text, bool saved)
{
    /// <summary>찾는 말</summary>
    internal string Text { get; } = text;
    /// <summary>저장한 말인지</summary>
    internal bool Saved { get; } = saved;
    /// <summary>앞의 별표(누르면 저장하거나 풂)와 그 색</summary>
    public string Mark => Saved ? "★ " : "☆ ";
    public Brush Edge => Saved ? GalleryTexts.Orange : GalleryTexts.Plain;
    public string Name => Text;
    public string Side => Saved ? Loc.T("저장함") : Loc.T("최근");
    public bool CanDrop => true;
    public string MarkTip => Saved ? Loc.T("저장을 푼다냥") : Loc.T("저장해 둔다냥");
    public string DropTip => Loc.T("이 줄을 지운다냥");
}

/// <summary>정해 둔 숨길 태그 하나 (누르면 풂)</summary>
internal sealed class GalleryHideRow(GalleryHide hide)
{
    private readonly (string Mark, Brush Edge, string Label) _kind = GalleryTexts.KindOf(hide.Kind ?? GalleryTermKind.Tag);

    internal GalleryHide Hide { get; } = hide;
    public string Text => $"{_kind.Mark}{(Hide.Kind is GalleryTermKind.Female or GalleryTermKind.Male ? Hide.Name : Hide.Text.Replace('_', ' '))}  ✕";
    public Brush Edge => _kind.Edge;
    public string Tip => Loc.T("누르면 다시 보이게 한다냥");
}

/// <summary>아래 줄의 한 줄 = 받거나 번역하는 작품 하나</summary>
internal sealed class GalleryJobRow(int id) : INotifyPropertyChanged
{
    private GalleryJob? _job;
    private bool _complete, _canView;

    /// <summary>작품 번호</summary>
    internal int Id { get; } = id;
    /// <summary>지금 상태</summary>
    internal GalleryJobState State => _job?.State ?? GalleryJobState.Waiting;
    /// <summary>제목</summary>
    public string Title => _job?.Title is { Length: > 0 } title ? title : Id.ToString(CultureInfo.InvariantCulture);
    /// <summary>상태 글 ("받는 중 12/30쪽" …)</summary>
    public string StateText => _job == null ? "" : GalleryTexts.JobState(_job, _complete);
    /// <summary>진행률 0~100</summary>
    public double Percent => _job?.Percent ?? 0;
    /// <summary>지금 받거나 번역하는 중인지 (막대를 보임)</summary>
    public bool IsRunning => State is GalleryJobState.Receiving or GalleryJobState.Translating;
    /// <summary>돌거나 차례를 기다리는지 ([멈추기]를 보임)</summary>
    public bool IsActive => _job?.Active == true;
    /// <summary>쉬는 작품인지 ([치우기]·[버리기]를 보임)</summary>
    public bool IsIdle => !IsActive;
    /// <summary>멈추라고 할 수 있는지 (이미 멈추는 중이 아님)</summary>
    public bool CanStop => _job is { Stopping: false };
    /// <summary>이어 할 수 있는지</summary>
    public bool CanContinue => _job?.CanContinue == true;
    /// <summary>받은 폴더가 있는지</summary>
    public bool HasFolder => _complete;
    /// <summary>결과를 볼 수 있는지 (번역된 쪽이 있고 번역이 쉬는 중)</summary>
    public bool CanView => _canView;
    /// <summary>둘째 줄의 글 (지금 걸음·까닭·알림)</summary>
    public string Detail => _job == null ? "" : State == GalleryJobState.Translating ? _job.Stage : string.Join("\n", _job.Error is { } error ? [error, .. _job.Notes] : _job.Notes);
    /// <summary>둘째 줄이 있는지</summary>
    public bool HasDetail => Detail.Length > 0;
    /// <summary>단추들의 글</summary>
    public string ViewLabel => Loc.T("결과 보기");
    public string FolderLabel => Loc.T("폴더 열기");
    public string StopLabel => _job is { Stopping: true } ? Loc.T("멈추는 중…") : Loc.T("멈추기");
    public string ContinueLabel => _job == null ? "" : GalleryTexts.ContinueLabel(_job, _complete);
    public string DiscardLabel => _complete ? Loc.T("치우기") : Loc.T("버리기");
    public string DiscardTip => _complete ? Loc.T("이 줄에서만 뺀다냥 — 받은 작품은 그대로다냥") : Loc.T("받다 만 쪽을 지우고 줄에서 뺀다냥");

    /// <summary>입력: 줄의 작품·받은 작품 (없으면 null)·번역이 도는 중인지 / 기능: 이 줄을 맞춤</summary>
    internal void Show(GalleryJob job, GalleryHeld? held, bool translating)
    {
        _job = job;
        _complete = held is { Complete: true };
        _canView = _complete && !translating && (held!.Translated || job.State is GalleryJobState.Done or GalleryJobState.Partial && job.PagesDone > 0);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));   // 전부 바뀐 것으로 알림
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>갤러리 창의 화면 글</summary>
internal static class GalleryTexts
{
    /// <summary>꼬리표·테두리 색: 진행(파랑)·끝(초록)·알림(주황)·여성 태그·남성 태그·그 밖</summary>
    internal static readonly Brush Blue = Frozen(0x5B, 0x7B, 0xE8), Green = Frozen(0x30, 0xA4, 0x6C), Orange = Frozen(0xD9, 0x7A, 0x1E),
        Female = Frozen(0xE5, 0x5C, 0x8A), Male = Frozen(0x4C, 0x8B, 0xE0), Plain = Frozen(0x8A, 0x84, 0x90);

    /// <summary>입력: 작품 / 반환: 보일 제목 (제목이 없으면 원제, 그것도 없으면 번호)</summary>
    internal static string TitleOf(GalleryInfo info) =>
        info.Title.Length > 0 ? info.Title : info.JapaneseTitle.Length > 0 ? info.JapaneseTitle : info.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>입력: 작품 / 반환: 카드 둘째 줄 (작가 · 언어 · 쪽 수)</summary>
    internal static string SubOf(GalleryInfo info)
    {
        var facts = Loc.F($"{LanguageOf(info.Language)} · {info.Pages.Count}쪽");
        return info.Artists.Concat(info.Groups).FirstOrDefault() is { } who ? $"{who} · {facts}" : facts;
    }

    /// <summary>입력: 작품 / 반환: 상세의 한 줄 (언어 · 종류 · 쪽 수 · 올라온 날 · 번호)</summary>
    internal static string FactsOf(GalleryInfo info) =>
        string.Join(" · ", new[] { LanguageOf(info.Language), TypeOf(info.Type), Loc.F($"{info.Pages.Count}쪽"), info.Date, info.Id.ToString(CultureInfo.InvariantCulture) }.Where(t => t.Length > 0));

    /// <summary>입력: 사이트의 언어 이름 / 반환: 화면 글 (모르는 언어는 사이트의 글 그대로)</summary>
    internal static string LanguageOf(string name) => name switch
    {
        "japanese" => Loc.T("일본어"),
        "chinese" => Loc.T("중국어"),
        "english" => Loc.T("영어"),
        "korean" => Loc.T("한국어"),
        "" => Loc.T("언어 모름"),
        _ => name,
    };

    /// <summary>입력: 사이트의 종류 이름 / 반환: 화면 글 (모르는 종류는 사이트의 글 그대로)</summary>
    private static string TypeOf(string name) => name switch
    {
        "doujinshi" => Loc.T("동인지"),
        "manga" => Loc.T("만화"),
        "artistcg" => Loc.T("작가 CG"),
        "gamecg" => Loc.T("게임 CG"),
        "imageset" => Loc.T("그림 모음"),
        _ => name,
    };

    /// <summary>입력: 찾는 말의 종류 / 반환: 이름 앞의 표시·테두리 색·종류의 이름</summary>
    internal static (string Mark, Brush Edge, string Label) KindOf(GalleryTermKind kind) => kind switch
    {
        GalleryTermKind.Female => ("♀ ", Female, Loc.T("태그")),
        GalleryTermKind.Male => ("♂ ", Male, Loc.T("태그")),
        GalleryTermKind.Tag => ("", Plain, Loc.T("태그")),
        GalleryTermKind.Artist => ("", Plain, Loc.T("작가")),
        GalleryTermKind.Group => ("", Plain, Loc.T("모임")),
        GalleryTermKind.Series => ("", Plain, Loc.T("시리즈")),
        GalleryTermKind.Character => ("", Plain, Loc.T("등장인물")),
        GalleryTermKind.Word => ("", Plain, Loc.T("낱말")),
        _ => ("", Plain, Loc.T("종류")),
    };

    /// <summary>입력: 작품 / 반환: 상세의 묶음들 (비는 묶음은 뺌)</summary>
    internal static IReadOnlyList<GalleryFact> FactsListOf(GalleryInfo info)
    {
        GalleryFact Names(string label, GalleryTermKind kind, IEnumerable<string> names) =>
            new(label, [.. names.Select(n => new GalleryChip(n, new GalleryTerm(kind, n, false).Text, null, Plain))]);
        GalleryChip TagChip(GalleryTag tag)
        {
            var kind = tag.Sex switch { GallerySex.Female => GalleryTermKind.Female, GallerySex.Male => GalleryTermKind.Male, _ => GalleryTermKind.Tag };
            var (mark, edge, _) = KindOf(kind);
            return new GalleryChip(mark + tag.Name, new GalleryTerm(kind, tag.Name, false).Text, null, edge);
        }
        return [.. new[]
        {
            Names(Loc.T("작가"), GalleryTermKind.Artist, info.Artists),
            Names(Loc.T("모임"), GalleryTermKind.Group, info.Groups),
            Names(Loc.T("시리즈"), GalleryTermKind.Series, info.Series),
            Names(Loc.T("등장인물"), GalleryTermKind.Character, info.Characters),
            new GalleryFact(Loc.T("태그"), [.. info.Tags.Select(TagChip)]),
            new GalleryFact(Loc.T("다른 언어판"), [.. info.Editions.Select(e => new GalleryChip($"{LanguageOf(e.Language)} ({e.Id})", "", e.Id, e.Language == "korean" ? Orange : Plain))]),
        }.Where(f => f.Chips.Count > 0)];
    }

    /// <summary>입력: 줄의 작품·받은 작품 (없으면 null) / 반환: 카드 꼬리표의 글과 색 (없으면 빈 글)</summary>
    internal static (string Text, Brush Brush) CardState(GalleryJob? job, GalleryHeld? held)
    {
        if (job is { Active: true }) return (JobState(job, held is { Complete: true }), Blue);
        if (held is { Complete: true, Translated: true }) return (Loc.T("번역됨"), Green);
        if (job is { State: GalleryJobState.Failed or GalleryJobState.Stopped or GalleryJobState.Partial }) return (JobState(job, held is { Complete: true }), Orange);
        return held is { Complete: true } ? (Loc.T("받음"), Green) : ("", Blue);
    }

    /// <summary>입력: 줄의 작품·다 받았는지 / 반환: 상태 글</summary>
    internal static string JobState(GalleryJob job, bool complete) => job.State switch
    {
        GalleryJobState.Waiting => Loc.T("받을 차례를 기다림"),
        GalleryJobState.Receiving => Loc.F($"받는 중 {job.PagesDone}/{job.PagesTotal}쪽"),
        GalleryJobState.Received => Loc.T("받음"),
        GalleryJobState.Queued => Loc.T("번역 차례를 기다림"),
        GalleryJobState.Translating => Loc.F($"번역 중 {job.PagesDone}/{job.PagesTotal}쪽"),
        GalleryJobState.Done => Loc.F($"번역 끝 · {job.PagesDone}쪽"),
        GalleryJobState.Partial => job.PagesDone == 0 ? Loc.T("번역하지 못함") : Loc.F($"일부만 번역됨 · {job.PagesDone}/{job.PagesTotal}쪽"),
        GalleryJobState.Stopped => complete ? Loc.T("번역을 멈춤") : Loc.F($"받다 멈춤 · {job.PagesDone}/{job.PagesTotal}쪽"),
        _ => complete ? Loc.T("번역하지 못함") : Loc.T("받지 못함"),
    };

    /// <summary>입력: 줄의 작품·다 받았는지 / 반환: 이어 하기 단추의 글</summary>
    internal static string ContinueLabel(GalleryJob job, bool complete) => job.State switch
    {
        GalleryJobState.Partial when job.PagesDone > 0 => Loc.T("남은 쪽 번역"),
        GalleryJobState.Failed or GalleryJobState.Partial => Loc.T("다시 하기"),
        _ => complete ? Loc.T("이어 번역") : Loc.T("이어 받기"),
    };

    private static Brush Frozen(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }
}
