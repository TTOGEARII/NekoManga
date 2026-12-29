using System.Runtime.CompilerServices;
using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>시험 프로세스가 사용자의 진짜 ChatGPT 로그인을 못 쓰게, 갤러리의 기록을 사용자의 설정 폴더에 못 쓰게 막음</summary>
/// <remarks>진짜 세션을 여는 길이 시험에 열려도 (변이 시험이 막는 조건을 지웠을 때 등) 로그인 없음으로 끝나게 함.
/// 로그인 자리를 바꾸는 시험은 전처럼 EnvCollection 안에서 바꾸고 되돌림</remarks>
internal static class TestProcessGuard
{
    /// <summary>시험이 쓰는 빈 로그인 자리</summary>
    internal static readonly string CodexHome = Path.Combine(Path.GetTempPath(), "neko-tests-no-login");

#pragma warning disable CA2255   // 시험 어셈블리가 뜰 때 한 번 도는 것이 목적
    /// <summary>시험이 돌기 전에 로그인 자리를 빈 임시 폴더로 돌리고 (밖에서 정해 줬으면 그대로), 갤러리의 기록 자리를 이 프로세스의 임시 폴더로 돌림</summary>
    [ModuleInitializer]
    internal static void Init()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NEKO_CODEX_HOME")))
            Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", CodexHome);
        var records = new TempDir();
        GalleryFolders.RecordsOverride = records.Root;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => records.Dispose();
    }
#pragma warning restore CA2255
}
