using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;
using NekoManga.Core;

namespace NekoManga.App;

// 채색 탭: 표지 색 참조 (끌어다 놓기·찾기·미리보기·색 태그 뽑기)
public partial class SettingsWindow
{
    /// <summary>파일을 끌어 오면 복사 커서를 보임</summary>
    private void RefDropZone_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>놓은 파일을 표지로 지정</summary>
    private void RefDropZone_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            TxtColorRefImage.Text = files[0];
            TxtColorRefTags.Text = "";   // 표지가 바뀌면 캐시된 태그는 무효
        }
    }

    /// <summary>표지 경로가 바뀌면 미리보기를 갱신</summary>
    private void TxtColorRefImage_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => UpdateRefPreview();

    /// <summary>등록된 표지의 미리보기를 드롭존에 띄움 (없으면 안내 문구)</summary>
    private void UpdateRefPreview()
    {
        var path = TxtColorRefImage.Text.Trim();
        System.Windows.Media.Imaging.BitmapImage? bmp = null;
        if (File.Exists(path))
            try
            {
                bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // 파일 잠금 방지
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelHeight = 256;
                bmp.EndInit();
                bmp.Freeze();
            }
            catch { bmp = null; }
        ImgRefPreview.Source = bmp;
        TxtRefDropHint.Visibility = bmp == null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>찾기 창에서 고른 파일을 표지로 지정</summary>
    private void BtnRefBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.OpenFileDialog
        {
            Title = Loc.T("컬러 표지/참고 일러스트 고르기"),
            Filter = Loc.T("이미지") + "|*.png;*.jpg;*.jpeg;*.webp;*.bmp|" + Loc.T("모든 파일") + "|*.*",
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            TxtColorRefImage.Text = dlg.FileName;
            TxtColorRefTags.Text = "";   // 표지가 바뀌면 캐시된 태그는 무효
        }
    }

    /// <summary>표지에서 색 태그를 뽑아 칸에 채움</summary>
    private async void BtnRefExtract_Click(object sender, RoutedEventArgs e)
    {
        var path = TxtColorRefImage.Text.Trim();
        if (!File.Exists(path))
        {
            TxtColorRefTags.Text = "";
            System.Windows.MessageBox.Show(Loc.T("먼저 표지 이미지를 골라 줘냥."), Loc.T("색 뽑기"));
            return;
        }
        BtnRefExtract.IsEnabled = false;
        var old = BtnRefExtract.Content;
        BtnRefExtract.Content = Loc.T("뽑는 중이다냥...");
        try
        {
            // 입력칸의 경로로 뽑음 (창을 닫기 전이라 설정엔 아직 저장 전일 수 있음)
            var s = App.Settings;
            var tags = await NekoManga.Core.Comfy.ColorRefHelper.ExtractAsync(
                s, path, new Progress<string>(m => BtnRefExtract.Content = m));
            TxtColorRefTags.Text = tags.Length > 0 ? tags : "";
            if (tags.Length == 0)
                System.Windows.MessageBox.Show(Loc.T("색 태그를 찾지 못했다냥 — 컬러 이미지가 맞는지 확인해 줘냥."), Loc.T("색 뽑기"));
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(Loc.T("색 뽑기 실패다냥: ") + ex.Message, Loc.T("색 뽑기"));
        }
        finally
        {
            BtnRefExtract.IsEnabled = true;
            BtnRefExtract.Content = old;
        }
    }
}
