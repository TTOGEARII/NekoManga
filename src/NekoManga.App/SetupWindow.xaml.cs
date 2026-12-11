using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using NekoManga.Core.Runtime;
using Component = NekoManga.Core.Runtime.Component;
using NekoManga.Core;

namespace NekoManga.App;

/// <summary>준비 창 목록의 한 행 (구성요소 + 상태·진행률)</summary>
public class ComponentRow : INotifyPropertyChanged
{
    public required Component Component { get; init; }
    /// <summary>목록에 보일 이름 (채색용·재생성용 표시를 뒤에 붙임)</summary>
    public string Name => Loc.T(Component.DisplayName) + (Component.ColorOnly ? Loc.T("  · 채색용(선택)") : Component.ForComfy ? Loc.T("  · 재생성·채색용") : "");

    private string _status = Loc.T("대기");
    public string Status { get => _status; set { _status = value; Notify(nameof(Status)); } }
    /// <summary>받아야 하는 행이면 true (상태 글은 화면 언어마다 달라 글로 견주지 않고 플래그로 둠)</summary>
    public bool Needed { get; set; }
    /// <summary>이번 설치에서 조건 미충족(드라이버 등)으로 건너뛴 행이면 true (끝나면 다시 '필요'로 돌림)</summary>
    public bool Blocked { get; set; }

