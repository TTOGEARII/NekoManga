using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Path = System.IO.Path;

namespace NekoManga.App;

// 작가 폴더 창의 줄·묶음 (보기 모델) — 글은 여기서 짓고 창은 묶기만 함

/// <summary>목록의 줄 하나 = 작품 하나</summary>
internal sealed class ArtistBookRow : INotifyPropertyChanged
{
    /// <summary>까닭 꼬리표의 색: 알림(주황) · 보통(파랑)</summary>
    private static readonly Brush WarnBrush = Frozen(Color.FromRgb(0xD9, 0x7A, 0x1E)), InfoBrush = Frozen(Color.FromRgb(0x5B, 0x7B, 0xE8));

    private bool _move;
    private BitmapSource? _thumb;
    private string _note;
    private Brush _noteBrush;
    private string _edition = "";
    private string? _editionTip;
    private bool _translate;

    /// <summary>입력: 찾기가 낸 줄 / 기능: 화면 글을 짓고 옮김 체크의 기본값을 정함 (옮기는 줄은 켬)</summary>
    internal ArtistBookRow(SortItem item)
    {
        Item = item;
        _move = item.Moves;
        Sub = ArtistTexts.SubOf(item);
        _note = ArtistTexts.NoteOf(item);
        Language = BookQueue.LanguageOf(item);
        _translate = CanTranslate && item.Edition == null;
        _noteBrush = item.Note is SortNote.FixedZone or SortNote.None ? InfoBrush : WarnBrush;
    }

    /// <summary>찾기가 낸 줄</summary>
    internal SortItem Item { get; }
    /// <summary>작품 폴더의 이름</summary>
    public string Name => Item.Book.Name;
    /// <summary>작품 폴더의 전체 경로 (툴팁)</summary>
    public string Path => Item.Book.Path;
    /// <summary>쪽 수와 지금 자리</summary>
    public string Sub { get; }
    /// <summary>옮길 수 있는 줄인지 (체크 칸을 켬)</summary>
    public bool CanMove => Item.Moves;
    /// <summary>체크 칸의 글 (템플릿 안의 글은 UiText가 못 바꿔서 줄이 줌)</summary>
    public string MoveLabel => Loc.T("옮김");
    /// <summary>번역 줄에서 돌 언어 (줄에 못 드는 작품이면 null)</summary>
    internal BookLanguage? Language { get; }
    /// <summary>번역 줄이 받는 쪽 수</summary>
    internal int TranslatePages => Item.Book.Pages.Count(p => ImgIo.IsImageFile(p.Name));
    /// <summary>번역 줄에 들 수 있는 줄인지 (번역 체크 칸을 켬)</summary>
    public bool CanTranslate => Language != null;
    /// <summary>번역 체크 칸의 글</summary>
    public string TranslateLabel => Loc.T("번역");
    /// <summary>번역할지 (사용자가 체크로 바꿈 — 번역된 판이 있거나 같은 작품의 다른 벌이 번역되거나 이미 번역됐으면 꺼진 채로 뜸)</summary>
    public bool Translate
    {
        get => _translate;
        set { if (_translate == value) return; _translate = value; Notify(nameof(Translate)); }
    }
    /// <summary>까닭 꼬리표가 있는지</summary>
    public bool HasNote => _note.Length > 0;
    /// <summary>까닭 꼬리표의 글 (옮기지 않는 까닭·못 옮긴 까닭)</summary>
    public string Note => _note;
    /// <summary>까닭 꼬리표의 색</summary>
    public Brush NoteBrush => _noteBrush;
    /// <summary>번역된 판·같은 작품 꼬리표가 있는지</summary>
    public bool HasEdition => _edition.Length > 0;
    /// <summary>번역된 판·같은 작품 꼬리표의 글 ('한국어판 있음: …'·'같은 작품: …'·'이미 번역됨')</summary>
    public string Edition => _edition;
    /// <summary>그 꼬리표의 도움말 (근거가 된 작품의 경로)</summary>
    public string? EditionTip => _editionTip;

    /// <summary>옮길지 (사용자가 체크로 바꿈)</summary>
    public bool Move
    {
        get => _move;
        set { if (_move == value) return; _move = value; Notify(nameof(Move)); }
    }

