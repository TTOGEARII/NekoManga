using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>지시문을 못 받는 번역기 공통 틀(PlainTranslator) 시험. 네트워크 안 씀</summary>
public class PlainTranslatorTests
{
    // 받은 원문을 적어 두고 그대로 돌려줌
    private sealed class Echo : PlainTranslator
    {
        public IReadOnlyList<string>? Sent;

        public override Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        {
            Sent = texts;
            return Task.FromResult(texts);
        }
    }

    [Fact]
    public async Task OptionsOverload_PutsGlossaryTermsIntoTheSourceFirst()
    {
        var echo = new Echo();
        ITranslator tr = echo;   // 앱은 인터페이스로 부름
        var options = new TranslateOptions(Glossary.Parse("ミク=미쿠"), [], Sfx: false);

        var got = await tr.TranslateAsync(["ミクちゃん", "そのまま"], "ja", "ko", options, CancellationToken.None);

        Assert.Equal(new[] { "미쿠ちゃん", "そのまま" }, echo.Sent);
        Assert.Equal(new[] { "미쿠ちゃん", "そのまま" }, got);
    }

    [Theory]
    [InlineData(typeof(GoogleTranslator))]
    [InlineData(typeof(DeepLTranslator))]
    public void GoogleAndDeepL_UseThePlainBase(Type engine) =>
        Assert.True(typeof(PlainTranslator).IsAssignableFrom(engine));

    [Fact]
    public void LlmTranslator_TakesInstructions_SoItIsNotPlain() =>
        Assert.False(typeof(PlainTranslator).IsAssignableFrom(typeof(LlmTranslator)));
}
