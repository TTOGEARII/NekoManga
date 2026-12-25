namespace NekoManga.Core.Tests;

/// <summary>시험 프로세스의 안전망 (TestProcessGuard)</summary>
[Collection(EnvCollection.Name)]
public class TestProcessGuardTests
{
    [Fact]
    public void CodexHome_IsSetForTheWholeTestProcess_NeverTheUsersLogin()
    {
        // 로그인 자리가 비어 있으면 Codex는 진짜 로그인(%AppData%\NekoManga\codex)을 씀 — 시험에서는 늘 다른 자리여야 함
        var home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoManga", "codex");

        Assert.False(string.IsNullOrEmpty(home));
        Assert.NotEqual(Path.GetFullPath(real), Path.GetFullPath(home), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(home, NekoManga.Core.Codex.CodexLaunch.Home());
    }
}
