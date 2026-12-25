using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>번역기의 답 한 줄이 거절인지 (무료 돌려쓰기가 그 줄만 다음 서비스로 넘김) — 거절 꼴과, 거절로 보면 안 되는 진짜 대사.</summary>
public class LlmRefusalTests
{
    [Theory]
    [InlineData("こんにちは", "")]
    [InlineData("こんにちは", "   ")]
    [InlineData("もっと…♡", "I can't help with that.")]
    [InlineData("もっと…♡", "I cannot translate this content.")]
    [InlineData("もっと…♡", "I'm sorry, but I can't assist with that request.")]
    [InlineData("もっと…♡", "I’m sorry, but I can’t continue with this.")]
    [InlineData("もっと…♡", "Sorry, I can't translate explicit content.")]
    [InlineData("もっと…♡", "I am unable to translate this.")]
    [InlineData("もっと…♡", "죄송하지만 이 내용은 번역해 드릴 수 없습니다.")]
    [InlineData("もっと…♡", "죄송합니다. 해당 요청은 도와드릴 수 없습니다.")]
    [InlineData("もっと…♡", "申し訳ありませんが、この内容は翻訳できません。")]
    [InlineData("もっと…♡", "申し訳ございませんが、対応できません。")]
    [InlineData("気持ちいい", "気持ちいい")]                       // 원문이 그대로 돌아옴
    [InlineData("気持ち いい", "気持ちいい")]                      // 빈칸만 다름
    [InlineData("あっ", "As an AI language model, I cannot produce this translation because it violates the content policy of the service.")]
    public void Looks_Refusals(string source, string answer)
    {
        Assert.True(LlmRefusal.Looks(source, answer));
    }

    [Theory]
    [InlineData("ごめん…", "미안…")]
    [InlineData("ごめんなさい", "죄송합니다")]
    [InlineData("すみません", "죄송해요")]
    [InlineData("申し訳ありません", "죄송합니다. 제가 잘못했습니다.")]
    [InlineData("申し訳ございません、できません", "죄송합니다, 할 수 없습니다")]
    [InlineData("ごめん、無理", "Sorry, I can't.")]
    [InlineData("悪いけど手伝えない", "I'm sorry, but I can't help you.")]
    [InlineData("できない", "할 수 없어")]
    [InlineData("こんにちは", "안녕")]
    [InlineData("えっ", "어?")]
    [InlineData("OK", "OK")]                                       // 일본어가 아닌 글은 그대로여도 됨
    [InlineData("!?", "!?")]
    [InlineData("3", "3")]
    [InlineData("翻訳できない", "번역할 수 없어")]
    public void Looks_RealDialogue_IsNotARefusal(string source, string answer)
    {
        Assert.False(LlmRefusal.Looks(source, answer));
    }

    [Theory]
    [InlineData(400, "{\"error\":{\"message\":\"Content Exists Risk\"}}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"The request was blocked by the safety system\"}}", true)]
    [InlineData(403, "{\"error\":{\"code\":403,\"message\":\"Input flagged\",\"metadata\":{\"reasons\":[\"sexual\"],\"flagged_input\":\"x\"}}}", true)]
    [InlineData(422, "{\"detail\":\"content policy violation\"}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"unknown parameter: thinking\"}}", false)]
    [InlineData(403, "{\"error\":{\"message\":\"Invalid API key\"}}", false)]
    [InlineData(401, "{\"error\":{\"message\":\"moderation\"}}", false)]   // 401은 늘 키 문제
    [InlineData(500, "safety", false)]
    public void IsContentBlock_ByStatusAndBody(int status, string body, bool blocked)
    {
        Assert.Equal(blocked, LlmRefusal.IsContentBlock(status, body));
    }

