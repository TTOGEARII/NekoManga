using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.LibraryTestHelpers;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>BookRunner — 번역 줄의 작품 하나를 진짜 러너로 돎. 감지·복원·번역 단계만 대역(모델 없음)이고 쪽의 끝 판정·검토 넘기기·멈춤은 진짜.
/// 끝 판정이 틀리면 번역에 실패한 쪽이 끝난 쪽으로 적혀 다시는 안 돌고, 검토를 못 넘기면 줄이 그 쪽에서 영영 멈춰 섬</summary>
public class BookRunnerTests
{
    private const int W = 60, H = 40;
    private static readonly Rect TextAt = new(10, 8, 20, 12);
    private static readonly Rect BarAt = new(35, 25, 15, 6);

    private sealed class Steps : IProgress<BookStep>
    {
        public readonly List<BookStep> Seen = [];
        public void Report(BookStep value) { lock (Seen) Seen.Add(value); }
    }

    /// <summary>사용자의 설정: 번역 끔·고정 출력 폴더·학습 재료 켬 (줄이 작품마다의 사본에서 바꿀 것들)</summary>
    private static AppSettings User(TempDir t, bool decensor = false)
    {
        var s = new AppSettings
        {
            EnableTranslate = false, EnableDecensor = decensor, EnableAutoColor = false, DecensorMode = "Basic", DecensorReview = false, ReuseStoredMasks = true,
            CollectCorrections = true, OnnxGpu = "Off", RuntimeRoot = t.At("runtime"), OutputRoot = t.At("fixed"), TranslateTarget = "ko",
            TranslateChapterReview = false, TitleAutoTranslate = false,
        };
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        return s;
    }

    /// <summary>쪽이 n장인 작품과 그 작업 (쪽은 진짜 그림 파일)</summary>
    private static BookJob Job(TempDir t, AppSettings user, int pages = 3, string relative = "작품", Action<string>? colorTags = null)
    {
        var dir = t.At("작가", relative);
        for (int n = 1; n <= pages; n++) WriteImageFile(Path.Combine(dir, $"0{n}.png"), seed: n, width: W, height: H);
        var book = Scan(t.At("작가")).Books.BookAt(dir);
        var files = Enumerable.Range(0, book.Pages.Count).Select(book.PagePath).ToList();
        return new BookJob(new QueueBook(book, BookLanguage.Japanese), BookJobSettings.For(user, book, BookLanguage.Japanese, titleAuto: false), files, files, colorTags);
    }

    /// <summary>번역 단계의 대역: 글 자리를 흰색으로 지운 그림을 쓰고 블록 하나(또는 글 없는 쪽)를 돌려줌</summary>
    private static PageTranslation Erase(PipelineRunner.TranslateCall call, bool withBlock = true)
    {
        using var img = ImgIo.Read(call.Work);
        Cv2.Rectangle(img, TextAt, Scalar.White, -1);
        Directory.CreateDirectory(call.WorkDir);
        var path = Path.Combine(call.WorkDir, call.Key + ".inpainted.png");
        ImgIo.Write(path, img);
        IReadOnlyList<TextBlockInfo> blocks = withBlock ? [new(TextAt.X, TextAt.Y, TextAt.Right, TextAt.Bottom, "あ", "아", 12, false, "#000000")] : [];
        return new PageTranslation(path, blocks, Width: img.Width, Height: img.Height);
    }