    /// <summary>첫 쪽 그림 (뒤에서 읽어 채움)</summary>
    public BitmapSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; Notify(nameof(Thumb)); }
    }

    /// <summary>입력: 찾기가 붙인 번역된 판·같은 작품 꼬리표 (없으면 null) / 기능: 줄의 둘째 꼬리표를 채움</summary>
    internal void ShowEdition(EditionNote? note)
    {
        _edition = ArtistTexts.EditionOf(note, Item.Book.Artist);
        _editionTip = note?.Other;
        // 꼬리표가 붙은 줄은 번역 체크를 풀어 둠 (사용자가 켜면 번역함)
        if (note != null && note.Kind != EditionKind.None) Translate = false;
        Notify(nameof(Edition));
        Notify(nameof(EditionTip));
        Notify(nameof(HasEdition));
    }

    /// <summary>입력: 못 옮긴 까닭 / 기능: 꼬리표를 그 까닭으로 바꿈</summary>
    internal void Fail(string reason)
    {
        _note = reason;
        _noteBrush = WarnBrush;
        Notify(nameof(Note));
        Notify(nameof(NoteBrush));
        Notify(nameof(HasNote));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

/// <summary>목록의 묶음 하나 (언어마다, 그리고 그대로 두는 작품)</summary>
internal sealed class ArtistGroupRow(string key) : INotifyPropertyChanged
{
    private bool _open = key is ArtistTexts.Japanese or ArtistTexts.Chinese or ArtistTexts.Leave;   // 손댈 일이 적은 묶음(한국어·영어)은 접어 둠
    private string _title = "", _detail = "";

    /// <summary>묶음의 열쇠 (ArtistTexts의 상수)</summary>
    internal string Key { get; } = key;
    /// <summary>이 묶음의 줄</summary>
    public ObservableCollection<ArtistBookRow> Rows { get; } = [];
    /// <summary>머리의 글 ("일본어 · 9권")</summary>
    public string Title { get => _title; private set { _title = value; Notify(nameof(Title)); } }
    /// <summary>머리 오른쪽의 글 (옮길 자리와 수)</summary>
    public string Detail { get => _detail; private set { _detail = value; Notify(nameof(Detail)); } }
    /// <summary>펼쳤는지</summary>
    public bool Open { get => _open; set { if (_open == value) return; _open = value; Notify(nameof(Open)); } }

    /// <summary>줄이 바뀐 뒤 머리의 글을 다시 지음</summary>
    internal void Refresh()
    {
        Title = ArtistTexts.GroupTitle(Key, Rows.Count);
        Detail = ArtistTexts.GroupDetail(Key, Rows.Count(r => r.CanMove && r.Move), Rows.Count(r => r.CanTranslate && r.Translate));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>번역 줄(③)의 줄 하나 = 작품 하나</summary>
internal sealed class ArtistRunRow(QueueBook book) : INotifyPropertyChanged
{
    private string _state = Loc.T("대기"), _stage = "", _notes = "";
    private double _percent;
    private bool _idle;

    /// <summary>줄의 작품</summary>
    internal QueueBook Book { get; } = book;
    /// <summary>지금 상태</summary>
    internal BookRunState State { get; private set; } = BookRunState.Waiting;
    /// <summary>끝났으면 그 결과</summary>
    internal BookRunResult? Result { get; private set; }
    /// <summary>작품 폴더의 이름</summary>
    public string Name => Book.Book.Name;
    /// <summary>작품 폴더의 전체 경로 (툴팁)</summary>
    public string Path => Book.Book.Path;
    /// <summary>상태 글 ("번역 중 12/20쪽"·"완료 · 20쪽" …)</summary>
    public string StateText => _state;
    /// <summary>지금 걸음의 글</summary>
    public string Stage => _stage;
    /// <summary>이 작품의 진행률 0~100</summary>
    public double Percent => _percent;
    /// <summary>이 작품의 알림·경고 (줄마다 한 줄)</summary>
    public string Notes => _notes;
    /// <summary>알림이 있는지</summary>
    public bool HasNotes => _notes.Length > 0;
    /// <summary>도는 중인지 (걸음 글과 막대를 보임)</summary>
    public bool IsRunning => State == BookRunState.Running;
    /// <summary>결과를 볼 수 있는지 (번역까지 끝난 쪽이 있고 줄이 쉬는 중 — 도는 동안은 결과 창이 같은 엔진을 다툼)</summary>
    public bool CanView => _idle && Result is { Translated: > 0 };
    /// <summary>단추의 글</summary>
    public string ViewLabel => Loc.T("결과 보기");
    /// <summary>단추의 글</summary>
    public string FolderLabel => Loc.T("폴더 열기");

    /// <summary>입력: 줄의 진행 보고·줄이 끝났는지 / 기능: 이 줄의 상태·진행·알림을 맞춤</summary>
    internal void Update(QueueProgress p, bool ended = false)
    {
        State = p.State;
        Result = p.Result ?? Result;
        _idle = ended;
        _state = ArtistTexts.RunState(p, ended);
        _stage = p.State == BookRunState.Running ? p.Stage : "";
        _percent = p.Percent;
        if (p.Result != null) _notes = string.Join("\n", p.Result.Error is { } error ? [error, .. p.Result.Notes] : p.Result.Notes);
        foreach (var name in new[] { nameof(StateText), nameof(Stage), nameof(Percent), nameof(Notes), nameof(HasNotes), nameof(IsRunning), nameof(CanView) }) Notify(name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>최근에 고른 폴더의 줄</summary>
/// <param name="Status">지난 번역 줄의 상태 글 (없으면 빈 글)</param>
internal sealed record ArtistRecentRow(string Name, string Path, string Status = "")
{
    /// <summary>지난 번역 줄의 상태가 있는지</summary>
    public bool HasStatus => Status.Length > 0;
    /// <summary>단추의 글 (템플릿 안의 글은 UiText가 못 바꿔서 줄이 줌)</summary>
    public string AgainLabel => Loc.T("다시 살펴보기");
}

/// <summary>작가 폴더 창의 화면 글 — 묶음·줄·꼬리표</summary>
internal static class ArtistTexts
{
    /// <summary>묶음의 열쇠 (보이는 차례)</summary>
    internal const string Japanese = "ja", Chinese = "zh", Korean = "ko", English = "en", Leave = "leave";   // loc:none
    /// <summary>묶음이 보이는 차례</summary>
    internal static readonly string[] Order = [Japanese, Chinese, Korean, English, Leave];

    /// <summary>입력: 설정 / 반환: 이번 번역이 어떤 설정으로 도는지 (고정 출력 폴더를 쓰는 사용자에게는 한 줄 더)</summary>
    internal static string JobLine(AppSettings s)
    {
        string translator = s.TranslateMode switch
        {
            "Local" => "Ollama",        // loc:none
            "Paid" => s.PaidEngine,     // loc:none
            _ => Loc.T("무료 번역기"),
        };
        if (s.TranslateDialogueChatGpt) translator = Loc.F($"ChatGPT + {translator}");
        static string OnOff(bool on) => on ? Loc.T("켬") : Loc.T("끔");
        var lines = new List<string>
        {
            Loc.F($"이번 번역: 번역기 {translator} · 검열 제거 {OnOff(s.EnableDecensor)} · 채색 {OnOff(s.EnableAutoColor)} · 제목 자동 번역 {OnOff(s.TitleAutoTranslate)} · 화 전체 검수 {OnOff(s.TranslateChapterReview)}"),
            Loc.T("· 스위치와 번역기는 메인 창과 설정에서 바꾼다냥. 무검열 작품은 검열 제거를 건너뛴다냥"),
        };
        if (s.OutputRoot.Trim().Length > 0) lines.Add(Loc.T("· 고정 출력 폴더는 여기서 안 쓴다냥 — 결과는 작품 폴더 안의 _neko 폴더에 생긴다냥"));
        return string.Join("\n", lines);
    }

    /// <summary>입력: 번역 줄의 기록에 끝난 작품 수·덜 끝난 작품 수 / 반환: 최근 폴더 줄의 상태 글 (기록이 없으면 빈 글)</summary>
    internal static string RecentStatus((int Done, int Unfinished) recorded) =>
        recorded is (0, 0) ? ""
        : recorded.Unfinished > 0 ? Loc.F($"지난 번역: {recorded.Done}권 끝남 · {recorded.Unfinished}권 덜 끝남")
        : Loc.F($"지난 번역: {recorded.Done}권 끝남");

    /// <summary>입력: 번역 줄의 진행 보고·줄이 끝났는지 / 반환: 그 작품의 상태 글</summary>
    internal static string RunState(QueueProgress p, bool ended = false) => p.State switch
    {
        BookRunState.Running => Loc.F($"번역 중 {p.PagesDone}/{p.PagesTotal}쪽"),
        BookRunState.Done => Loc.F($"완료 · {p.Result?.Translated ?? 0}쪽"),
        BookRunState.Partial => Loc.F($"일부만 됨 · {p.Result?.Translated ?? 0}/{p.Result?.Pages ?? 0}쪽"),
        BookRunState.Skipped => Loc.T("건너뜀"),
        BookRunState.Stopped => Loc.F($"멈춤 · {p.Result?.Translated ?? 0}쪽까지 됨"),
        BookRunState.Failed => Loc.T("오류로 멈춤"),
        // 줄이 끝났는데 차례가 안 온 작품
        _ => ended ? Loc.T("돌지 않음") : Loc.T("대기"),
    };

    /// <summary>입력: 번역된 판·같은 작품 꼬리표·작가 폴더 / 반환: 꼬리표의 글 (없으면 빈 글 — 근거가 된 작품은 작가 폴더 아래의 경로로 적음)</summary>
    internal static string EditionOf(EditionNote? note, string artist)
    {
        string other = note?.Other is { } path ? System.IO.Path.GetRelativePath(artist, path) : "";
        return note?.Kind switch
        {
            EditionKind.HasTranslation => Loc.F($"한국어판 있음: {other}"),
            EditionKind.SameWork => Loc.F($"같은 작품: {other}"),
            EditionKind.Translated => Loc.T("이미 번역됨"),
            _ => "",
        };
    }

    /// <summary>입력: 줄 / 반환: 든 묶음의 열쇠 (옮기지 않고 두는 줄은 '그대로 두는 작품', 나머지는 읽은 언어)</summary>
    internal static string GroupOf(SortItem item) => item.Action == SortAction.Leave ? Leave : item.Verdict.Language switch
    {
        BookLanguage.Japanese => Japanese,
        BookLanguage.Chinese => Chinese,
        BookLanguage.Korean => Korean,
        BookLanguage.English => English,
        _ => Leave,
    };

    /// <summary>입력: 묶음의 열쇠·줄 수 / 반환: 머리의 글</summary>
    internal static string GroupTitle(string key, int count) => key switch
    {
        Japanese => Loc.F($"일본어 · {count}권"),
        Chinese => Loc.F($"중국어 · {count}권"),
        Korean => Loc.F($"한국어 · {count}권"),
        English => Loc.F($"영어 · {count}권"),
        _ => Loc.F($"그대로 두는 작품 · {count}권"),
    };

    /// <summary>입력: 묶음의 열쇠·옮기기로 체크한 수 / 반환: 머리 오른쪽의 글 (옮길 자리)</summary>
    internal static string GroupDetail(string key, int moving, int translating)
    {
        // 디스크의 폴더 이름은 번역하지 않음
        string? folder = key switch
        {
            Japanese => Path.Combine(ArtistNames.Raw, ArtistNames.Japanese),
            Chinese => Path.Combine(ArtistNames.Raw, ArtistNames.Chinese),
            English => Path.Combine(ArtistNames.Raw, ArtistNames.English),
            Korean => ArtistNames.Translated[0],
            _ => null,
        };
        if (folder == null) return translating > 0 ? Loc.F($"옮기지 않는다냥 · 번역할 작품 {translating}권") : Loc.T("옮기지 않는다냥");
        return key == English ? Loc.F($"→ {folder} · 옮길 작품 {moving}권 · 번역은 못 하는 언어")
            : key is Japanese or Chinese ? Loc.F($"→ {folder} · 옮길 작품 {moving}권 · 번역할 작품 {translating}권")
            : Loc.F($"→ {folder} · 옮길 작품 {moving}권");
    }

    /// <summary>입력: 줄 / 반환: 쪽 수와 지금 자리</summary>
    internal static string SubOf(SortItem item)
    {
        var book = item.Book;
        int pages = book.Pages.Count;
        var parent = Path.GetDirectoryName(book.RelativePath) ?? "";
        if (book.Zone == ArtistZone.Loose)
            return parent.Length == 0 ? Loc.F($"{pages}쪽 · 작가 폴더 바로 아래") : Loc.F($"{pages}쪽 · {parent} 안");
        // 자리 폴더 안: 폴더 이름 그대로 보임
        var where = Path.Combine(Path.GetFileName(book.ZoneRoot), parent);
        return item.Action == SortAction.Stay ? Loc.F($"{pages}쪽 · {where} (제자리)") : Loc.F($"{pages}쪽 · {where}");
    }

    /// <summary>입력: 줄 / 반환: 옮기지 않는 까닭의 꼬리표 글 (없으면 빈 글)</summary>
    internal static string NoteOf(SortItem item) => item.Note switch
    {
        SortNote.Unsure when item.PagesFailed > 0 => Loc.T("확인 필요 — 못 읽은 쪽이 있다냥"),
        SortNote.Unsure when item.Verdict.Language == BookLanguage.Unknown => Loc.T("확인 필요 — 글을 충분히 못 읽었다냥"),
        SortNote.Unsure => Loc.T("확인 필요 — 언어가 섞여 있다냥"),
        SortNote.Held => Loc.T("NekoManga 결과가 있어 안 옮긴다냥"),
        SortNote.FixedZone when item.Book.Zone == ArtistZone.Uncensored => Loc.T("무검열 폴더의 작품이라 안 옮긴다냥"),
        SortNote.FixedZone when item.Book.Zone == ArtistZone.Done => Loc.T("완료 폴더의 작품이라 안 옮긴다냥"),
        SortNote.FixedZone => Loc.T("폴더 자신이 작품이라 안 옮긴다냥"),
        SortNote.Collision => Loc.T("옮길 자리에 같은 이름이 있다냥"),
        SortNote.TooLong => Loc.T("옮기면 경로가 너무 길어진다냥"),
        _ => "",
    };
}