    private double _percent;
    public double Percent { get => _percent; set { _percent = value; Notify(nameof(Percent)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>속성 변경을 알림</summary>
    private void Notify(string n) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>첫 준비 창: PC 점검·맞춤 설정을 보이고 필요한 구성요소를 내려받음</summary>
public partial class SetupWindow
{
    private readonly ObservableCollection<ComponentRow> _rows = [];
    private ComponentInstaller _installer = new(App.Settings);
    private bool _running;
    /// <summary>앱 전체에서 설치가 도는 중인지 ([숨기기]로 창을 닫아도 설치는 계속 돎)</summary>
    /// <remarks>창을 다시 열어 또 시작하면 두 설치가 같은 .part 파일을 써 '사용 중' 오류가 남</remarks>
    private static bool s_installing;
    private bool _demo;            // --demo-setup: UI 확인용, 설정 파일을 안 건드림
    private bool _syncingDrive;

    /// <summary>준비 창을 만들어 드라이브·구성요소 목록을 채움</summary>
    /// <param name="demo">true면 UI 확인용 (설정 파일을 안 건드림)</param>
    public SetupWindow(bool demo = false)
    {
        InitializeComponent();
        UiText.Apply(this);   // XAML 글을 현재 화면 언어로 (뜨기 전에)
        UiText.FillLanguagePicker(CmbUiLanguage);
        Loc.Changed += OnLanguageChanged;
        Closed += (_, _) => Loc.Changed -= OnLanguageChanged;   // 정적 이벤트라 안 떼면 닫힌 창이 남음
        _demo = demo;
        // 안내·단추 이름은 Bind로 넣어 언어를 바꾸면 바로 따라감
        UiText.Bind(TxtNote, System.Windows.Controls.TextBlock.TextProperty, () => ComponentCatalog.FirstRunNote);
        CompList.ItemsSource = _rows;
        ChkColor.IsChecked = App.Settings.InstallColor;   // 창이 뜨기 전이라 ChkColor_Changed는 아무것도 안 함 (IsLoaded)
        PopulateDrives();
        RefreshList();
        Loaded += async (_, _) => await RefreshPcAsync();
    }

    /// <summary>PC 점검 패널과 맞춤 설정을 함께 새로 고침</summary>
    /// <remarks>nvidia-smi는 한 번만 물어 둘이 같이 씀 (멈추면 호출마다 8초 대기). 설치할 것이 없으면 안 물음</remarks>
    private async Task RefreshPcAsync()
    {
        var smi = _rows.Any(r => r.Needed) ? Task.Run(SystemCheck.QueryNvidiaAll) : null;
        try { await CheckRequirementsAsync(smi); } catch { /* 점검 실패는 설치를 막지 않음 */ }
        try { await RefreshTuneAsync(smi); } catch { }
    }

    // ── PC 사양 맞춤 설정: 설치 대상이 있을 때만 보이고 [준비 시작!] 때 적용 ──
    private AutoTune.Plan? _tune;

    /// <summary>맞춤 설정 계획을 만들어 패널에 보임 (설치할 것이 없으면 패널을 숨김)</summary>
    /// <param name="smi">이미 묻기 시작한 nvidia-smi 결과 (null이면 여기서 물음)</param>
    private async Task RefreshTuneAsync(Task<IReadOnlyList<SystemCheck.Gpu>>? smi = null)
    {
        if (!_rows.Any(r => r.Needed)) { PnlTune.Visibility = Visibility.Collapsed; _tune = null; return; }
        var s = App.Settings;
        _tune = await Task.Run(async () => smi != null ? AutoTune.Build(s, await smi) : AutoTune.Build(s));
        TxtTuneHw.Text = Loc.F($"감지: {_tune.HardwareLine}");
        TxtTune.Text = _tune.Summary;
        PnlTune.Visibility = Visibility.Visible;
    }

    /// <summary>드라이브별 SSD/HDD 종류를 알아냄 (볼륨 핸들에 IOCTL_STORAGE_QUERY_PROPERTY, 관리자 권한 불필요)</summary>
    /// <returns>드라이브 루트 경로 → "NVMe SSD"/"SSD"/"HDD" (조회 실패한 드라이브는 빠짐)</returns>
    /// <remarks>탐색 지연 없음 = SSD, 버스 17 = NVMe.
    /// WMI는 안 씀: System.Management.dll이 설치본에 없으면 try 전에 JIT에서 터져 catch로 못 잡음</remarks>
    private static Dictionary<string, string> QueryDriveMedia()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
            try
            {
                char letter = d.Name[0];
                using var h = DriveProbe.OpenVolume(letter);
                if (h.IsInvalid) continue;
                bool? ssd = DriveProbe.HasNoSeekPenalty(h);
                if (ssd == null) continue;
                map[d.RootDirectory.FullName] = ssd.Value
                    ? (DriveProbe.BusType(h) == 17 ? "NVMe SSD" : "SSD")
                    : "HDD";
            }
            catch { }
        }
        return map;
    }

    /// <summary>고정 드라이브 목록을 여유 공간·SSD/HDD 종류와 함께 채움</summary>
    /// <remarks>권장 = 용량이 충분한 SSD 중 여유 최대 (HDD는 모델 로딩이 눈에 띄게 느림)</remarks>
    private void PopulateDrives()
    {
        _syncingDrive = true;
        CmbDrive.Items.Clear();
        var media = QueryDriveMedia();
        long neededBytes = ComponentCatalog.All.Where(_installer.IsWanted).Sum(c => c.ApproxBytes);

        var drives = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .OrderByDescending(d => d.AvailableFreeSpace)
            .ToList();

        bool IsSsd(DriveInfo d) =>
            media.TryGetValue(d.RootDirectory.FullName, out var k) && k.Contains("SSD");
        var best = drives.Where(d => IsSsd(d) && d.AvailableFreeSpace > neededBytes * 1.1)
                         .OrderByDescending(d => d.AvailableFreeSpace)
                         .FirstOrDefault()
                   ?? drives.FirstOrDefault();

        foreach (var d in drives)
        {
            double freeGb = d.AvailableFreeSpace / 1024.0 / 1024 / 1024;
            media.TryGetValue(d.RootDirectory.FullName, out var kind);
            CmbDrive.Items.Add(new ComboBoxItem
            {
                Content = Loc.F($"{d.Name}  —  여유 {freeGb:0}GB") +
                          (string.IsNullOrEmpty(kind) ? "" : $" · {kind}") +
                          (ReferenceEquals(d, best) ? Loc.T("  (권장)") : ""),
                Tag = d.RootDirectory.FullName,
            });
        }
        CmbDrive.Items.Add(new ComboBoxItem { Content = Loc.T("직접 지정한 폴더"), Tag = "" });

        // 현재 RuntimeRoot에 맞는 드라이브를 고름 (없으면 '직접 지정한 폴더')
        var root = Path.GetPathRoot(App.Settings.RuntimeRoot) ?? "";
        var match = CmbDrive.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(it => (string)it.Tag! == root && App.Settings.RuntimeRoot ==
                Path.Combine(root, "NekoManga-runtime"));
        CmbDrive.SelectedItem = match ?? CmbDrive.Items[^1];
        _syncingDrive = false;
        UpdateLocationInfo();
    }

    /// <summary>드라이브를 고르면 그 드라이브의 NekoManga-runtime을 설치 위치로 정함</summary>
    private void CmbDrive_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingDrive || _running || CmbDrive.SelectedItem is not ComboBoxItem it) return;   // 목록을 채우는 중·설치 중이면 무시
        var driveRoot = (string)it.Tag!;
        // '직접 지정한 폴더'(Tag 비움)면 폴더 선택 창을 띄움
        if (driveRoot.Length == 0) { BtnPickRoot_Click(sender, new RoutedEventArgs()); return; }
        SetRoot(Path.Combine(driveRoot, "NekoManga-runtime"));
    }

