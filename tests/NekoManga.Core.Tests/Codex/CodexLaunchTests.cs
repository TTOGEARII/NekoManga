using System.Text.Json.Nodes;
using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>Codex app-server 띄우는 인자·환경·자리 (CodexLaunch) — Carrot codexAppServerPolicy의 isolated + 2판의 analytics·log·sqlite</summary>
[Collection(EnvCollection.Name)]
public class CodexLaunchTests : IDisposable
{
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _home);
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _settings);
    }

    private static readonly string[] Overrides =
    [
        "cli_auth_credentials_store=\"file\"", "forced_login_method=\"chatgpt\"", "history.persistence=\"none\"", "project_doc_max_bytes=0",
        "project_doc_fallback_filenames=[]", "mcp_servers={}", "apps={}", "plugins={}", "marketplaces={}", "check_for_update_on_startup=false", "feedback.enabled=false",
    ];

    private static readonly string[] Disabled =
    [
        "apps", "auth_elicitation", "browser_use", "browser_use_external", "browser_use_full_cdp_access", "code_mode", "code_mode_host", "computer_use",
        "goals", "guardian_approval", "hooks", "image_generation", "in_app_browser", "in_app_chat", "in_app_dictation", "in_app_local_automation",
        "in_app_updates", "memories", "multi_agent", "multi_agent_v2", "plugin_sharing", "plugins", "remote_plugin", "request_permissions_tool",
        "shell_tool", "skill_mcp_dependency_install", "skill_search", "tool_call_mcp_elicitation", "tool_suggest", "unified_exec", "view_image", "workspace_dependencies",
    ];

    [Fact]
    public void Args_IsolatedEqualsCarrotPlusAnalyticsAndPaths()
    {
        var expected = new List<string> { "app-server" };
        foreach (var o in Overrides) expected.AddRange(["-c", o]);
        expected.AddRange(["-c", "analytics.enabled=false", "-c", "log_dir=\"C:\\\\w\\\\job-codex-a'b\"", "-c", "sqlite_home=\"C:\\\\w\\\\job-codex-a'b\""]);
        expected.AddRange(["-c", "web_search=\"disabled\"", "-c", "tools.web_search=false"]);
        foreach (var f in Disabled) expected.AddRange(["--disable", f]);
        expected.AddRange(["--strict-config", "--listen", "stdio://"]);

        Assert.Equal(32, Disabled.Length);
        Assert.Equal(expected, CodexLaunch.Args(@"C:\w\job-codex-a'b"));
    }

    [Fact]
    public void Env_SetsHomeAndScrubsSecrets()
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = "p", ["CODEX_CA_CERTIFICATE"] = "ca",
            ["OPENAI_API_KEY"] = "k", ["codex_api_key"] = "k", ["CODEX_ACCESS_TOKEN"] = "t", ["OPENAI_BASE_URL"] = "u", ["CODEX_SQLITE_HOME"] = "s",
            ["CODEX_INTERNAL_ORIGINATOR_OVERRIDE"] = "o", ["CODEX_REFRESH_TOKEN_URL_OVERRIDE"] = "r", ["CODEX_REVOKE_TOKEN_URL_OVERRIDE"] = "v", ["CODEX_APP_SERVER_LOGIN_CLIENT_ID"] = "c",
            ["RUST_LOG"] = "trace",
        };

        CodexLaunch.Env(env, @"C:\h");

        Assert.Equal(new[] { "CODEX_CA_CERTIFICATE", "CODEX_HOME", "LOG_FORMAT", "PATH", "RUST_LOG" }, env.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(@"C:\h", env["CODEX_HOME"]);
        Assert.Equal("warn", env["RUST_LOG"]);
        Assert.Equal("json", env["LOG_FORMAT"]);
    }

    [Fact]
    public void Home_EnvWins()
    {
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", @"C:\copy\settings.json");
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", @"C:\empty-codex");

        Assert.Equal(@"C:\empty-codex", CodexLaunch.Home());
    }

    [Fact]
    public void Home_SettingsCopyWithoutCodexHome_IsNull()
    {
        // 시험 실행(설정 사본)이 진짜 로그인을 쓰지 못하게 함
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", @"C:\copy\settings.json");
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", null);

        Assert.Null(CodexLaunch.Home());
    }

    [Fact]
    public void Home_Default_IsDataDirCodex()
    {
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", null);
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", null);

        Assert.Equal(Path.Combine(AppSettings.DataDir, "codex"), CodexLaunch.Home());
    }

    [Fact]
    public void WorkDir_IsAJobFolderUnderRoot()
    {
        using var dir = new TempDir();

        var a = CodexLaunch.NewWorkDir(dir.Root);
        var b = CodexLaunch.NewWorkDir(dir.Root);

        Assert.True(Directory.Exists(a));
        Assert.NotEqual(a, b);
        Assert.Equal(dir.Root, Path.GetDirectoryName(a));
        Assert.StartsWith("job-codex-", Path.GetFileName(a));   // 앱 시작의 7일 청소(job-*)에 걸림
    }

    [Fact]
    public void TurnConfig_IsCarrotsIsolated()
    {
        var expected = JsonNode.Parse("""
            {"include_environment_context":false,"include_permissions_instructions":false,"include_apps_instructions":false,
             "include_collaboration_mode_instructions":false,"project_doc_max_bytes":0,"project_doc_fallback_filenames":[],
             "web_search":"disabled","tools":{"web_search":false},
             "features":{"apps":false,"code_mode":false,"code_mode_host":false,"image_generation":false,"plugins":false,
                         "memories":false,"multi_agent":false,"shell_tool":false,"unified_exec":false}}
            """);

        Assert.True(JsonNode.DeepEquals(expected, CodexLaunch.TurnConfig()));
    }
}
