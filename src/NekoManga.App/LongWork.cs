using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using NekoManga.Core.Runtime;
using Application = System.Windows.Application;

namespace NekoManga.App;

/// <summary>오래 도는 일 하나 — 도는 동안 PC가 절전에 들지 않게 하고, 작업 표시줄에 진행을 보이고, 앱이 뒤에 있을 때 끝나면 깜빡임</summary>
/// <remarks>화면 스레드에서 시작하고 놓을 것 (절전 막기는 부른 스레드에 걸림). 일이 겹치면 마지막이 끝날 때 풀리고 그때만 깜빡임</remarks>
internal sealed class LongWork : IDisposable
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
    private static readonly HoldCount Awake = new(() => SetThreadExecutionState(Continuous | SystemRequired), () => SetThreadExecutionState(Continuous));

    /// <summary>지금 도는 일의 수 (화면 스레드에서만 셈)</summary>
    private static int s_running;

    private readonly bool _keepAwake;
    private IDisposable? _awake;
    private bool _ended, _resting;
    private double _done = -1;   // 아직 모르면 -1

    private LongWork(bool keepAwake)
    {
        _keepAwake = keepAwake;
        _awake = keepAwake ? Awake.Hold() : null;
        s_running++;
        Show();
    }

    /// <summary>일을 시작함</summary>
    /// <returns>끝나면 놓을 손잡이 (두 번 놓아도 됨)</returns>
    public static LongWork Start() => new(App.Settings.KeepAwake);

    /// <summary>입력: 얼마나 됐는지 (0~1) / 기능: 작업 표시줄의 막대를 옮김</summary>
    public void Report(double done)
    {
        if (_ended || !double.IsFinite(done)) return;
        _done = Math.Clamp(done, 0, 1);
        Show();
    }

    /// <summary>입력: 사용자만 기다리는지 / 기능: 기다리는 동안은 PC가 절전에 들어도 되게 놓고 막대를 노랗게, 다시 돌면 되돌림</summary>
    public void Rest(bool waiting)
    {
        if (_ended || _resting == waiting) return;
        _resting = waiting;
        if (waiting) { _awake?.Dispose(); _awake = null; }
        else if (_keepAwake) _awake = Awake.Hold();
        Show();
    }

    private void Show() => Show(_resting ? TaskbarItemProgressState.Paused : _done < 0 ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.Normal, _resting ? Math.Max(_done, 0.02) : Math.Max(_done, 0));

    public void Dispose()
    {
        if (_ended) return;
        _ended = true;
        _awake?.Dispose();
        if (--s_running > 0) return;   // 바깥의 일이 아직 돎 (끝났다고 알릴 때가 아님)
        Show(TaskbarItemProgressState.None, 0);
        CallUser();
    }

    /// <summary>사용자가 볼 것이 생김 (끝남·검토 대기) — 앱의 창이 하나도 앞에 없으면 작업 표시줄에서 깜빡임</summary>
    public static void CallUser()
    {
        if (Application.Current is not { } app || app.Windows.OfType<Window>().Any(w => w.IsActive) || Main() is not { } main) return;
        var handle = new WindowInteropHelper(main).Handle;
        if (handle == IntPtr.Zero) return;
        // 창을 앞으로 가져올 때까지 깜빡임
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = FlashTray | FlashUntilFront, Count = uint.MaxValue };
        FlashWindowEx(ref info);
    }

    private static MainWindow? Main() => Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();

    /// <summary>메인 창의 작업 표시줄 단추에 진행을 보임 (전용 창은 메인 창에 딸려 단추가 하나임)</summary>
    private static void Show(TaskbarItemProgressState state, double value)
    {
        if (Main() is not { } main) return;
        var item = main.TaskbarItemInfo ??= new TaskbarItemInfo();
        item.ProgressState = state;
        item.ProgressValue = value;
    }

    private const uint FlashTray = 0x2, FlashUntilFront = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
