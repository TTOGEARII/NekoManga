using NekoManga.Core.Engine;

namespace NekoManga.Core.Library;

/// <summary>번역 줄에 든 작품 하나</summary>
/// <param name="Book">작품 (지금 자리)</param>
/// <param name="Language">읽은 언어 (일본어·중국어)</param>
public sealed record QueueBook(ArtistBook Book, BookLanguage Language);

/// <summary>번역 줄에서 작품 하나의 상태</summary>
public enum BookRunState
{
    /// <summary>차례를 기다림</summary>
    Waiting,
    /// <summary>번역 중</summary>
    Running,
    /// <summary>돌린 쪽이 전부 번역까지 끝남</summary>
    Done,
    /// <summary>실패하거나 번역을 못 한 쪽이 있음</summary>
    Partial,
    /// <summary>돌 쪽이 없어 건너뜀</summary>
    Skipped,
    /// <summary>사용자가 멈춤</summary>
    Stopped,
    /// <summary>시작하지 못함 (준비 오류 — 줄을 멈춤)</summary>
    Failed,
}

/// <summary>작품 하나를 돈 결과</summary>
/// <param name="State">끝난 상태</param>
/// <param name="Pages">돌린 쪽 수</param>
/// <param name="DonePages">번역까지 끝난 쪽의 파일 이름</param>
/// <param name="Failed">실패한 쪽 수</param>
/// <param name="Untranslated">번역에 실패해 검열 제거 그림만 저장한 쪽 수</param>
/// <param name="Notes">이 작품의 알림·경고 (화면 글 — 줄이 모아 끝에 보임)</param>
/// <param name="Error">시작하지 못한 까닭 (Failed일 때)</param>
/// <param name="Lettered">번역기가 낸 글이 식자된 쪽 수 (글 없는 쪽은 번역기 없이도 끝남 — 모르면 null)</param>
public sealed record BookRunResult(BookRunState State, int Pages, IReadOnlyList<string> DonePages, int Failed, int Untranslated, IReadOnlyList<string> Notes, string? Error = null,
    int? Lettered = null)
{
    /// <summary>번역까지 끝난 쪽 수</summary>
    public int Translated => DonePages.Count;

    /// <summary>번역기가 실제로 글을 낸 쪽 수 (번역기가 살아 있다는 근거 — 모르면 번역까지 끝난 쪽 수)</summary>
    public int WithText => Lettered ?? DonePages.Count;
}

/// <summary>작품 하나의 작업</summary>
/// <param name="Book">작품</param>
/// <param name="Settings">이 작업의 설정 사본</param>
/// <param name="Files">이번에 돌 쪽 (전체 경로, 쪽 차례)</param>
/// <param name="AllFiles">작품의 모든 쪽 (원본 언어·앞 쪽 문맥의 바탕)</param>
/// <param name="ColorTagsCached">러너가 표지 색 태그를 새로 뽑았을 때 알릴 곳 (살아 있는 설정에 적는 쪽 — 설정 사본은 저장하지 않음)</param>
public sealed record BookJob(QueueBook Book, AppSettings Settings, IReadOnlyList<string> Files, IReadOnlyList<string> AllFiles, Action<string>? ColorTagsCached = null);

/// <summary>작품을 도는 동안의 보고</summary>
/// <param name="PagesDone">끝난 쪽 수 (성공·실패 다)</param>
/// <param name="Stage">지금 걸음의 글 (화면 글)</param>
/// <param name="Percent">이 작품의 진행률 0~100</param>
public sealed record BookStep(int PagesDone, string Stage, double Percent);

/// <summary>번역 줄의 진행 보고</summary>
/// <param name="Index">몇째 작품인지 (0부터)</param>
/// <param name="Count">줄의 작품 수</param>
/// <param name="BookPath">작품 폴더</param>
/// <param name="State">그 작품의 상태</param>
/// <param name="PagesDone">끝난 쪽 수</param>
/// <param name="PagesTotal">돌 쪽 수</param>
/// <param name="Stage">지금 걸음의 글</param>
/// <param name="Percent">그 작품의 진행률 0~100</param>
/// <param name="Result">그 작품이 끝났으면 결과, 아니면 null</param>
public sealed record QueueProgress(int Index, int Count, string BookPath, BookRunState State, int PagesDone, int PagesTotal, string Stage, double Percent, BookRunResult? Result = null);

/// <summary>번역 줄의 결과</summary>
/// <param name="Books">작품마다의 결과 (차례대로 — 못 돈 작품은 Waiting)</param>
/// <param name="Stopped">줄이 끝까지 못 갔는지 (사용자가 멈춤·준비 오류·번역이 잇달아 안 됨)</param>
/// <param name="StopReason">멈춘 까닭 (화면 글 — 사용자가 멈춘 것이면 null)</param>
public sealed record QueueOutcome(IReadOnlyList<(QueueBook Book, BookRunResult Result)> Books, bool Stopped, string? StopReason);