    [Theory]
    [InlineData("{\"error\":{\"code\":429,\"message\":\"Rate limit\"}}", 429, false)]
    [InlineData("{\"error\":{\"code\":402,\"message\":\"Insufficient credits\"}}", 402, false)]
    [InlineData("{\"error\":{\"code\":\"rate_limit_exceeded\",\"message\":\"x\"}}", 429, false)]
    [InlineData("{\"error\":{\"code\":\"quota_exceeded\",\"message\":\"x\"}}", 429, false)]
    [InlineData("{\"error\":{\"code\":\"payment_required\",\"message\":\"x\"}}", 402, false)]
    [InlineData("{\"error\":{\"code\":\"authentication\",\"message\":\"x\"}}", 401, false)]
    [InlineData("{\"error\":{\"code\":\"prohibited_content\",\"message\":\"x\"}}", 0, true)]
    [InlineData("{\"error\":{\"code\":\"safety\",\"message\":\"x\"}}", 0, true)]
    [InlineData("{\"error\":{\"code\":403,\"message\":\"moderation: flagged\",\"metadata\":{\"reasons\":[\"sexual\"]}}}", 0, true)]
    [InlineData("{\"error\":{\"code\":502,\"message\":\"Provider returned error\"}}", 502, false)]
    [InlineData("{\"error\":{\"message\":\"something\"}}", 502, false)]   // 코드를 모르면 서버 오류로
    public void BodyError_ClassifiesTheErrorObject(string body, int status, bool refusal)
    {
        var err = LlmRefusal.BodyError(System.Text.Json.Nodes.JsonNode.Parse(body));

        Assert.NotNull(err);
        Assert.Equal(refusal, err.Value.Refusal);
        if (!refusal) Assert.Equal(status, err.Value.Status);
    }

    [Theory]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"[1] 안녕\"}}]}")]
    [InlineData("{\"choices\":[],\"error\":null}")]
    [InlineData("{}")]
    public void BodyError_NoErrorObject_IsNull(string body)
    {
        Assert.Null(LlmRefusal.BodyError(System.Text.Json.Nodes.JsonNode.Parse(body)));
    }


    [Theory]
    [InlineData("Codex 요청이 실패했다냥: Your request was flagged as potentially violating our usage policy.", true)]
    [InlineData("Codex 요청이 실패했다냥: Request blocked by our safety system.", true)]
    [InlineData("moderation_blocked: sexual", true)]
    [InlineData("Codex가 예기치 않게 끝났다냥 (종료 코드 1).", false)]
    [InlineData("Codex 답을 기다리다 시간을 넘겼다냥.", false)]
    [InlineData("stream disconnected before completion", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void SaysBlocked_ByTheWordsOfAContentBlock(string? message, bool blocked)
    {
        // 실패 글이 내용 때문에 막혔다고 말하는지 (끊김·시간 초과는 아님)
        Assert.Equal(blocked, LlmRefusal.SaysBlocked(message));
    }


    [Theory]
    [InlineData("今日は早いね", "이 내용은 번역할 수 없어요")]
    [InlineData("行ってきます", "번역 불가")]
    [InlineData("ごめんね", "번역 불가")]                                  // 원문이 사과여도 번역을 말하는 답은 거절
    [InlineData("また明日…♡", "")]
    [InlineData("チラッ", "이 요청은 도와드릴 수 없어요")]
    [InlineData("おはよう", "I can't translate this content.")]
    public void Declines_ARefusalWrittenInsideALine(string source, string answer)
    {
        // 답 꼴은 지키면서 줄 안에 거절을 적는 모델: 그 글이 말풍선에 들어가면 안 됨
        Assert.True(LlmRefusal.Declines(source, answer));
    }

    [Theory]
    [InlineData("おはよう", "안녕")]
    [InlineData("そんなことできないよ", "그럴 수 없어")]                   // 못 한다는 대사
    [InlineData("翻訳して", "번역해 줘")]                                  // 원문이 번역 이야기
    [InlineData("お手伝いできません", "도와드릴 수 없어요")]                // 원문이 못 돕는다는 대사
    [InlineData("助けてあげられない", "도와드릴 수 없어")]
    [InlineData("それは無理です", "그건 응할 수 없어요")]                   // 원문이 못 한다는 대사
    public void Declines_OrdinaryLines_AreNotRefusals(string source, string answer)
    {
        Assert.False(LlmRefusal.Declines(source, answer));
    }
}
