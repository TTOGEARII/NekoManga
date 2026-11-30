using System.Diagnostics;
using NekoManga.Core.Comfy;

namespace NekoManga.Core.Tests;

/// <summary>ComfyServer.Presence — '이 NekoManga가 떠 있다'는 표지. 끝나는 앱은 다른 NekoManga가 떠 있으면 엔진을 끄지 않는데(그쪽이 쓰고 있을 수 있다),
/// 누가 떠 있는지를 이 표지로 센다. 다른 앱의 자리는 가만히 있는 cmd의 pid로 대신한다(표지는 살아 있는 프로세스의 것만 센다). 시험마다 범위를 따로 지어 진짜 앱의 표지와 섞이지 않는다.</summary>
public class ComfyPresenceTests
{
    private static string NewScope() => "test" + Guid.NewGuid().ToString("N");

    /// <summary>가만히 살아 있는 진짜 프로세스 — 입력을 기다리는 cmd(창 없음). 다 쓰면 Kill.</summary>
    private static Process Idle() => Process.Start(new ProcessStartInfo
    {
        FileName = "cmd.exe",
        Arguments = "/k",
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    })!;

    private static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(); }
        catch { }
        p.Dispose();
    }

    [Fact]
    public void AnotherAppThatAnnounced_IsSeen_UntilItLeaves()
    {
        var scope = NewScope();
        var otherApp = Idle();
        try
        {
            var theirs = new ComfyServer.Presence(scope);
            var mine = new ComfyServer.Presence(scope);
            mine.Announce();
            Assert.False(mine.OthersPresent());

            theirs.Announce(otherApp.Id);
            Assert.True(mine.OthersPresent());

            theirs.Leave();
            Assert.False(mine.OthersPresent());
            mine.Leave();
        }
        finally { Stop(otherApp); }
    }

    [Fact]
    public void TwoAppsClosingTogether_EachLeavesBeforeItLooks_SoTheLaterOneSeesNobody()
    {
        // 창 둘을 한꺼번에 닫는다(작업 표시줄의 '모든 창 닫기') — 실행 파일 이름으로 세던 때는 둘 다 끝나는 중인 서로를 '아직 떠 있다'고 보고 아무도 엔진을 끄지 않았다(검토 2026-11-28).
        // 끝나는 앱은 제 표지를 먼저 내리고 남을 본다: 먼저 본 쪽은 남을 볼 수 있어도, 나중에 보는 쪽에는 아무도 없다 — 적어도 하나는 끈다
        var scope = NewScope();
        Process appA = Idle(), appB = Idle();
        try
        {
            var a = new ComfyServer.Presence(scope);
            var b = new ComfyServer.Presence(scope);
            a.Announce(appA.Id);
            b.Announce(appB.Id);
            Assert.True(a.OthersPresent(appA.Id));
            Assert.True(b.OthersPresent(appB.Id));

            a.Leave();
            bool aSeesOthers = a.OthersPresent(appA.Id);   // B는 아직 표지를 들고 있다
            b.Leave();
            bool bSeesOthers = b.OthersPresent(appB.Id);

            Assert.True(aSeesOthers);
            Assert.False(bSeesOthers);
        }
        finally { Stop(appA); Stop(appB); }
    }

    [Fact]
    public void AnAppInAnotherScope_IsNotCounted()
    {
        // NEKO_COMFY_STATE로 엔진의 기록을 따로 쓰는 진단 실행과 사용자의 앱은 서로의 엔진을 모른다 — 서로 '떠 있다'고 세면 아무도 끄지 않는 엔진이 남는다
        var otherApp = Idle();
        try
        {
            var theirs = new ComfyServer.Presence(NewScope());
            var mine = new ComfyServer.Presence(NewScope());
            theirs.Announce(otherApp.Id);

            Assert.False(mine.OthersPresent());
            theirs.Leave();
        }
        finally { Stop(otherApp); }
    }

    [Fact]
    public void OwnMark_IsNotCounted_AndAnnouncingTwiceIsHarmless()
    {
        var mine = new ComfyServer.Presence(NewScope());
        mine.Announce();
        mine.Announce();

        Assert.False(mine.OthersPresent());
        mine.Leave();
        mine.Leave();
    }

    [Fact]
    public void MarkOfAProcessThatIsGone_IsNotCounted()
    {
        // 표지는 살아 있는 프로세스의 것만 센다 — 그 pid의 프로세스가 없으면(시험에서만 생기는 일: 진짜 표지는 프로세스가 죽을 때 OS가 치운다) 떠 있는 앱이 아니다
        // 죽인 프로세스의 pid를 쓰지 않는다 — Windows는 방금 놓인 pid를 곧 다시 내준다: 나란히 도는 다른 시험이 cmd를 띄우면 그 pid가 '살아 있는 프로세스'가 되어 헛되이 깨진다
        // (검토 2026-11-29. 그 전에는 죽인 직후 목록에 아직 남아 있어서도 한 번 깨졌다). 어떤 프로세스도 갖지 못하는 번호를 쓴다(Windows의 pid는 4의 배수다)
        var scope = NewScope();
        const int pid = 0x7FFFFFF1;
        Assert.DoesNotContain(Process.GetProcesses(), p => { using (p) return p.Id == pid; });
        var stale = new ComfyServer.Presence(scope);
        stale.Announce(pid);

        Assert.False(new ComfyServer.Presence(scope).OthersPresent());
        stale.Leave();
    }
}
