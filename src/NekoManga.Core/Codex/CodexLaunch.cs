using System.Text.Json.Nodes;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Codex;

/// <summary>Codex app-server를 띄우는 인자·환경·자리 (Carrot codexAppServerPolicy의 isolated + analytics 끔·log·sqlite는 일 폴더)</summary>
/// <summary>그림 도구를 켜는 꼴 — None = 끔, Safe = 그림 도구만 (읽기 전용), Carrot = Carrot 설정 (코드 호스트·통합 실행도 켬)</summary>
public enum CodexImageMode { None, Safe, Carrot }

public static class CodexLaunch
{
    private static readonly string[] CommonOverrides =
    [
        "cli_auth_credentials_store=\"file\"", "forced_login_method=\"chatgpt\"", "history.persistence=\"none\"", "project_doc_max_bytes=0",
        "project_doc_fallback_filenames=[]", "mcp_servers={}", "apps={}", "plugins={}", "marketplaces={}", "check_for_update_on_startup=false", "feedback.enabled=false",
    ];

    private static readonly string[] DisabledFeatures =
    [
        "apps", "auth_elicitation", "browser_use", "browser_use_external", "browser_use_full_cdp_access", "code_mode", "code_mode_host", "computer_use",
        "goals", "guardian_approval", "hooks", "image_generation", "in_app_browser", "in_app_chat", "in_app_dictation", "in_app_local_automation",
        "in_app_updates", "memories", "multi_agent", "multi_agent_v2", "plugin_sharing", "plugins", "remote_plugin", "request_permissions_tool",
        "shell_tool", "skill_mcp_dependency_install", "skill_search", "tool_call_mcp_elicitation", "tool_suggest", "unified_exec", "view_image", "workspace_dependencies",
    ];

    /// <summary>자식 환경에서 지우는 이름 (키·다른 주소·자리 바꾸기)</summary>
    private static readonly string[] Scrubbed =
    [
        "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL", "CODEX_SQLITE_HOME", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE",
        "CODEX_REFRESH_TOKEN_URL_OVERRIDE", "CODEX_REVOKE_TOKEN_URL_OVERRIDE", "CODEX_APP_SERVER_LOGIN_CLIENT_ID",
    ];

    /// <summary>로그인 정보 자리 (CODEX_HOME)</summary>
    /// <returns>NEKO_CODEX_HOME ‖ %AppData%\NekoManga\codex, 설정 사본으로 도는데 NEKO_CODEX_HOME이 없으면 null (로그아웃으로 다룸)</returns>
    public static string? Home()
    {
        if (Environment.GetEnvironmentVariable("NEKO_CODEX_HOME") is { Length: > 0 } home) return home;
        // 설정 사본으로 도는 시험 실행은 진짜 로그인을 못 씀
        if (Environment.GetEnvironmentVariable("NEKO_SETTINGS") is { Length: > 0 }) return null;
        return Path.Combine(AppSettings.DataDir, "codex");
    }

    /// <summary>서버 한 번의 일 폴더를 만듦 (cwd·log·sqlite) — 이름이 job-로 시작해 앱 시작의 7일 청소에 걸림</summary>
    /// <param name="root">만들 곳, null이면 WorkFolders.Root</param>
    /// <returns>만든 폴더</returns>
    /// <exception cref="IOException">경로가 262자를 넘음</exception>
    public static string NewWorkDir(string? root = null)
    {
        var dir = Path.Combine(root ?? WorkFolders.Root, "job-codex-" + Path.GetRandomFileName().Replace(".", "")[..6]);
        if (dir.Length > 262) throw new IOException(Loc.F($"Codex 작업 폴더 경로가 너무 길다냥: {dir}"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>app-server 인자 (Carrot isolated 차례 그대로, 공통 덮어쓰기 뒤에 analytics·log_dir·sqlite_home)</summary>
    /// <param name="workDir">일 폴더 (log·sqlite 자리)</param>
    public static IReadOnlyList<string> Args(string workDir, CodexImageMode image = CodexImageMode.None)
    {
        var args = new List<string> { "app-server" };
        foreach (var o in CommonOverrides) args.AddRange(["-c", o]);
        args.AddRange(["-c", "analytics.enabled=false", "-c", "log_dir=" + Toml(workDir), "-c", "sqlite_home=" + Toml(workDir)]);
        args.AddRange(["-c", "web_search=\"disabled\"", "-c", "tools.web_search=false"]);
        foreach (var f in DisabledFeatures.Where(f => !Enabled(f, image))) args.AddRange(["--disable", f]);
        args.AddRange(["--strict-config", "--listen", "stdio://"]);
        return args;
    }

    /// <summary>자식 환경을 고침 — 로그인 자리·로그 꼴을 넣고 키·다른 주소는 지움</summary>
    /// <param name="env">부모 환경 사본 (직접 고침)</param>
    /// <param name="codexHome">CODEX_HOME</param>
    public static void Env(IDictionary<string, string?> env, string codexHome)
    {
        foreach (var key in env.Keys.Where(k => Scrubbed.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList()) env.Remove(key);
        env["CODEX_HOME"] = codexHome;
        env["RUST_LOG"] = "warn";
        env["LOG_FORMAT"] = "json";
    }

    /// <summary>thread/start의 config (Carrot buildCodexAppServerTurnConfig("isolated"))</summary>
    public static JsonObject TurnConfig(CodexImageMode image = CodexImageMode.None) => new()
    {
        ["include_environment_context"] = false,
        ["include_permissions_instructions"] = false,
        ["include_apps_instructions"] = false,
        ["include_collaboration_mode_instructions"] = false,
        ["project_doc_max_bytes"] = 0,
        ["project_doc_fallback_filenames"] = new JsonArray(),
        ["web_search"] = "disabled",
        ["tools"] = new JsonObject { ["web_search"] = false },
        ["features"] = new JsonObject
        {
            ["apps"] = false, ["code_mode"] = false, ["code_mode_host"] = Enabled("code_mode_host", image), ["image_generation"] = Enabled("image_generation", image), ["plugins"] = false,
            ["memories"] = false, ["multi_agent"] = false, ["shell_tool"] = false, ["unified_exec"] = Enabled("unified_exec", image),
        },
    };

    /// <summary>그림 도구 꼴에서 켜 두는 기능인지</summary>
    private static bool Enabled(string feature, CodexImageMode image) => image switch
    {
        CodexImageMode.Safe => feature == "image_generation",
        CodexImageMode.Carrot => feature is "image_generation" or "code_mode_host" or "unified_exec",
        _ => false,
    };

    /// <summary>TOML 기본 문자열 (역슬래시·따옴표 이스케이프 — 경로에 작은따옴표가 있어도 됨)</summary>
    private static string Toml(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