    /// <summary>설치 위치를 바꾸고 목록·맞춤 패널을 다시 채움</summary>
    /// <param name="path">새 설치 폴더</param>
    private void SetRoot(string path)
    {
        App.Settings.RuntimeRoot = path;
        if (!_demo) App.Settings.Save();
        _installer = new ComponentInstaller(App.Settings);
        RefreshList();
        UpdateLocationInfo();
        _ = RefreshTuneSafeAsync();   // 설치 대상이 바뀌면 맞춤 패널도 다시 (이미 설치된 위치면 숨김)
    }

    /// <summary>맞춤 패널 갱신 (실패는 무시)</summary>
    private async Task RefreshTuneSafeAsync() { try { await RefreshTuneAsync(); } catch { } }

    /// <summary>선택 위치의 전체 경로·필요/여유 용량을 보임 (공간이 부족하면 경고색)</summary>
    private void UpdateLocationInfo()
    {
        // 연결해 둔 ComfyUI가 있으면 그쪽에 깔린다고 알림 (ComponentInstaller.Resolve)
        var linked = App.Settings.LinkedComfyRoot.Trim();
        TxtRoot.Text = Loc.F($"설치 폴더: {App.Settings.RuntimeRoot}")
            + (linked.Length > 0 ? "\n" + Loc.F($"채색·재생성에 쓰는 ComfyUI의 모델·노드는 연결해 둔 ComfyUI에 설치된다냥: {linked}") : "");
        try
        {
            var missing = ComponentCatalog.All.Where(c => _installer.IsWanted(c) && !_installer.IsInstalled(c)).ToList();
            long needed = missing.Sum(c => c.ApproxBytes);
            double needGb = needed / 1024.0 / 1024 / 1024, needMb = needed / 1024.0 / 1024;
            var runtimeDrive = Path.GetPathRoot(App.Settings.RuntimeRoot)!;
            double freeGb = new DriveInfo(runtimeDrive).AvailableFreeSpace / 1024.0 / 1024 / 1024;
            // 드라이브마다 거기에 받을 몫으로 계산 (연결한 ComfyUI가 다른 드라이브면 큰 모델은 그쪽)
            var shortDrives = missing.GroupBy(c => Path.GetPathRoot(_installer.Resolve(c.Target))!, StringComparer.OrdinalIgnoreCase)
                .Where(g => new DriveInfo(g.Key).AvailableFreeSpace <= g.Sum(c => c.ApproxBytes) * 1.1)
                .Select(g => g.Key).ToList();
            bool ok = shortDrives.Count == 0;
            bool onlyRuntimeShort = shortDrives.All(d => string.Equals(d, runtimeDrive, StringComparison.OrdinalIgnoreCase));
            var shortNames = string.Join(", ", shortDrives);
            TxtSpace.Text = needed == 0
                ? Loc.F($"이 위치에 모두 설치돼 있다냥 · 드라이브 여유 {freeGb:0}GB")
                // 0.05GB 미만은 GB로 적으면 0이 됨 (중국어 원고의 모델만 받을 때 23MB) → MB로
                : (needGb < 0.05 ? Loc.F($"필요 공간 약 {needMb:0}MB  /  드라이브 여유 {freeGb:0}GB") : Loc.F($"필요 공간 약 {needGb:0.#}GB  /  드라이브 여유 {freeGb:0}GB"))
                  + (ok ? "" : onlyRuntimeShort ? Loc.T("  ⚠ 공간이 부족하다냥 — 다른 드라이브를 골라 줘냥") : Loc.F($"  ⚠ {shortNames} 드라이브의 공간이 부족하다냥"));
            TxtSpace.Foreground = ok
                ? (System.Windows.Media.Brush)FindResource("NekoText")
                : System.Windows.Media.Brushes.IndianRed;
            BtnInstall.IsEnabled = BtnInstall.IsEnabled && ok;
        }
        catch { TxtSpace.Text = ""; }
    }

