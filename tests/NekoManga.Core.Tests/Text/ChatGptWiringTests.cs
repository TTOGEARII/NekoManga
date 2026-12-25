using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>대사 ChatGPT 번역을 작업에 꽂는 자리 — 옵션에 쪽 그림·상자 싣기, 읽는 차례로 상자 맞추기, 작업의 번역기 고르기·닫기</summary>
public class ChatGptWiringTests
{
    /// <summary>받은 옵션을 적어 두는 번역기</summary>
    private sealed class Recorder : ITranslator
    {
        public readonly List<TranslateOptions> Options = [];

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct) =>
            TranslateAsync(texts, sourceLang, targetLang, TranslateOptions.None, ct);

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
        {
            Options.Add(options);
            return Task.FromResult<IReadOnlyList<string>>([.. texts.Select(t => "번역:" + t)]);
        }
    }

    /// <summary>닫힌 횟수를 세는 번역기 (Fails면 닫다가 던짐)</summary>
    private sealed class Closable : ITranslator, IAsyncDisposable
    {
        public int Closed;
        public bool Fails;

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([.. texts]);

        public ValueTask DisposeAsync()
        {
            Closed++;
            return Fails ? ValueTask.FromException(new IOException("닫다가 끊김")) : default;
        }
    }

    [Fact]
    public async Task TranslateInReadingOrder_BoxesFollowTheLines()
    {
        // 쪽 그림을 보는 번역기에 넘기는 상자도 줄과 같은 차례여야 함 (오른쪽 위부터)
        Rect[] boxes = [new(150, 490, 120, 300), new(440, 460, 120, 300), new(500, 60, 200, 120)];
        var tr = new Recorder();
        var opts = TranslateOptions.None with { Boxes = boxes };

        var got = await EmbeddedTranslator.TranslateInReadingOrderAsync(tr, ["왼쪽", "오른쪽", "맨 위"], boxes, opts, "ja", "ko", CancellationToken.None);

        Assert.Equal([boxes[2], boxes[1], boxes[0]], tr.Options[0].Boxes!);
        Assert.Equal(["번역:왼쪽", "번역:오른쪽", "번역:맨 위"], got);
    }

    [Fact]
    public async Task TranslateInReadingOrder_NoBoxesInTheOptions_StaysEmpty()
    {
        Rect[] boxes = [new(150, 490, 120, 300), new(440, 460, 120, 300)];
        var tr = new Recorder();

        await EmbeddedTranslator.TranslateInReadingOrderAsync(tr, ["왼쪽", "오른쪽"], boxes, TranslateOptions.None, "ja", "ko", CancellationToken.None);

        Assert.Null(tr.Options[0].Boxes);
    }


    [Fact]
    public async Task TranslateInReadingOrder_BoxesInTheOptionsDoNotMatchTheLines_Dropped()
    {
        // 줄 수와 안 맞는 상자는 차례를 못 맞추니 넘기지 않음 (번역기가 쪽 그림 없이 온 요청으로 다룸)
        Rect[] boxes = [new(150, 490, 120, 300), new(440, 460, 120, 300)];
        var tr = new Recorder();
        var opts = TranslateOptions.None with { Boxes = [boxes[0]] };

        await EmbeddedTranslator.TranslateInReadingOrderAsync(tr, ["왼쪽", "오른쪽"], boxes, opts, "ja", "ko", CancellationToken.None);

        Assert.Null(tr.Options[0].Boxes);
    }

    [Fact]
    public void DialogueOptions_WithScan_CarriesBoxesAndSizes()
    {
        Rect[] boxes = [new(800, 100, 100, 200), new(0, 1400, 200, 100)];

        var o = EmbeddedTranslator.DialogueOptions(new AppSettings(), [], [], boxes, new Size(1000, 1500), pageImage: null, scan: ([7, 8], 500, 750));

        Assert.Equal([7, 8], o.Scan!);
        Assert.Equal((500, 750), o.ScanSize);
        Assert.Equal((1000, 1500), o.PageSize);
        Assert.Equal(boxes, o.Boxes!);
        // 다른 번역기에 가는 쪽 그림은 제 설정대로
        Assert.Null(o.PageImage);
    }

    [Fact]
    public void DialogueOptions_WithoutScan_LeavesTheScanFieldsEmpty()
    {
        var o = EmbeddedTranslator.DialogueOptions(new AppSettings { TranslateSendImage = true }, [], [], [new Rect(1, 2, 3, 4)], new Size(10, 10), pageImage: [9]);

        Assert.Null(o.Scan);
        Assert.Null(o.Boxes);
        Assert.Equal((0, 0), o.ScanSize);
        Assert.Equal([9], o.PageImage!);
    }

    [Fact]
    public void ScanJpeg_PageWithinTheLimit_KeepsItsSize()
    {
        using var page = new Mat(300, 200, MatType.CV_8UC3, Scalar.All(180));

        var (jpeg, width, height) = EmbeddedTranslator.ScanJpeg(page);

        Assert.Equal((200, 300), (width, height));
        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        using var back = Cv2.ImDecode(jpeg, ImreadModes.Color);
        Assert.Equal((200, 300), (back.Width, back.Height));
    }

    [Fact]
    public void ScanJpeg_HugePage_ShrunkToTheVisionLimit()
    {
        // 그림을 읽는 모델이 원래 크기로 받는 한도(32px 조각 만 개)를 넘는 쪽은 그 안으로 줄임
        using var page = new Mat(4400, 3000, MatType.CV_8UC3, Scalar.All(180));

        var (jpeg, width, height) = EmbeddedTranslator.ScanJpeg(page);

        Assert.Equal((2623, 3848), (width, height));
        using var back = Cv2.ImDecode(jpeg, ImreadModes.Color);
        Assert.Equal((2623, 3848), (back.Width, back.Height));
    }


    /// <summary>JPEG을 풀어 한가운데 밝기를 봄</summary>
    private static int CenterGray((byte[] Jpeg, int Width, int Height) scan)
    {
        using var back = Cv2.ImDecode(scan.Jpeg, ImreadModes.Grayscale);
        return back.At<byte>(back.Height / 2, back.Width / 2);
    }

    [Fact]
    public void ScanOf_NoManuscript_UsesThePageItself()
    {
        using var page = new Mat(90, 60, MatType.CV_8UC3, Scalar.All(200));

        var scan = EmbeddedTranslator.ScanOf(page, null);

        Assert.NotNull(scan);
        Assert.Equal((60, 90), (scan.Value.Width, scan.Value.Height));
        Assert.InRange(CenterGray(scan.Value), 195, 205);
    }

    [Fact]
    public void ScanOf_ManuscriptOfTheSameSize_UsesTheManuscript()
    {
        // 검열을 지운 그림이 아니라 지우기 전의 원고를 보냄
        using var dir = new TempDir();
        using var page = new Mat(90, 60, MatType.CV_8UC3, Scalar.All(200));
        using var manuscript = new Mat(90, 60, MatType.CV_8UC3, Scalar.All(60));
        ImgIo.Write(dir.At("원고.png"), manuscript);

        var scan = EmbeddedTranslator.ScanOf(page, dir.At("원고.png"));

        Assert.NotNull(scan);
        Assert.InRange(CenterGray(scan.Value), 55, 65);
    }

    [Theory]
    [InlineData(30, 90)]
    [InlineData(60, 45)]
    public void ScanOf_ManuscriptOfAnotherSize_SendsNothing(int width, int height)
    {
        // 원고를 못 쓰면 검열을 지운 그림을 대신 보내지 않음 (그 쪽은 고른 번역기로). 폭만·높이만 달라도 못 씀
        using var dir = new TempDir();
        using var page = new Mat(90, 60, MatType.CV_8UC3, Scalar.All(200));
        using var manuscript = new Mat(height, width, MatType.CV_8UC3, Scalar.All(60));
        ImgIo.Write(dir.At("m.png"), manuscript);

        Assert.Null(EmbeddedTranslator.ScanOf(page, dir.At("m.png")));
    }

    [Fact]
    public void ScanOf_ManuscriptUnreadable_SendsNothing()
    {
        using var dir = new TempDir();
        using var page = new Mat(90, 60, MatType.CV_8UC3, Scalar.All(200));
        File.WriteAllBytes(dir.At("broken.png"), [1, 2, 3]);

        Assert.Null(EmbeddedTranslator.ScanOf(page, dir.At("broken.png")));
        Assert.Null(EmbeddedTranslator.ScanOf(page, dir.At("없는 파일.png")));
    }

    [Fact]
    public void DialogueOptions_ScanWithoutAPicture_StillCarriesTheBoxes()
    {
        // 더 안 묻는 작업·원고를 못 쓴 쪽: 그림은 없어도 대사 쪽임은 알림 (번역기가 쪽을 셈)
        Rect[] boxes = [new(1, 2, 3, 4)];

        var o = EmbeddedTranslator.DialogueOptions(new AppSettings(), [], [], boxes, new Size(10, 10), pageImage: null, scan: (null, 0, 0));

        Assert.Null(o.Scan);
        Assert.Equal(boxes, o.Boxes!);
        Assert.Equal((10, 10), o.PageSize);
    }

    /// <summary>세션을 여는 자리의 대역: 불리면 안 됨 (진짜 세션을 여는 자리를 시험에 남기지 않음)</summary>
    private static Task<IDialogueCodex> NoSession(AppSettings s, CancellationToken ct) => throw new InvalidOperationException("세션을 열면 안 되는 시험");

    [Fact]
    public void IsLlm_ChatGptTranslator_FollowsTheWrappedTranslator()
    {
        // 효과음 표시 부탁·쪽 그림·늦게 넣는 블록의 판정이 감싼 번역기만 쓸 때와 같아야 함
        var on = new AppSettings { TranslateDialogueChatGpt = true };

        Assert.False(TranslatorFactory.IsLlm(ChatGptTranslator.For(on, new GoogleTranslator(), NoSession)));
        Assert.True(TranslatorFactory.IsLlm(ChatGptTranslator.For(on, new RotatingTranslator([]), NoSession)));
    }

    [Fact]
    public void EngineLabel_ChatGptOn_NamesChatGptFirst()
    {
        var off = new AppSettings();
        var on = new AppSettings { TranslateDialogueChatGpt = true };

        Assert.DoesNotContain("ChatGPT", TranslatorFactory.EngineLabel(off));
        Assert.Equal("ChatGPT + " + TranslatorFactory.EngineLabel(off), TranslatorFactory.EngineLabel(on));
    }


    [Fact]
    public void EngineLabel_ChatGptOnButNoLongerAsking_NamesTheChosenTranslatorOnly()
    {
        var on = new AppSettings { TranslateDialogueChatGpt = true };

        Assert.Equal(TranslatorFactory.EngineLabel(new AppSettings()), TranslatorFactory.EngineLabel(on, chatGpt: false));
    }

    [Fact]
    public void FillSettings_TurnsChatGptOff()
    {
        // 번역본에서 못 가져온 글을 번역해 넣는 길은 그대로 (고른 번역기만)
        var fill = PipelineRunner.FillSettings(new AppSettings { TranslateDialogueChatGpt = true });

        Assert.False(fill.TranslateDialogueChatGpt);
    }

    [Fact]
    public void JobTranslatorFor_ChatGptOn_WrapsTheChosenTranslator()
    {
        var s = new AppSettings { TranslateDialogueChatGpt = true };

        var chat = Assert.IsType<ChatGptTranslator>(EmbeddedTranslator.JobTranslatorFor(s));

        Assert.Equal(TranslatorFactory.Create(s).GetType(), chat.Inner.GetType());
    }

    [Fact]
    public void JobTranslatorFor_ChatGptOff_IsTheChosenTranslator()
    {
        var s = new AppSettings();

        Assert.Equal(TranslatorFactory.Create(s).GetType(), EmbeddedTranslator.JobTranslatorFor(s).GetType());
    }

    [Fact]
    public async Task CloseJob_DisposesTheJobTranslator()
    {
        using var dir = new TempDir();
        var s = new AppSettings { RuntimeRoot = dir.At("rt") };
        using var env = new OnnxEnv(s);
        var closable = new Closable();
        var t = new EmbeddedTranslator(s, env) { MakeJobTranslator = _ => closable };
        Assert.Same(closable, t.JobTranslator());

        await t.CloseJobAsync();

        Assert.Equal(1, closable.Closed);
    }

    [Fact]
    public async Task CloseJob_NothingTranslatedYet_DoesNothing()
    {
        using var dir = new TempDir();
        var s = new AppSettings { RuntimeRoot = dir.At("rt") };
        using var env = new OnnxEnv(s);
        int made = 0;
        var t = new EmbeddedTranslator(s, env) { MakeJobTranslator = _ => { made++; return new Closable(); } };

        await t.CloseJobAsync();

        Assert.Equal(0, made);
    }


    [Fact]
    public async Task CloseJob_ClosingFails_DoesNotThrow()
    {
        // 작업의 뒷정리 도중에 부름: 닫기가 실패해도 남은 정리가 돌아야 함
        using var dir = new TempDir();
        var s = new AppSettings { RuntimeRoot = dir.At("rt") };
        using var env = new OnnxEnv(s);
        var closable = new Closable { Fails = true };
        var t = new EmbeddedTranslator(s, env) { MakeJobTranslator = _ => closable };
        t.JobTranslator();

        await t.CloseJobAsync();

        Assert.Equal(1, closable.Closed);
    }
}
