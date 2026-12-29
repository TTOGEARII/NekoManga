using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using NekoManga.Core;
using NekoManga.Core.Gallery;

namespace NekoManga.App;

/// <summary>설정 창 — 갤러리 찾기 카드: 켬·끔, 사이트 고르기(목록·직접 입력)와 [연결 확인], 받는 폴더, 자동 완성에 쓰는 태그 목록</summary>
public partial class SettingsWindow
{
    private string _galleryRoot = "";                  // 고른 받는 폴더 (비면 내려받기 폴더 안)
    private CancellationTokenSource? _galleryCheck;    // 도는 연결 확인

    /// <summary>카드의 칸을 채움. 주소 칸을 벗어나면 붙여 넣은 주소에서 호스트 이름만 남김</summary>
    private void LoadGallery(AppSettings s)
    {
        ChkGallery.IsChecked = s.GalleryEnabled;
        TxtGallerySite.Text = s.GallerySite;
        TxtGalleryData.Text = s.GalleryData;
        // 목록의 사이트를 '직접 입력' 앞에 넣고, 저장된 주소가 목록의 것이면 그 줄을 고름
        for (int i = 0; i < GallerySites.All.Count; i++) CmbGallerySite.Items.Insert(i, new ComboBoxItem { Content = GallerySites.All[i].Name, Tag = GallerySites.All[i] });
        var listed = GallerySites.Find(s.GallerySite, s.GalleryData);
        CmbGallerySite.SelectedIndex = listed == null ? CmbGallerySite.Items.Count - 1 : GallerySites.All.ToList().IndexOf(listed);
        ShowGalleryRoot(s.GalleryRoot);
        ShowGalleryNames();
        foreach (var box in new[] { TxtGallerySite, TxtGalleryData })
        {
            box.TextChanged += (_, _) => ClearCheck(TxtGalleryCheck);   // 고친 주소에 지난 확인 결과가 남지 않게
            box.LostFocus += (_, _) => { if (GalleryAddress.Host(box.Text) is { Length: > 0 } host && host != box.Text) box.Text = host; };
        }
    }

    /// <summary>사이트 고르기: 목록의 사이트면 그 주소를 채우고 주소 칸을 감춤, '직접 입력'이면 주소 칸을 보임</summary>
    private void CmbGallerySite_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var listed = (CmbGallerySite.SelectedItem as ComboBoxItem)?.Tag as GallerySitePreset;
        if (listed != null) (TxtGallerySite.Text, TxtGalleryData.Text) = (listed.Site, listed.Data);
        PnlGalleryAddress.Visibility = listed == null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>카드의 칸을 설정에 씀 (주소로 못 읽는 글은 안 넣은 것으로)</summary>
    private void SaveGallery(AppSettings s)
    {
        s.GalleryEnabled = ChkGallery.IsChecked == true;
        s.GallerySite = GalleryAddress.Host(TxtGallerySite.Text);
        s.GalleryData = GalleryAddress.Host(TxtGalleryData.Text);
        s.GalleryRoot = _galleryRoot;
    }

    /// <summary>[연결 확인]: 넣은 주소로 목록·작품 정보·표지 하나가 읽히는지 봄</summary>
    private async void BtnGalleryCheck_Click(object sender, RoutedEventArgs e)
    {
        ClearCheck(TxtGalleryCheck);
        string site = GalleryAddress.Host(TxtGallerySite.Text), data = GalleryAddress.Host(TxtGalleryData.Text);
        if (site.Length == 0 || data.Length == 0)
        {
            ShowCheck(TxtGalleryCheck, false, Loc.T("사이트 주소와 자료 주소를 둘 다 넣어 줘냥"));
            return;
        }
        await CheckingAsync(BtnGalleryCheck, async () =>
        {
            using var cts = _galleryCheck = new CancellationTokenSource();
            try
            {
                var problem = await Task.Run(() => GalleryWindow.NewSite(site, data).CheckAsync(cts.Token), cts.Token);
                ShowCheck(TxtGalleryCheck, problem == null, problem ?? Loc.T("잘 읽힌다냥"));
            }
            catch (OperationCanceledException) { }   // 창을 닫음
            catch (Exception ex) { ShowCheck(TxtGalleryCheck, false, ex.Message); }
            finally { _galleryCheck = null; }
        });
    }

    /// <summary>받는 폴더를 둘 곳 고르기</summary>
    private void BtnGalleryRoot_Click(object sender, RoutedEventArgs e)
    {
        if (GalleryWindow.PickRoot(new AppSettings { GalleryRoot = _galleryRoot }) is { } picked) ShowGalleryRoot(GalleryFolders.RootIn(picked));
    }

    /// <summary>태그 목록 파일 고르기</summary>
    private async void BtnGalleryNames_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("태그 목록") + "|*.txt;*.json|" + Loc.T("모든 파일") + "|*.*" };
        if (dlg.ShowDialog(this) == true) await UseNamesAsync(dlg.FileName);
    }

    /// <summary>입력: 고른 파일 / 기능: 태그 목록으로 읽히면 앱의 자리에 사본을 둠 (고르는 즉시 — 못 읽으면 까닭을 보이고 있던 목록은 그대로)</summary>
    internal async Task UseNamesAsync(string file)
    {
        BtnGalleryNames.IsEnabled = false;
        try
        {
            var names = await Task.Run(() => GalleryNameList.Import(file, GalleryFolders.Names));
            TxtGalleryNames.Text = Loc.F($"이름 {names.Count:N0}개를 넣었다냥");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { TxtGalleryNames.Text = ex.Message; }
        finally { BtnGalleryNames.IsEnabled = true; }
    }

    /// <summary>태그 목록을 넣어 뒀는지 보임</summary>
    private void ShowGalleryNames()
    {
        var kept = new FileInfo(GalleryFolders.Names);
        TxtGalleryNames.Text = kept.Exists ? Loc.F($"넣어 둔 목록이 있다냥 ({kept.LastWriteTime:yyyy-MM-dd})") : Loc.T("없음");
    }

    /// <summary>입력: 고른 받는 폴더 (비면 기본 자리) / 기능: 칸에 지금 쓸 자리를 보임</summary>
    private void ShowGalleryRoot(string root)
    {
        _galleryRoot = root;
        TxtGalleryRoot.Text = GalleryFolders.InUse(new AppSettings { GalleryRoot = root });
    }
}
