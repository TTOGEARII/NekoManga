using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>Codex app-server 대화 통로 (CodexRpc) — Carrot codexAppServerTransport와 같은 꼴·동작</summary>
public class CodexRpcTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Request_WritesOneLineWithoutJsonrpc()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var call = rpc.RequestAsync("account/read", new JsonObject { ["refreshToken"] = false }, Second, CancellationToken.None);
        var line = await fake.ReadLineAsync();
        using var doc = JsonDocument.Parse(line);
        await fake.SendAsync("{\"id\":1,\"result\":{\"account\":null}}");
        var result = await call;

        Assert.DoesNotContain("jsonrpc", line);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(1, doc.RootElement.GetProperty("id").GetInt32());
        Assert.Equal("account/read", doc.RootElement.GetProperty("method").GetString());
        Assert.False(doc.RootElement.GetProperty("params").GetProperty("refreshToken").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("account").ValueKind);
    }

    [Fact]
    public async Task Request_WithoutParams_OmitsParams()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var call = rpc.RequestAsync("account/logout", null, Second, CancellationToken.None);
        var req = await fake.AnswerAsync("{}");
        await call;

        Assert.False(req.TryGetProperty("params", out _));
    }

    [Fact]
    public async Task Responses_MatchById_OutOfOrder()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var a = rpc.RequestAsync("a", null, Second, CancellationToken.None);
        var b = rpc.RequestAsync("b", null, Second, CancellationToken.None);
        await fake.ReadAsync();
        await fake.ReadAsync();
        await fake.SendAsync("{\"id\":2,\"result\":\"B\"}");
        await fake.SendAsync("{\"id\":1,\"result\":\"A\"}");

        Assert.Equal("A", (await a).GetString());
        Assert.Equal("B", (await b).GetString());
    }

    [Fact]
    public async Task Notification_BeforeWait_IsReplayed()
    {
        // 로그인 완료 알림이 login/start 답보다 먼저 올 수 있음 (Carrot 받아 둔 알림부터 봄)
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);
        await fake.SendAsync("{\"method\":\"account/login/completed\",\"params\":{\"loginId\":\"L1\",\"success\":true}}");
        var probe = rpc.RequestAsync("probe", null, Second, CancellationToken.None);
        await fake.AnswerAsync("{}");
        await probe;   // 알림이 먼저 읽혔음

        var n = await rpc.WaitNotificationAsync("account/login/completed", p => p.GetProperty("loginId").GetString() == "L1", Second, CancellationToken.None);

        Assert.True(n.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task Arrived_SeesWhatAnotherWaiterAlreadyTook_AndDoesNotWait()
    {
        // 그림 항목을 기다리던 쪽보다 턴 끝을 기다리던 쪽이 먼저 깨어도, 온 그림 항목을 놓치지 않게
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);
        Assert.Null(rpc.Arrived("item/completed", _ => true));
        var item = rpc.WaitNotificationAsync("item/completed", _ => true, Second, CancellationToken.None);
        var done = rpc.WaitNotificationAsync("turn/completed", _ => true, Second, CancellationToken.None);
        await fake.SendAsync("{\"method\":\"item/completed\",\"params\":{\"n\":1}}");
        await fake.SendAsync("{\"method\":\"turn/completed\",\"params\":{}}");
        await done;

        Assert.Equal(1, rpc.Arrived("item/completed", _ => true)!.Value.GetProperty("n").GetInt32());
        Assert.Null(rpc.Arrived("item/completed", p => p.GetProperty("n").GetInt32() == 2));
        await item;
    }

    [Theory]
    [InlineData("item/commandExecution/requestApproval", "{\"decision\":\"decline\"}")]
    [InlineData("item/fileChange/requestApproval", "{\"decision\":\"decline\"}")]
    [InlineData("applyPatchApproval", "{\"decision\":{\"denied\":{\"rejection\":\"This client does not permit tool execution.\"}}}")]
    [InlineData("execCommandApproval", "{\"decision\":{\"denied\":{\"rejection\":\"This client does not permit tool execution.\"}}}")]
    public async Task ServerApproval_IsDeclined(string method, string expected)
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        await fake.SendAsync($"{{\"id\":\"srv-7\",\"method\":\"{method}\",\"params\":{{}}}}");
        var reply = await fake.ReadAsync();

        Assert.Equal("srv-7", reply.GetProperty("id").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(reply.GetProperty("result").GetRawText())));
    }

    [Fact]
    public async Task UnknownServerRequest_Gets32601()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        await fake.SendAsync("{\"id\":9,\"method\":\"tool/somethingNew\",\"params\":{}}");
        var reply = await fake.ReadAsync();

        Assert.Equal(9, reply.GetProperty("id").GetInt32());
        Assert.Equal(-32601, reply.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("Client method is not available.", reply.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task ErrorResponse_ThrowsWithMethod()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var call = rpc.RequestAsync("model/list", null, Second, CancellationToken.None);
        await fake.ReadAsync();
        await fake.SendAsync("{\"id\":1,\"error\":{\"code\":-32600,\"message\":\"bad cursor\"}}");
        var ex = await Assert.ThrowsAsync<CodexException>(() => call);

        Assert.Contains("model/list", ex.Message);
        Assert.Contains("bad cursor", ex.Message);
        Assert.False(ex.AuthExpired);
    }

    [Fact]
    public async Task ExpiredText_MarksAuthExpired()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var call = rpc.RequestAsync("account/read", null, Second, CancellationToken.None);
        await fake.ReadAsync();
        await fake.SendAsync("{\"id\":1,\"error\":{\"code\":-32603,\"message\":\"Your access token could not be refreshed because your refresh token was revoked.\"}}");
        var ex = await Assert.ThrowsAsync<CodexException>(() => call);

        Assert.True(ex.AuthExpired);
        Assert.Equal(CodexAuth.ExpiredMessage, ex.Message);
    }

    [Fact]
    public async Task Timeout_Throws()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var ex = await Assert.ThrowsAsync<CodexException>(() => rpc.RequestAsync("thread/start", null, TimeSpan.FromMilliseconds(150), CancellationToken.None));

        Assert.Contains("thread/start", ex.Message);
    }

    [Fact]
    public async Task Cancel_StopsWaiting()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);
        using var cts = new CancellationTokenSource(150);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rpc.RequestAsync("turn/start", null, Second, cts.Token));
    }

    [Fact]
    public async Task NonJsonLine_KillsPending()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var call = rpc.RequestAsync("a", null, Second, CancellationToken.None);
        await fake.ReadAsync();
        await fake.SendAsync("this is not json");

        await Assert.ThrowsAsync<CodexException>(() => call);
        Assert.NotNull(rpc.Fatal);
        await Assert.ThrowsAsync<CodexException>(() => rpc.RequestAsync("b", null, Second, CancellationToken.None));
    }

    [Fact]
    public async Task StdoutEnd_KillsPendingAndWaiters()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        var call = rpc.RequestAsync("a", null, Second, CancellationToken.None);
        var wait = rpc.WaitNotificationAsync("turn/completed", _ => true, Second, CancellationToken.None);
        await fake.ReadAsync();
        fake.CloseOutput();

        await Assert.ThrowsAsync<CodexException>(() => call);
        await Assert.ThrowsAsync<CodexException>(() => wait);
    }

    [Fact]
    public async Task TooLongLine_KillsPending()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut, maxLineBytes: 1024);

        var call = rpc.RequestAsync("a", null, Second, CancellationToken.None);
        await fake.ReadAsync();
        await fake.SendAsync("{\"id\":1,\"result\":\"" + new string('x', 2000) + "\"}");

        var ex = await Assert.ThrowsAsync<CodexException>(() => call);
        Assert.Contains("1024", ex.Message);
    }

    [Fact]
    public async Task NotificationWait_TimesOut()
    {
        using var fake = new FakeCodexPipe();
        await using var rpc = new CodexRpc(fake.ClientIn, fake.ClientOut);

        await Assert.ThrowsAsync<CodexException>(() => rpc.WaitNotificationAsync("turn/completed", _ => true, TimeSpan.FromMilliseconds(150), CancellationToken.None));
    }
}