    /// <summary>구성요소 목록을 설치 상태에 맞춰 다시 만듦</summary>
    private void RefreshList()
    {
        _rows.Clear();
        foreach (var c in ComponentCatalog.All)
        {
            var installed = _installer.IsInstalled(c);
            bool wanted = _installer.IsWanted(c);   // 채색을 뺐으면 채색 전용은 안 받음
            _rows.Add(new ComponentRow
            {
                Component = c,
                Status = installed ? Loc.T("설치됨 ✓") : wanted ? Loc.T("필요") : Loc.T("선택 안 함"),
                Needed = !installed && wanted,
                Percent = installed ? 100 : 0,
            });
        }
        BtnInstall.IsEnabled = _rows.Any(r => r.Needed);
        if (!BtnInstall.IsEnabled) UiText.Bind(BtnInstall, System.Windows.Controls.ContentControl.ContentProperty, () => Loc.T("모두 준비됨 ✓"));
    }

    /// <summary>'채색도 설치'를 바꾸면 설정에 저장하고 목록·필요 공간·PC 점검을 다시 채움</summary>
    private async void ChkColor_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _running) return;   // 뜨기 전·받는 중에는 무시
        App.Settings.InstallColor = ChkColor.IsChecked == true;
        if (!_demo) App.Settings.Save();
        RefreshList();
        UpdateLocationInfo();
        await RefreshPcAsync();
    }

    /// <summary>설치 폴더를 직접 고름</summary>
    private void BtnPickRoot_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.T("구성요소 설치 위치 (여유 공간 25GB 이상 권장)"),
            SelectedPath = App.Settings.RuntimeRoot,
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            SetRoot(dlg.SelectedPath);
    }

    // ── ComfyUI 묶음 전제 조건 점검 (옛 드라이버는 torch c10.dll 1114 크래시 → 설치 전에 안내) ──
    private SystemCheck.Report? _req;

    /// <summary>ComfyUI 묶음이 설치 대상이면 PC를 점검해 패널에 보임</summary>
    /// <param name="smi">이미 묻기 시작한 nvidia-smi 결과 (null이면 여기서 물음)</param>
    /// <returns>설치를 막는 항목이 있으면 true</returns>
    /// <remarks>smi는 매번 새로 물어 넘길 것 ([다시 확인]·[준비 시작!]은 드라이버를 올린 뒤일 수 있음)</remarks>
    private async Task<bool> CheckRequirementsAsync(Task<IReadOnlyList<SystemCheck.Gpu>>? smi = null)
    {
        bool needComfy = _rows.Any(r => r.Component.ForComfy && r.Needed);
        if (!needComfy) { PnlReq.Visibility = Visibility.Collapsed; _req = null; return false; }
        TxtReqTitle.Text = Loc.T("PC 점검 중이다냥..."); PnlReq.Visibility = Visibility.Visible;
        if (CmbGpu.SelectedItem == null)
            foreach (ComboBoxItem it in CmbGpu.Items) if ((string)it.Tag == App.Settings.GpuVendor) { CmbGpu.SelectedItem = it; break; }
        var vendor = App.Settings.GpuVendor;
        _req = await Task.Run(async () => smi != null ? SystemCheck.CheckForComfy(vendor, await smi) : SystemCheck.CheckForComfy(vendor));
        var r = _req;
        BtnReqDriver.Visibility = r.Items.Any(i => !i.Ok && (i.FixUrl == SystemCheck.DriverUrl || i.FixUrl == SystemCheck.AmdDriverUrl)) ? Visibility.Visible : Visibility.Collapsed;
        BtnReqDriver.Content = r.Items.Any(i => !i.Ok && i.FixUrl == SystemCheck.AmdDriverUrl) ? Loc.T("⬇ AMD 드라이버 받기") : Loc.T("⬇ NVIDIA 드라이버 받기");
        BtnReqVc.Visibility = r.Items.Any(i => !i.Ok && i.FixUrl == SystemCheck.VcRedistUrl) ? Visibility.Visible : Visibility.Collapsed;
        if (r.HasBlocking)
        {
            TxtReqTitle.Text = Loc.T("✖ 채색 엔진(ComfyUI)을 쓰려면 먼저 할 일이 있다냥");
            TxtReq.Text = r.Summary + "\n" + r.BlockedNote;   // 너무 오래된 카드엔 "위 항목을 해결한 뒤…"를 안 붙임 (Report.BlockedNote)
        }
        else if (r.HasWarning)
        {
            TxtReqTitle.Text = Loc.T("⚠ PC 점검 — 설치는 되지만 참고하라냥");
            TxtReq.Text = r.Summary;
        }
        else
        {
            TxtReqTitle.Text = Loc.T("✔ PC 점검 통과");
            // 통과 줄은 설명 맨 앞의 값(드라이버 번호·카드 이름 첫 낱말·용량)만 보임 → 번역에서도 값이 맨 앞에 와야 함 (rules/i18n.md)
            // 일본어는 괄호가 값에 바로 붙어("591.86(十分)") '('에서도 끊음
            TxtReq.Text = string.Join(" · ", r.Items.Select(i => i.Title + " " + i.Detail.Split(' ', '(')[0]));
        }
        return r.HasBlocking;
    }

    /// <summary>그래픽카드 드라이버 받는 페이지를 염</summary>
    private void BtnReqDriver_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            _req != null && _req.Items.Any(i => !i.Ok && i.FixUrl == SystemCheck.AmdDriverUrl) ? SystemCheck.AmdDriverUrl : SystemCheck.DriverUrl) { UseShellExecute = true });

    /// <summary>그래픽카드 종류를 바꾸면 저장하고 PC 점검을 다시 함</summary>
    private async void CmbGpu_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CmbGpu.SelectedItem is not ComboBoxItem it || _running) return;
        var tag = (string)it.Tag;
        if (tag == App.Settings.GpuVendor) return;
        App.Settings.GpuVendor = tag; if (!_demo) App.Settings.Save();
        await RefreshPcAsync();
    }
    /// <summary>VC++ 런타임 받는 페이지를 염</summary>
    private void BtnReqVc_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SystemCheck.VcRedistUrl) { UseShellExecute = true });
    /// <summary>[다시 확인]: PC 점검과 맞춤 설정을 같이 새로 고침</summary>
    /// <remarks>맞춤 설정도 새로 해야 드라이버·카드를 바꾼 뒤 창을 열 때의 옛 계획이 적용되지 않음</remarks>
    private async void BtnReqRecheck_Click(object sender, RoutedEventArgs e) { if (!_running) await RefreshPcAsync(); }

    /// <summary>[준비 시작!]: 전제 조건 점검 → 맞춤 설정 적용 → 필요한 구성요소를 차례로 내려받음</summary>
    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        if (s_installing)
        {
            UiText.Bind(TxtNote, System.Windows.Controls.TextBlock.TextProperty, () => Loc.T("이미 설치가 진행 중이다냥 — 끝난 뒤에 이 창을 다시 열어 줘냥."));
            return;
        }
        _running = s_installing = true;
        bool comfyTouched = false;   // 채색 엔진 쪽을 하나라도 깔았으면 true (끝나면 떠 있던 엔진을 끔)
        BtnInstall.IsEnabled = false;
        CmbGpu.IsEnabled = false;   // 받는 도중엔 잠금 (바꾸면 저장 안 되고 콤보만 달라져 혼란)
        ChkColor.IsEnabled = false;
        UiText.Bind(BtnSkip, System.Windows.Controls.ContentControl.ContentProperty, () => Loc.T("숨기기"));

        var progress = new Progress<InstallProgress>(p =>
        {
            var row = _rows.FirstOrDefault(r => r.Component.Id == p.ComponentId);
            if (row == null) return;
            row.Status = p.Message;
            row.Percent = p.Percent;
        });

        try
        {
            // 엔진 묶음 전제 조건이 안 맞으면 그 묶음만 건너뛰고(내장 엔진은 설치) 안내를 남김
            // nvidia-smi는 여기서 한 번만 새로 물어 점검과 설치기의 묶음 고르기가 같은 답을 씀 (드라이버를 올린 뒤일 수 있음)
            var smi = _rows.Any(r => r.Component.ForComfy && r.Needed) ? Task.Run(SystemCheck.QueryNvidiaAll) : null;
            bool blocked = await CheckRequirementsAsync(smi);
            string? detectedVendor = smi != null ? await Task.Run(async () => SystemCheck.DetectVendor(await smi).Vendor) : null;
            if (blocked)
                foreach (var row in _rows.Where(r => r.Component.ForComfy && r.Needed)) { row.Needed = false; row.Blocked = true; row.Status = Loc.T("조건 미충족 — 위 안내를 보라냥"); }

            // PC 사양 맞춤 설정 적용 (체크했을 때만, demo는 저장 안 함)
            if (ChkTune.IsChecked == true && _tune is { Changes.Count: > 0 })
            {
                AutoTune.Apply(App.Settings, _tune);
                if (!_demo) App.Settings.Save();
                TxtTune.Text = Loc.F($"적용했다냥:\n{_tune.Summary}");
            }
            // 채색을 빼고 설치하면 자동 채색도 끔 (켜 두면 첫 작업이 채색 노드 미설치로 멈춤)
            // 채색 쪽이 이미 깔려 있으면 (체크만 끈 경우) 그대로 둠
            if (!App.Settings.InstallColor && App.Settings.EnableAutoColor && NekoManga.Core.Pipeline.PipelineRunner.MissingColorPart(App.Settings) != null)
            {
                App.Settings.EnableAutoColor = false;
                if (!_demo) App.Settings.Save();
            }

            foreach (var row in _rows.Where(r => r.Needed).ToList())
            {
                row.Status = Loc.T("내려받는 중이다냥");
                try { await _installer.InstallAsync(row.Component, progress, CancellationToken.None, detectedVendor); }
                catch { row.Status = Loc.T("실패 — 다시 시도해 줘냥"); row.Percent = 0; throw; }
                // 설치가 끝난 뒤에 Needed를 내림 (먼저 내리면 실패한 행이 다시 눌러도 건너뛰어짐)
                row.Needed = false;
                comfyTouched |= row.Component.ForComfy;
                row.Status = Loc.T("설치됨 ✓");
                row.Percent = 100;
            }
            bool leftover = _rows.Any(r => r.Blocked);   // 건너뛴 행이 남았으면 true (아래에서 다시 '필요'로 돌림)
            // 너무 오래된 카드엔 "위 조건을 해결한 뒤…"를 안 붙임, 해결할 조건이 없음 (Report.LeftoverNote)
            // 연결한 ComfyUI는 앱이 안 끔 (StopStaleEngineAsync) → 켜져 있으면 새 노드를 모르니 다시 켜라고 알림
            bool restartLinked = comfyTouched && !string.IsNullOrWhiteSpace(App.Settings.LinkedComfyRoot);
            UiText.Bind(TxtNote, System.Windows.Controls.TextBlock.TextProperty, () => leftover ? (_req ?? new SystemCheck.Report([])).LeftoverNote
                                                                     : Loc.T("준비 끝이다냥! 이제 바로 쓸 수 있다냥 (ﾉ´ヮ`)ﾉ*:･ﾟ✧")
                                                                       + (restartLinked ? "\n" + Loc.T("연결해 둔 ComfyUI가 켜져 있으면 껐다 켜 줘냥 — 새 노드는 다시 켜야 보인다냥.") : ""));
            UiText.Bind(BtnSkip, System.Windows.Controls.ContentControl.ContentProperty, () => Loc.T("시작하기"));
            if (leftover) { foreach (var row in _rows.Where(r => r.Blocked)) { row.Blocked = false; row.Needed = true; row.Status = Loc.T("필요"); } BtnInstall.IsEnabled = true; }
            else UiText.Bind(BtnInstall, System.Windows.Controls.ContentControl.ContentProperty, () => Loc.T("모두 준비됨 ✓"));
        }
        catch (Exception ex)
        {
            var problem = ex.Message;
            UiText.Bind(TxtNote, System.Windows.Controls.TextBlock.TextProperty, () => Loc.F($"문제가 생겼다냥: {problem}"));
            // 건너뛴 행도 '필요'로 되돌림 (아니면 다시 눌러도 건너뜀)
            foreach (var row in _rows.Where(r => r.Blocked)) { row.Blocked = false; row.Needed = true; row.Status = Loc.T("필요"); }
            BtnInstall.IsEnabled = true;
        }
        finally
        {
            if (comfyTouched && !_demo) await StopStaleEngineAsync();
            _running = s_installing = false;
            CmbGpu.IsEnabled = true;
            ChkColor.IsEnabled = true;
        }
    }

    /// <summary>노드·패키지를 깐 뒤 떠 있던 채색 엔진을 끔 (ComfyUI는 뜰 때 읽은 노드만 앎)</summary>
    /// <remarks>안 끄면 다음 작업이 그 엔진을 다시 써서 방금 깐 노드를 몰라 '워크플로 검증 실패'가 남</remarks>
    private static async Task StopStaleEngineAsync()
    {
        try
        {
            // 연결한 ComfyUI(사용자 것)와 작업이 쓰는 중인 엔진은 그대로 둠
            if (!string.IsNullOrWhiteSpace(App.Settings.LinkedComfyRoot) || NekoManga.Core.Comfy.EngineManager.InUse) return;
            await Task.Run(() => NekoManga.Core.Comfy.EngineManager.Stop(App.Settings));
        }
        catch { /* 못 꺼도 설치는 끝남 (설정의 엔진 끄기로 끌 수 있음) */ }
    }

    /// <summary>창을 닫음 (받는 중이면 [숨기기]라 설치는 계속 돎)</summary>
    private void BtnSkip_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>화면 언어 칸에서 고르면 저장·적용</summary>
    private void UiLanguage_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsLoaded) UiText.ApplyPicked(CmbUiLanguage, save: !_demo);   // 바뀌면 아래 OnLanguageChanged가 옴
    }

    /// <summary>화면 언어가 바뀌면 코드가 채운 글(상태·드라이브·PC 점검·안내)을 다시 채움 (XAML 글은 UiText 담당)</summary>
    /// <remarks>받는 중에는 목록을 다시 만들지 않음 (진행 중인 행이 사라짐), 그때 나오는 글부터 새 언어</remarks>
    private async void OnLanguageChanged()
    {
        // UI 스레드가 아니면 넘겨서 다시 부름
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.InvokeAsync(OnLanguageChanged); return; }
        foreach (System.Windows.Controls.ComboBoxItem item in CmbUiLanguage.Items)
            if ((string)item.Tag == Loc.Lang && !item.IsSelected) item.IsSelected = true;   // 설정 창에서 바꿨을 때 이 칸도 맞춤
        if (_running) return;
        try
        {
            PopulateDrives();
            RefreshList();
            await RefreshPcAsync();
        }
        catch { /* 실패해도 창은 쓸 수 있음 (점검은 [다시 확인]에서 다시 함) */ }
    }
}
