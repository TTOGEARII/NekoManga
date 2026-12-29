using NekoManga.Core.Engine;

namespace NekoManga.Core.Runtime;

/// <summary>기능을 지금 쓸 수 있는지: 됨 | 보는 중 | 모자란 것이 있음</summary>
public enum FeatureLevel { Ready, Checking, Missing }

/// <summary>모자란 것을 바로 고치는 길: 없음 | ChatGPT 로그인 | 번역 탭 | 구성요소 탭</summary>
public enum FeatureFix { None, Login, Translate, Components }

/// <summary>ChatGPT 계정의 상태: 보는 중 | 못 읽음 | 로그인 안 됨 | 로그인됨</summary>
public enum ChatGptAccount { Checking, Unknown, LoggedOut, LoggedIn }

/// <summary>기능 하나의 상태</summary>
/// <param name="Text">화면 글 (갖춰진 것이나 모자란 것)</param>
/// <param name="Fix">바로 고치는 길</param>
public sealed record FeatureState(FeatureLevel Level, string Text, FeatureFix Fix = FeatureFix.None);

/// <summary>설정의 '추가 기능' 탭이 카드마다 보이는 '지금 쓸 수 있는지'를 정함 (켰는지는 안 봄)</summary>
public static class FeatureReadiness
{
    /// <summary>대사를 ChatGPT로 번역</summary>
    public static FeatureState Dialogue(AppSettings s, ChatGptAccount account)
    {
        if (!(LangCode.IsJapanese(s.TranslateSource) || s.SourceIsAuto) || LangCode.Primary(s.TranslateTarget) != "ko")
            return new(FeatureLevel.Missing, Loc.T("일본어 → 한국어만 된다냥 — 지금 고른 언어는 고른 번역기가 번역한다냥"), FeatureFix.Translate);
        var state = Account(account);
        return state.Level == FeatureLevel.Ready && s.SourceIsAuto ? state with { Text = Loc.T("쓸 수 있다냥 — 원본 언어가 자동이라 일본어 책에만 쓴다냥") } : state;
    }

    /// <summary>제목 자동 번역</summary>
    public static FeatureState Titles(ChatGptAccount account) => Account(account);

    /// <summary>풍선 밖 효과음 — 그림으로 그리는 방식만 계정이 듦</summary>
    public static FeatureState Sounds(AppSettings s, ChatGptAccount account) =>
        s is { TranslateBubbleOnly: true, SfxMode: "Review" } ? Account(account) : new(FeatureLevel.Ready, Loc.T("따로 갖출 것이 없다냥"));

    /// <summary>쪽 그림도 같이 보내기</summary>
    public static FeatureState PageImage(AppSettings s) => Llm(s, name => Loc.F($"보내는 곳: {name} — 그림을 못 읽는 모델이면 글만 보내고 알려 준다냥"));

    /// <summary>화 전체 검수</summary>
    public static FeatureState ChapterReview(AppSettings s) => Llm(s, name => Loc.F($"검수하는 번역기: {name}"));

    /// <summary>지운 자리 다시 그리기</summary>
    /// <param name="comfy">ComfyUI가 깔려 있거나 연결돼 있는지</param>
    /// <param name="missingModel">없는 모델 파일의 경로 (없으면 작업이 시작도 안 됨 — 다 있으면 null)</param>
    public static FeatureState Redraw(bool comfy, string? missingModel) =>
        !comfy ? new(FeatureLevel.Missing, Loc.T("ComfyUI가 필요하다냥 — 구성요소에서 설치하거나 연결해 줘냥"), FeatureFix.Components)
        : missingModel != null ? new(FeatureLevel.Missing, Loc.F($"모델 파일이 없다냥: {Path.GetFileName(missingModel)} — 구성요소에서 받거나 아래 고급 옵션에서 골라 줘냥"), FeatureFix.Components)
        : new(FeatureLevel.Ready, Loc.T("ComfyUI가 준비돼 있다냥"));

    /// <summary>갤러리 찾기</summary>
    public static FeatureState Gallery(AppSettings s) =>
        s.GallerySite.Length > 0 && s.GalleryData.Length > 0 ? new(FeatureLevel.Ready, Loc.T("메인 창 위쪽의 🔎 갤러리에서 연다냥")) : new(FeatureLevel.Missing, Loc.T("사이트 주소와 자료 주소를 넣어야 쓸 수 있다냥"));

    private static FeatureState Account(ChatGptAccount account) => account switch
    {
        ChatGptAccount.LoggedIn => new(FeatureLevel.Ready, Loc.T("쓸 수 있다냥")),
        ChatGptAccount.Checking => new(FeatureLevel.Checking, Loc.T("ChatGPT 계정을 확인하는 중이다냥…")),
        ChatGptAccount.LoggedOut => new(FeatureLevel.Missing, Loc.T("ChatGPT 로그인이 필요하다냥"), FeatureFix.Login),
        _ => new(FeatureLevel.Missing, Loc.T("ChatGPT 계정을 읽지 못했다냥 — 위 계정 카드를 봐 줘냥")),
    };

    /// <summary>고른 번역기가 지시문을 받는 LLM이어야 하는 기능</summary>
    private static FeatureState Llm(AppSettings s, Func<string, string> ready)
    {
        string name = TranslatorFactory.EngineLabel(s, chatGpt: false);
        return s.UsesLlmTranslator ? new(FeatureLevel.Ready, ready(name))
            : new(FeatureLevel.Missing, Loc.F($"LLM 번역기에서만 된다냥 (지금: {name})"), FeatureFix.Translate);
    }
}
