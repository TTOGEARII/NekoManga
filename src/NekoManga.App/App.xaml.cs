using System.IO;
using System.Windows;
using NekoManga.Core;
using NekoManga.Core.Runtime;
using Application = System.Windows.Application;

namespace NekoManga.App;

/// <summary>앱 시작점 (설정·테마 적용, 창 띄우기, 미처리 예외 기록)</summary>
public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = null!;

    /// <summary>--demo-settings: 설정 창만 띄움 (UI 확인용)</summary>
    public bool DemoSettings { get; set; }

    /// <summary>--demo-setup: 설치 마법사만 띄움 (UI 확인용)</summary>
    public bool DemoSetup { get; set; }
    /// <summary>--demo-notes: 업데이트 내용 창만 띄움 (UI 확인용 — 내장된 설명 가운데 새 것 몇 개)</summary>
    public bool DemoNotes { get; set; }

    /// <summary>--result &lt;경로…&gt;: 결과 보기 창만 띄움 (UI 확인용)</summary>
    public List<string>? ResultImages { get; set; }

    /// <summary>--demo-files &lt;폴더&gt;: 메인 창 목록을 미리 채움 (UI 확인용)</summary>
    public string? PreloadDir { get; set; }

    /// <summary>--review &lt;이미지…&gt;: 검열 감지만 돌려 검토 창을 띄움 (UI 확인용, 제거 안 함)</summary>
    public List<string>? ReviewImages { get; set; }

    // 처리 안 된 예외: 기록하고 알린 뒤 창은 살림 (긴 작업이 버튼 하나의 오류로 죽지 않게)
    // 연달아 터지면 붙잡지 않고 끝냄
    internal static string CrashLogPath => AppSettings.SidePath("crash.log");
    private static readonly object CrashLock = new();
    private bool _crashDialogOpen;
    private readonly Queue<DateTime> _recentCrashes = new();   // 최근 예외 시각 (폭주 감지용)

    /// <summary>예외를 crash.log에 덧붙임 (기록 실패는 무시)</summary>
    /// <param name="where">난 곳 (기록 머리글)</param>
    /// <param name="ex">예외 (null이면 머리글만)</param>
    internal static void LogCrash(string where, Exception? ex)
    {
        try
        {
            lock (CrashLock)
            {
                Directory.CreateDirectory(AppSettings.DataDir);
                var path = CrashLogPath;
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".old", overwrite: true);   // 1MB 넘으면 .old로 넘김 (무한 증가 방지)
                var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] v{version} {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch { }
    }

    /// <summary>미처리 예외(화면·백그라운드·치명적) 처리기를 걸음</summary>
    private void HookUnhandledExceptions()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            LogCrash("화면", e.Exception);   // loc:none
            var now = DateTime.UtcNow;
            _recentCrashes.Enqueue(now);
            while (_recentCrashes.Count > 0 && now - _recentCrashes.Peek() > TimeSpan.FromSeconds(10)) _recentCrashes.Dequeue();
            if (_recentCrashes.Count >= 5)
            {
                // 10초에 5번 이상이면 스스로 끝냄 (알림 창의 catch가 예외를 먹어 안 끝날 수 있음)
                LogCrash("연달아 터져 앱을 끝냅니다", null);   // loc:none
                Environment.Exit(1);
            }
            e.Handled = true;
            if (_crashDialogOpen) return;            // 알림 창이 떠 있는 동안은 기록만
            _crashDialogOpen = true;
            try
            {
                System.Windows.MessageBox.Show(
                    Loc.T("예상 못 한 오류가 났다냥 — 방금 동작은 끝나지 않았을 수 있다냥. 도는 작업은 계속된다냥.\n\n") +
                    Loc.F($"{e.Exception.GetType().Name}: {e.Exception.Message}\n\n자세한 기록: {CrashLogPath}"),
                    "NekoManga", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
            finally { _crashDialogOpen = false; }
            // 보이는 창이 없으면(시작 도중) 끝냄 (창 없는 프로세스 방지)
            if (!Windows.OfType<Window>().Any(w => w.IsVisible)) Shutdown(1);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { LogCrash("백그라운드 작업", e.Exception); e.SetObserved(); };   // loc:none
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogCrash("치명적", e.ExceptionObject as Exception);   // loc:none
            // 죽는 길엔 ProcessExit가 안 와서 띄운 엔진을 여기서 끔 (안 끄면 다음 앱이 끝날 때까지 남음)
            if (e.IsTerminating)
            {
                try { NekoManga.Core.Comfy.ComfyServer.AppExiting(); }
                catch { }
                try { NekoManga.Core.Codex.CodexServer.AppExiting(); }
                catch { }
            }
        };
    }

    /// <summary>업데이트한 뒤 처음 켰으면 그사이 바뀐 것(릴리스 설명)을 창으로 보임 (사용자 결정). 새 설치·이미 본 버전·시험 실행이면 안 보임</summary>
    /// <param name="existingUser">이 실행 전에 저장된 설정이 있었는지</param>
    /// <remarks>본 버전은 설정에 적어 한 번만 뜸. 설명은 한국어로만 있음 (다른 화면 언어에서도 그대로)</remarks>
    private static void ShowUpdateNotes(Window owner, bool existingUser)
    {
        // 설정 사본·진단 옵션으로 띄운 실행은 건너뜀 (창이 하나 더 뜨면 자동 확인이 엉뚱한 창을 잡음)
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NEKO_SETTINGS"))   // loc:none
            || Environment.GetCommandLineArgs().Skip(1).Any(a => a.StartsWith("--", StringComparison.Ordinal))) return;   // loc:none
        string current = CurrentVersion;
        if (current.Length == 0 || string.Equals(Settings.NotesSeenVersion, current, StringComparison.Ordinal)) return;
        var picked = ReleaseNotes.Since(Settings.NotesSeenVersion, current, existingUser);
        Settings.NotesSeenVersion = current;
        try { Settings.Save(); }
        catch (Exception ex) { LogCrash("업데이트 내용을 본 버전 저장", ex); }   // 못 적으면 다음에 한 번 더 뜰 뿐 · loc:none
        if (picked.Count == 0) return;
        var notes = NotesWindow(picked, current);
        notes.Owner = owner;
        notes.Show();
    }

    /// <summary>이 앱의 버전 (세 자리)</summary>
    private static string CurrentVersion => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>업데이트 내용 창을 지음 (위 한 줄 + 버전마다의 바뀐 것)</summary>
    private static NoticeWindow NotesWindow(IReadOnlyList<(Version Version, string Markdown)> picked, string current) =>
        new(Loc.T("업데이트 내용"), Loc.F($"새 버전 v{current} — 바뀐 것은 아래와 같다냥."), ReleaseNotes.Lines(picked));

    /// <summary>앱 시작: 설정·언어·테마를 정하고 실행 옵션에 맞는 창을 띄움</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        HookUnhandledExceptions();

        // 화면 언어: 설정을 읽기 전엔 Windows 언어, 읽은 뒤엔 고른 언어
        // 창 생성자가 XAML 글을 바꾸므로(UiText) 창보다 먼저 정함
        var windowsLanguage = System.Globalization.CultureInfo.CurrentUICulture;
        Loc.SetLanguage(Loc.Resolve(null, windowsLanguage));
        Settings = AppSettings.Load();
        Loc.SetLanguage(Loc.Resolve(Settings.UiLanguage, windowsLanguage));
        UiText.Init();
        // 설정을 못 읽었으면 알림 (백업 복원·기본값 시작, 못 읽은 파일 위치 포함)
        if (AppSettings.LoadProblem is { } settingsProblem)
            System.Windows.MessageBox.Show(settingsProblem, Loc.T("NekoManga 설정"), MessageBoxButton.OK, MessageBoxImage.Warning);

        // 테마는 창이 뜨기 전에 적용해야 함
        AppTheme.Apply(Settings.Theme);
        MangaTextures.Refresh();   // 격자·망점 타일 (테마 색 반영)

        // 로고는 스냅샷 브러시로 그림 (라이브 브러시면 Window.Icon이 얼어 테마 전환 때 크래시)
        // 전환 땐 SettingsWindow.Theme_Changed가 RefreshLogo로 다시 만듦
        AppTheme.RefreshLogo();

        // 이미 깔린 ComfyUI가 있으면 재다운로드 없이 연결
        AutoLinkExistingInstalls();
        bool existingUser = Settings.SettingsVersion > 0;   // 저장된 설정이 있었음 (새 설치면 0 — 업데이트 내용을 안 보임)
        // 시작 때마다 설정을 다시 저장함 (시험 실행은 NEKO_SETTINGS 사본으로)
        try { Settings.Save(); }
        catch (Exception ex) { LogCrash("시작할 때 설정 저장", ex); }   // 못 써도(잠김·디스크 가득) 앱은 뜸 · loc:none

        if (DemoSettings)
        {
            new SettingsWindow().Show();
            return;
        }

        if (DemoSetup)
        {
            new SetupWindow(demo: true).Show();
            return;
        }

        if (DemoNotes)
        {
            NotesWindow(ReleaseNotes.Since("0.0.0", "999.0.0", existingUser: true), CurrentVersion).Show();   // loc:none
            return;
        }

        if (ResultImages is { Count: > 0 })
        {
            new ResultWindow(ResultImages, 0).Show();
            return;
        }

        if (ReviewImages is { Count: > 0 })
        {
            // 감지만 돌려 검토 창을 띄움 (마스크는 창을 닫을 때 버림)
            using var runner = new NekoManga.Core.Pipeline.PipelineRunner(Settings);
            var pages = new List<NekoManga.Core.Pipeline.PipelineRunner.ReviewPage>();
            foreach (var f in ReviewImages.Where(File.Exists))
            {
                var pg = new NekoManga.Core.Pipeline.PipelineRunner.ReviewPage(f);
                using var img = NekoManga.Core.ImgIo.Read(f, OpenCvSharp.ImreadModes.Color);
                var m = runner.DetectCensorMask(img, null, out var kind);
                pg.Summary = kind;
                pg.Mask = m ?? new OpenCvSharp.Mat(img.Rows, img.Cols, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
                pages.Add(pg);
            }
            var w = new MaskReviewWindow(pages);
            w.Closed += (_, _) => { foreach (var p in pages) p.Mask?.Dispose(); };
            w.Show();
            return;
        }

        var main = new MainWindow();
        MainWindow = main;

        // 내장 엔진 모델이 빠져 있으면 준비 마법사를 띄움 (ComfyUI는 선택 항목)
        var installer = new ComponentInstaller(Settings);
        // 파일만 받고 파이썬 패키지가 안 깔린 노드가 있어도 띄움 (안 그러면 채색·재생성이 검증 실패로 멈춤)
        if (installer.MissingEngine().Count > 0 || installer.NeedsRepair().Count > 0)
        {
            new SetupWindow().ShowDialog();
            main.SyncFromSettings();   // 준비 창이 바꾼 설정을 메인 창 스위치에 다시 채움
        }

        main.Show();
        ShowUpdateNotes(main, existingUser);

        // 7일 넘은 옛 작업 폴더를 백그라운드로 치움 (꺼지거나 죽어서 남은 것)
        _ = Task.Run(() => { try { NekoManga.Core.Pipeline.WorkFolders.SweepOld(); } catch { } });

        // --theme-test <파일>: 테마를 순환해 보고 결과를 파일에 적고 종료 (전환 크래시 회귀 확인용)
        var cliArgs = Environment.GetCommandLineArgs();
        var themeTestIdx = Array.IndexOf(cliArgs, "--theme-test");
        if (themeTestIdx >= 0 && themeTestIdx + 1 < cliArgs.Length)
        {
            var outPath = cliArgs[themeTestIdx + 1];
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    foreach (var t in new[] { "Dark", "Light", "Dark", "Light" })
                    {
                        AppTheme.Apply(t);
                        MangaTextures.Refresh();
                        AppTheme.RefreshLogo();
                    }
                    System.IO.File.WriteAllText(outPath, "THEME-CYCLE OK");
                }
                catch (Exception ex)
                {
                    System.IO.File.WriteAllText(outPath, "THEME-CYCLE FAIL: " + ex);
                }
                Shutdown();
            };
            timer.Start();
        }

        // 채색 엔진을 백그라운드로 미리 켬 (첫 채색 대기 줄이기), 실패는 무시 (채색 때 다시 켬)
        if (Settings.PrewarmComfyOnLaunch && Settings.ComfyAvailable)
            _ = Task.Run(async () =>
            {
                try { await NekoManga.Core.Comfy.EngineManager.StartAsync(Settings); }
                catch { }
            });
    }

    /// <summary>기본 위치의 ComfyUI를 찾아 연결 설정에 넣음 (이미 있으면 그대로)</summary>
    private static void AutoLinkExistingInstalls()
    {
        if (string.IsNullOrWhiteSpace(App.Settings.LinkedComfyRoot))
        {
            foreach (var cand in new[]
            {
                @"D:\ComfyUI\ComfyUI_windows_portable",
                @"C:\ComfyUI\ComfyUI_windows_portable",
            })
                if (System.IO.File.Exists(System.IO.Path.Combine(cand, "ComfyUI", "main.py")))
                {
                    App.Settings.LinkedComfyRoot = cand;
                    break;
                }
        }
    }
}
