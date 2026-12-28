using NekoManga.Core.Engine;

namespace NekoManga.Core.Library;

/// <summary>번역 줄에서 작품 하나가 쓸 설정을 지음 (사용자 설정의 사본 — 사용자 것은 안 바꿈)</summary>
internal static class BookJobSettings
{
    /// <summary>작품 하나의 설정 사본</summary>
    /// <param name="user">사용자의 설정</param>
    /// <param name="book">작품</param>
    /// <param name="language">작품의 언어 (일본어·중국어)</param>
    /// <param name="titleAuto">줄을 시작할 때 ChatGPT 로그인을 봤는지 (제목 자동 번역)</param>
    /// <returns>번역 켬 · 결과는 작품 안 · 원본 언어 못 박음 · 무검열 작품은 검열 제거 끔 · 학습 재료 안 모음 · 번역본 가져오기 끔. 나머지는 사용자 설정 그대로</returns>
    internal static AppSettings For(AppSettings user, ArtistBook book, BookLanguage language, bool titleAuto)
    {
        var s = user.ShallowClone();
        s.EnableTranslate = true;
        // 결과는 늘 작품 폴더 안의 <작품>_neko (고정 출력 폴더에서는 여러 작품의 결과가 한 폴더에 섞임)
        s.OutputRoot = "";
        s.TranslateSource = language == BookLanguage.Chinese ? "zh" : "ja";   // loc:none
        s.TranslatedEditionDir = "";
        // 아무도 안 본 마스크가 학습 재료로 들어가지 않게
        s.CollectCorrections = false;
        // 이미 무검열인 판에 검열 제거를 돌리면 시간만 들고 잘못 감지한 자리가 덧칠됨
        if (EditionMatcher.IsUncensored(book)) s.EnableDecensor = false;
        if (s.EnableDecensor)
        {
            // 쪽마다 검토 흐름을 타고 줄이 바로 확인함 — 검토를 끈 실행은 새로 감지한 쪽의 마스크 기록을 안 남겨 나중에 못 고침
            s.DecensorReview = true;
            s.DecensorReviewMode = "PerPage";   // loc:none
        }
        s.TitleAutoOn = titleAuto && s.TitleAutoTranslate;
        return s;
    }
}
