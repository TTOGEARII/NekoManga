using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>계정 카드 글 (CodexCard) — 단계는 Carrot accountRuntimePresentation 차례 그대로, 글은 Carrot 뜻을 NekoManga 말투로</summary>
public class CodexCardTests
{
    private static readonly CodexAccountState Missing = new(false, false, null, null, [], null);
    private static readonly CodexAccountState Ready = new(true, false, null, null, [], null);
    private static readonly CodexAccountState Signed = new(true, true, "neko@example.com", "plus", [], null);

    public static TheoryData<CodexAccountState?, CodexLoginPhase?, bool, bool, CodexCardStage> Stages => new()
    {
        { Ready, CodexLoginPhase.Downloading, false, false, CodexCardStage.Downloading },     // 1 진행 중: 받기
        { Ready, CodexLoginPhase.OpeningBrowser, false, false, CodexCardStage.SigningIn },    //   그 밖의 진행은 로그인 대기
        { Missing, CodexLoginPhase.WaitingForUser, true, false, CodexCardStage.SigningIn },
        { Missing, null, true, false, CodexCardStage.Downloading },                           // 2 눌렀는데 진행이 아직: 실행 파일 없으면 받기
        { Ready, null, true, false, CodexCardStage.SigningIn },                               //   있으면 로그인 대기
        { null, null, true, false, CodexCardStage.SigningIn },                                //   아직 모르면 로그인 대기
        { Ready, null, false, true, CodexCardStage.Connect },                                 // 3 설치됨: 로그인
        { Missing, null, false, true, CodexCardStage.RetryDownload },                         // 4 없음 + 실패 뒤: 다시 받기
        { Missing, null, false, false, CodexCardStage.Download },
        { null, null, false, false, CodexCardStage.Connect },                                 //   아직 모르면 로그인 (Carrot — 없다고 확인된 때만 받기)
        { null, null, false, true, CodexCardStage.Connect },
    };

    [Theory]
    [MemberData(nameof(Stages))]
    public void Stage_FollowsCarrotOrder(CodexAccountState? state, CodexLoginPhase? phase, bool clicked, bool failed, CodexCardStage expected) =>
        Assert.Equal(expected, CodexCard.Stage(state, phase is { } p ? new CodexLoginProgress(p) : null, clicked, failed));

    [Theory]
    [InlineData(CodexCardStage.Connect, "ChatGPT로 로그인")]
    [InlineData(CodexCardStage.Download, "내려받고 ChatGPT로 로그인")]
    [InlineData(CodexCardStage.RetryDownload, "다시 내려받고 ChatGPT로 로그인")]
    [InlineData(CodexCardStage.Downloading, "내려받는 중…")]
    [InlineData(CodexCardStage.SigningIn, "브라우저 로그인 대기 중…")]
    public void Button_ByStage(CodexCardStage stage, string expected) => Assert.Equal(expected, CodexCard.Button(Ready, stage, false));

    [Fact]
    public void Button_LoggedIn_IsLogout()
    {
        Assert.Equal("로그아웃", CodexCard.Button(Signed, CodexCardStage.Connect, false));
        Assert.Equal("로그아웃 중…", CodexCard.Button(Signed, CodexCardStage.Connect, true));
    }

    [Fact]
    public void Status_Texts()
    {
        Assert.Equal("인증 상태 확인 중이다냥…", CodexCard.Status(null, loading: true));
        Assert.Equal("neko@example.com", CodexCard.Status(Signed, false));
        Assert.Equal("ChatGPT 연결됨", CodexCard.Status(Signed with { Email = null }, false));
        Assert.Equal("로그인되지 않았다냥", CodexCard.Status(Ready, false));
        Assert.Equal("로그인되지 않았다냥", CodexCard.Status(null, false));   // 첫 읽기가 실패하면
    }

    [Fact]
    public void Plan_OnlyWhenLoggedIn()
    {
        Assert.Equal("plus 플랜", CodexCard.Plan(Signed));
        Assert.Null(CodexCard.Plan(Signed with { Plan = null }));
        Assert.Null(CodexCard.Plan(Ready with { Plan = "plus" }));
    }

    [Fact]
    public void Panel_Texts()
    {
        Assert.Null(CodexCard.Panel(Missing, busy: true, failed: true, "x"));                           // 진행 중엔 진행 줄만
        Assert.Equal("Codex 실행 파일을 내려받지 못했다냥\nnetwork down", CodexCard.Panel(Missing, false, true, "network down"));
        Assert.Equal("Codex 연결을 완료하지 못했다냥\ndenied", CodexCard.Panel(Ready, false, true, "denied"));
        Assert.Equal("Codex 실행 파일이 아직 없다냥", CodexCard.Panel(Missing, false, false, null));
        Assert.Null(CodexCard.Panel(Ready, false, false, null));
        Assert.Null(CodexCard.Panel(null, false, false, null));
    }

    [Fact]
    public void Progress_Texts()
    {
        Assert.Equal("Codex 실행 파일을 받는 중이다냥 — 45%", CodexCard.Progress(new(CodexLoginPhase.Downloading, 45, 100)));
        Assert.Equal("Codex 실행 파일을 받는 중이다냥…", CodexCard.Progress(new(CodexLoginPhase.Downloading)));
        Assert.Equal("로그인 페이지를 여는 중이다냥…", CodexCard.Progress(new(CodexLoginPhase.OpeningBrowser)));
        Assert.Equal("브라우저 로그인을 기다리는 중이다냥…", CodexCard.Progress(new(CodexLoginPhase.WaitingForUser)));
        Assert.Null(CodexCard.Progress(null));
    }

    [Theory]
    [InlineData("none", "없음")]
    [InlineData("low", "낮음")]
    [InlineData("medium", "중간")]
    [InlineData("high", "높음")]
    [InlineData("xhigh", "매우 높음")]
    [InlineData("max", "최대")]
    [InlineData("ultra", "Ultra")]
    [InlineData("weird", "weird")]
    public void EffortLabel_Texts(string effort, string expected) => Assert.Equal(expected, CodexCard.EffortLabel(effort));
}