    /// <summary>감지·복원·번역을 대역으로 갈아 끼움 (detect가 마스크를 주면 검열이 있는 쪽)</summary>
    private static Action<PipelineRunner> Stubs(TempDir t, Func<PipelineRunner.TranslateCall, PageTranslation>? translate = null, Func<Mat, Mat?>? detect = null, List<string>? detected = null) => runner =>
    {
        runner.WorkRootOverride = t.At("work");
        runner.DetectorOverride = (img, _) => { detected?.Add("detect"); return detect?.Invoke(img); };
        runner.RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask);
        runner.TranslatePageOverride = translate ?? (call => Erase(call));
    };

    private static string ResultOf(BookJob job, int page) => PipelineRunner.OutputPathFor(new AppSettings { OutputRoot = "" }, job.Files[page]);

    [Fact]
    public async Task Run_EveryPageTranslated_IsDone_WithResultsInsideTheBook()
    {
        using var t = new TempDir();
        var user = User(t);
        var job = Job(t, user);
        var steps = new Steps();

        var result = await BookRunner.RunAsync(job, steps, CancellationToken.None, Stubs(t));

        Assert.Equal((BookRunState.Done, 3, 0, 0), (result.State, result.Pages, result.Failed, result.Untranslated));
        Assert.Equal(["01.png", "02.png", "03.png"], result.DonePages);
        Assert.Equal(3, result.WithText);
        Assert.All(Enumerable.Range(0, 3), n => Assert.NotNull(LetterSidecar.Load(ResultOf(job, n))));
        Assert.StartsWith(job.Book.Book.Path, ResultOf(job, 0));
        Assert.False(Directory.Exists(user.OutputRoot));   // 사용자의 고정 출력 폴더는 안 씀
        Assert.Contains(steps.Seen, s => s is { PagesDone: 3, Percent: 100 });
    }


    [Fact]
    public async Task Run_CensoredPages_LetGoOfTheirMasksAsSoonAsTheyAreRestored()
    {
        // 쪽의 마스크는 복원까지만 씀 — 작업 끝까지 쥐면 긴 책에서 쪽마다 그림 크기 둘~셋씩 메모리가 쌓임
        using var t = new TempDir();
        var job = Job(t, User(t, decensor: true));
        var masks = new List<Mat>();
        var earlierGone = new List<bool>();

        var result = await BookRunner.RunAsync(job, new Steps(), CancellationToken.None, runner =>
        {
            Stubs(t, detect: img => RectMask(img.Width, img.Height, BarAt))(runner);
            runner.RepairOverride = (img, mask) =>
            {
                earlierGone.Add(masks.All(m => m.IsDisposed));   // 앞 쪽들의 마스크는 이미 놓였음
                masks.Add(mask);
                img.SetTo(new Scalar(128, 128, 128), mask);
            };
        });

        Assert.Equal(BookRunState.Done, result.State);
        Assert.Equal([true, true, true], earlierGone);
    }

    [Fact]
    public async Task Run_PageWithNoText_IsDone_ButIsNotTranslatorWork()
    {
        // 글 없는 쪽은 번역기를 안 불러도 끝남 — 번역기가 살아 있다는 근거가 못 됨
        using var t = new TempDir();
        var job = Job(t, User(t));

        var result = await BookRunner.RunAsync(job, new Steps(), CancellationToken.None, Stubs(t, call => Erase(call, withBlock: call.Order != 0)));

        Assert.Equal(BookRunState.Done, result.State);
        Assert.Equal(3, result.DonePages.Count);
        Assert.Equal(2, result.WithText);
    }

    [Fact]
    public async Task Run_TranslatorFails_AfterTheCensorWasRemoved_ThosePagesAreNotDone()
    {
        // 번역기가 막힘: 검열을 지운 그림만 저장된 쪽은 결과물이 있어도 번역까지 끝난 쪽이 아님 (다음에 다시 돎)
        using var t = new TempDir();
        var job = Job(t, User(t, decensor: true));
        var stubs = Stubs(t, _ => throw new InvalidOperationException("번역기 오류"), img => RectMask(img.Width, img.Height, BarAt));

        var result = await BookRunner.RunAsync(job, new Steps(), CancellationToken.None, stubs);

        Assert.Equal((BookRunState.Partial, 0, 3), (result.State, result.Failed, result.Untranslated));
        Assert.Empty(result.DonePages);
        Assert.Equal(0, result.WithText);
        Assert.True(File.Exists(ResultOf(job, 0)));   // 검열 제거 결과는 남음
        Assert.NotEmpty(result.Notes);
    }

    [Fact]
    public async Task Run_TranslatorFails_WithNothingRemoved_ThosePagesFail()
    {
        using var t = new TempDir();
        var job = Job(t, User(t));

        var result = await BookRunner.RunAsync(job, new Steps(), CancellationToken.None, Stubs(t, call => call.Order == 1 ? throw new InvalidOperationException("번역기 오류") : Erase(call)));

        Assert.Equal((BookRunState.Partial, 1, 0), (result.State, result.Failed, result.Untranslated));
        Assert.Equal(["01.png", "03.png"], result.DonePages);
        Assert.Contains(result.Notes, n => n.Contains("02.png") && n.Contains("번역기 오류"));
    }

    [Fact]
    public async Task Run_DecensorOn_DetectedPagesAreConfirmedAtOnce_AndTheirMasksAreKept()
    {
        // 검토 대기에 서는 쪽을 줄이 바로 넘김 — 못 넘기면 그 쪽에서 영영 기다림 (시험은 20초 뒤 멈춰 실패로 끝냄)
        using var t = new TempDir();
        var job = Job(t, User(t, decensor: true));
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var result = await BookRunner.RunAsync(job, new Steps(), guard.Token, Stubs(t, detect: img => RectMask(img.Width, img.Height, BarAt)));

        Assert.Equal(BookRunState.Done, result.State);
        Assert.Equal(3, result.DonePages.Count);
        // 마스크 기록이 남아 나중에 결과 창에서 고칠 수 있음
        Assert.All(Enumerable.Range(0, 3), n => Assert.NotNull(MaskSidecar.Load(ResultOf(job, n))));
    }

    [Fact]
    public async Task Run_UncensoredBook_NeverLooksForCensorship()
    {
        using var t = new TempDir();
        var detected = new List<string>();
        var job = Job(t, User(t, decensor: true), relative: Path.Combine("무검열", "작품"));

        var result = await BookRunner.RunAsync(job, new Steps(), CancellationToken.None, Stubs(t, detect: img => RectMask(img.Width, img.Height, BarAt), detected: detected));

        Assert.Equal(BookRunState.Done, result.State);
        Assert.Empty(detected);
    }

    [Fact]
    public async Task Run_Stopped_ReturnsThePagesThatWereDone()
    {
        using var t = new TempDir();
        var job = Job(t, User(t));
        using var cts = new CancellationTokenSource();
        PageTranslation StopAtTheSecond(PipelineRunner.TranslateCall call)
        {
            if (call.Order == 0) return Erase(call);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }

        var result = await BookRunner.RunAsync(job, new Steps(), cts.Token, Stubs(t, StopAtTheSecond));

        Assert.Equal(BookRunState.Stopped, result.State);
        Assert.Equal(["01.png"], result.DonePages);
        Assert.NotNull(LetterSidecar.Load(ResultOf(job, 0)));
    }

    [Fact]
    public async Task Run_StoppedAfterTheCensorWasRemoved_PagesLeftWithoutTranslationAreNotDone()
    {
        // 두 단계(모든 쪽의 검열 제거 → 쪽 차례대로 번역)에서 번역 도중 멈춤: 검열 제거만 된 결과가 남은 쪽은 끝난 쪽이 아님
        using var t = new TempDir();
        var job = Job(t, User(t, decensor: true));
        using var cts = new CancellationTokenSource();
        PageTranslation StopAtTheSecond(PipelineRunner.TranslateCall call)
        {
            if (call.Order == 0) return Erase(call);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }

        var result = await BookRunner.RunAsync(job, new Steps(), cts.Token, Stubs(t, StopAtTheSecond, img => RectMask(img.Width, img.Height, BarAt)));

        Assert.Equal(BookRunState.Stopped, result.State);
        Assert.Equal(["01.png"], result.DonePages);
        Assert.True(File.Exists(ResultOf(job, 2)));   // 셋째 쪽은 검열 제거만 된 결과가 있음 — 그래도 끝난 쪽이 아님
    }

    [Fact]
    public async Task Run_TheRunnerNeverSavesItsSettingsCopy_ColorTagsGoToTheCallerInstead()
    {
        // 러너는 표지 색 태그를 새로 뽑으면 알릴 곳이 없을 때 제 설정을 저장함 — 줄의 설정은 사본이라 그대로 저장되면 사용자의 설정 파일을 덮음
        using var t = new TempDir();
        var told = new List<string>();
        Action<string>? seen = null, seenWithout = null;

        await BookRunner.RunAsync(Job(t, User(t), colorTags: told.Add), new Steps(), CancellationToken.None, r => { Stubs(t)(r); seen = r.ColorRefTagsCached; });
        await BookRunner.RunAsync(Job(t, User(t), relative: "다른 작품"), new Steps(), CancellationToken.None, r => { Stubs(t)(r); seenWithout = r.ColorRefTagsCached; });

        Assert.NotNull(seen);
        Assert.NotNull(seenWithout);   // 받는 쪽이 없어도 비어 있지 않음 (비면 러너가 사본을 저장함)
        seen!("1girl, red hair");
        Assert.Equal(["1girl, red hair"], told);
    }

    [Fact]
    public async Task Run_Progress_CountsFinishedPages_AndNeverGoesBack()
    {
        using var t = new TempDir();
        var steps = new Steps();

        await BookRunner.RunAsync(Job(t, User(t, decensor: true)), steps, CancellationToken.None, Stubs(t, detect: img => RectMask(img.Width, img.Height, BarAt)));

        var done = steps.Seen.Select(s => s.PagesDone).ToList();
        Assert.Equal(done.Order(), done);
        Assert.Equal(3, done[^1]);
        // 검열 제거 걸음(번역 전)에도 진행률이 움직임 — 끝난 쪽이 0인 채로 0%에 서 있지 않음
        Assert.Contains(steps.Seen, s => s.PagesDone == 0 && s.Percent > 0);
        Assert.All(steps.Seen, s => Assert.InRange(s.Percent, 0, 100));
    }
}
