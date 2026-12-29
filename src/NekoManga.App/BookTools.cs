using System.Diagnostics;
using System.IO;
using System.Windows;
using NekoManga.Core;
using NekoManga.Core.Codex;
using NekoManga.Core.Library;
using NekoManga.Core.Pipeline;
using NekoManga.Core.Runtime;
using MessageBox = System.Windows.MessageBox;
using Path = System.IO.Path;

namespace NekoManga.App;

/// <summary>작가 폴더 창과 갤러리 창이 같이 쓰는 일 — 번역 모델 받기, ChatGPT 로그인 확인, 표지 색 태그 적기, 결과 창·폴더 열기</summary>
internal static class BookTools
{
    /// <summary>ChatGPT 로그인 읽기를 기다리는 한도 (넘으면 제목 자동 번역 없이 시작)</summary>
    private static readonly TimeSpan LoginLimit = TimeSpan.FromSeconds(10);

    /// <summary>입력: 띄울 창·아직 없는 번역 모델들 / 반환: 사용자가 지금 받겠다고 했는지</summary>
    internal static bool AskModels(Window owner, IReadOnlyList<Component> missing)
    {
        long mb = Math.Max(1, ReadingModels.Bytes(missing) / 1_000_000);
        return MessageBox.Show(owner, Loc.F($"번역에 쓰는 모델 {missing.Count}개(약 {mb}MB)를 받아야 한다냥. 지금 받을까냥?"), owner.Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    /// <summary>모델을 하나씩 받음 (못 받으면 던짐)</summary>
    /// <param name="say">진행 글을 보일 곳 (부른 화면 스레드에서 옴)</param>
    internal static async Task GetModelsAsync(AppSettings s, IReadOnlyList<Component> missing, Action<string> say, CancellationToken ct)
    {
        var installer = new ComponentInstaller(s);
        using var alive = LongWork.Start();
        foreach (var part in missing)
        {
            var name = Loc.T(part.DisplayName);
            var progress = new Progress<InstallProgress>(p => say(Loc.F($"모델을 받는 중이다냥… {name} {p.Percent:0}%")));
            await installer.InstallAsync(part, progress, ct);
        }
    }

    /// <summary>제목 자동 번역을 할지: 설정이 켜져 있고 Codex가 있고 ChatGPT에 로그인돼 있을 때만 (한도까지만 기다림 — 못 읽으면 자동 없이 시작)</summary>
    /// <param name="check">시험용 로그인 확인 (있으면 Codex 파일도 안 봄)</param>
    /// <param name="asking">로그인을 보기 시작할 때 부를 것 (진행 글)</param>
    /// <returns>true = 함 · false = 안 함(설정을 껐거나 Codex가 없거나 멈춤) · null = 하려 했는데 로그인을 못 봄(로그아웃·한도 넘음·읽기 실패)</returns>
    internal static async Task<bool?> TitleAutoAsync(AppSettings s, Func<CancellationToken, Task<bool>>? check, Action asking, CancellationToken ct)
    {
        if (!s.TitleAutoTranslate) return false;
        try
        {
            // Codex가 없으면 띄우지 않음 (파일만 봄)
            if (check == null && (CodexLaunch.Home() == null || CodexCli.FindExe(s.RuntimeRoot) == null)) return false;
            asking();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(LoginLimit);
            var token = limit.Token;
            var read = check?.Invoke(token)
                       ?? Task.Run(async () => (await new CodexAccount(s, _ => false).ReadAsync(token, waitForGate: false, withModels: false)).LoggedIn, token);
            // 한도 안에 읽었으면 로그인돼 있는지대로
            if (await Task.WhenAny(read, Task.Delay(Timeout.Infinite, token)) == read) return await read ? true : null;
            // 취소를 늦게 듣는 읽기는 버림 (뒤늦은 오류는 삼킴)
            _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return null;
        }
        catch (Exception) { return ct.IsCancellationRequested ? false : null; }   // 바쁨·읽기 실패·한도 넘음은 제목 자동 번역 없이 (멈춘 것이면 알릴 것도 없음)
    }

    /// <summary>러너가 새로 뽑은 표지 색 태그를 살아 있는 설정에 적게 함 (다음 작품이 다시 안 뽑게 — 작품마다의 설정 사본은 저장하지 않음)</summary>
    internal static void KeepColorTags(BookQueue queue, AppSettings s, System.Windows.Threading.Dispatcher dispatcher) => queue.ColorRefTagsCached = tags => dispatcher.BeginInvoke(() =>
    {
        if (s.ColorRefTags.Trim().Length > 0) return;
        s.ColorRefTags = tags;
        try { s.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    });

    /// <summary>작품의 결과 창을 엶 (닫을 때까지 기다림 — 번역이 도는 동안은 부르지 말 것: 같은 모델을 다툼)</summary>
    /// <param name="folder">작품 폴더</param>
    /// <param name="pageNames">작품의 쪽 파일 이름들 (번역 줄이 안 받는 형식은 뺌)</param>
    internal static void ShowResults(Window owner, AppSettings s, string folder, IEnumerable<string> pageNames)
    {
        var inPlace = InPlace(s);
        // 창 안에서 ◀ ▶로 넘겨 보게 작품의 쪽을 다 넘김
        var pages = pageNames.Where(ImgIo.IsImageFile).Select(name =>
        {
            string source = Path.Combine(folder, name), result = PipelineRunner.OutputPathFor(inPlace, source);
            return new ResultWindow.PageRef(PipelineRunner.ResolveResultPath(result, source), result, source);
        }).ToList();
        if (pages.Count == 0) return;
        new ResultWindow(pages, 0) { Owner = owner }.ShowDialog();
        MemoryTrim.App.Request();   // 결과 창이 쥐던 그림·모델의 몫을 돌려줌
    }

    /// <summary>탐색기로 작품의 결과 폴더를 엶 (없으면 작품 폴더)</summary>
    /// <param name="anyPage">작품의 쪽 파일 이름 하나 (결과 폴더의 자리를 셈함 — 없으면 null)</param>
    /// <returns>못 연 까닭 (화면 글, 열었으면 null)</returns>
    internal static string? OpenFolder(AppSettings s, string folder, string? anyPage)
    {
        try
        {
            string dir = folder;
            if (anyPage != null && PipelineRunner.OutputDirFor(InPlace(s), Path.Combine(folder, anyPage)) is { } results && Directory.Exists(results)) dir = results;
            if (!Directory.Exists(dir)) return Loc.F($"폴더가 없다냥 — {dir}");
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });   // loc:none
            return null;
        }
        catch (Exception ex) { return Loc.F($"폴더를 열지 못했다냥 — {ex.Message}"); }
    }

    /// <summary>반환: 결과 자리를 셈할 설정 사본 (번역 줄은 늘 작품 폴더 안에 씀 — 고정 출력 폴더를 안 씀)</summary>
    private static AppSettings InPlace(AppSettings s)
    {
        var copy = s.ShallowClone();
        copy.OutputRoot = "";
        return copy;
    }
}
