using System.Xml.Linq;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>설정을 켜라고 안내하는 글이 설정 창의 칸 이름을 그대로 부르는지 — 세 언어 (설정 창 XAML의 글과 Core의 안내 글)</summary>
[Collection(EnvCollection.Name)]
public class SettingNameTests
{
    /// <summary>입력: 설정 창 칸의 x:Name / 반환: 그 칸의 Content (XAML에 적은 한국어)</summary>
    private static string SettingsLabel(string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var xaml = Path.Combine(LocSourceScan.FindRoot(), "src", "NekoManga.App", "SettingsWindow.xaml");
        return XDocument.Load(xaml).Descendants().Single(e => (string?)e.Attribute(x + "Name") == name).Attribute("Content")!.Value;
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("ja")]
    public void PlaceUnfittedHint_NamesTheCheckboxAsTheSettingsWindowShowsIt(string lang)
    {
        // 지운 바탕이 안 맞아 넣지 않은 제목의 경고는 그 설정 칸을 켜라고 함 — 이름이 다르면 칸을 못 찾음
        string label = SettingsLabel("ChkTitlePlaceUnfitted");
        try
        {
            Loc.SetLanguage(lang);
            string hint = TextSendRun.Why(new SfxDrawException("건너뛴 까닭") { Skip = SfxEraseSkip.NoFit }, offerPlacing: true);
            Assert.Contains(Loc.T(label), hint);
        }
        finally { Loc.SetLanguage("ko"); }
    }


    /// <summary>입력: 설정 창 칸의 x:Name / 반환: 그 칸의 ToolTip (XAML에 적은 한국어)</summary>
    private static string SettingsToolTip(string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var xaml = Path.Combine(LocSourceScan.FindRoot(), "src", "NekoManga.App", "SettingsWindow.xaml");
        return XDocument.Load(xaml).Descendants().Single(e => (string?)e.Attribute(x + "Name") == name).Attribute("ToolTip")!.Value;
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("ja")]
    public void DialogueChatGptMaskNotice_NamesTheCheckboxAsTheSettingsWindowShowsIt(string lang)
    {
        // 보내기 전 가리기 때문에 대사를 ChatGPT로 안 보낸다는 알림은 그 설정 칸의 이름을 그대로 부름
        string label = SettingsLabel("ChkSfxSendMask");
        try
        {
            Loc.SetLanguage(lang);
            Assert.Contains(Loc.T(label), NekoManga.Core.Engine.ChatGptTranslator.MaskNotice);
        }
        finally { Loc.SetLanguage("ko"); }
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("ja")]
    public void DialogueChatGptToolTip_NamesTheMaskCheckboxAsTheSettingsWindowShowsIt(string lang)
    {
        // 대사를 ChatGPT로 번역하는 칸의 도움말은 같이 못 쓰는 칸(보내기 전 가리기)의 이름을 그대로 부름
        string label = SettingsLabel("ChkSfxSendMask"), tip = SettingsToolTip("ChkDialogueChatGpt");
        try
        {
            Loc.SetLanguage(lang);
            Assert.Contains(Loc.T(label), Loc.T(tip));
        }
        finally { Loc.SetLanguage("ko"); }
    }
}
