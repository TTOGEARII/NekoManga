using System.Reflection;

namespace NekoManga.Core.Runtime;

/// <summary>업데이트 내용: 버전마다의 릴리스 설명(.github/release-notes — 어셈블리에 내장) 가운데 아직 안 보인 것을 고름 (업데이트한 뒤 처음 켤 때 창으로 보임, 사용자 결정)</summary>
public static class ReleaseNotes
{
    /// <summary>한 번에 보이는 버전 수 (오래 안 올린 PC에 긴 목록을 띄우지 않게)</summary>
    internal const int MaxVersions = 5;
    private const string Prefix = "ReleaseNotes.v";   // loc:none

    private static readonly Lazy<IReadOnlyDictionary<Version, string>> Shipped = new(Load);

    /// <summary>내장된 릴리스 설명 (버전 → 마크다운)</summary>
    public static IReadOnlyDictionary<Version, string> All => Shipped.Value;

    /// <summary>어셈블리에 든 설명 파일을 읽음 (이름이 버전 꼴이 아닌 것은 건너뜀)</summary>
    private static IReadOnlyDictionary<Version, string> Load()
    {
        var found = new Dictionary<Version, string>();
        var assembly = typeof(ReleaseNotes).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(".md", StringComparison.Ordinal)) continue;   // loc:none
            if (!Version.TryParse(name[Prefix.Length..^3], out var version)) continue;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null) continue;
            using var reader = new StreamReader(stream);
            found[version] = reader.ReadToEnd().Trim();
        }
        return found;
    }

    /// <summary>보일 설명을 고름: 마지막으로 본 버전보다 뒤이고 지금 버전 이하인 것 (새 것부터, MaxVersions개까지)</summary>
    /// <param name="seen">마지막으로 업데이트 내용을 보인 버전 ("" = 기록 없음)</param>
    /// <param name="current">지금 앱의 버전</param>
    /// <param name="existingUser">전에 쓰던 설정이 있는지 (새 설치면 false — 아무것도 안 보임)</param>
    /// <param name="notes">설명들 (기본은 내장된 것 — 시험이 대신 줌)</param>
    /// <returns>보일 것. 기록이 없는 기존 사용자는 지금 버전의 것만 (어디까지 봤는지 모름)</returns>
    public static IReadOnlyList<(Version Version, string Markdown)> Since(string? seen, string current, bool existingUser, IReadOnlyDictionary<Version, string>? notes = null)
    {
        notes ??= All;
        if (!TryVersion(current, out var now)) return [];
        bool known = TryVersion(seen, out var last);
        if (!known && !existingUser) return [];
        return [.. notes.Where(n => n.Key <= now && (known ? n.Key > last : n.Key == now))
            .OrderByDescending(n => n.Key).Take(MaxVersions).Select(n => (n.Key, n.Value))];
    }

    /// <summary>고른 설명을 창에 보일 줄들로 바꿈 (제목 줄은 '■ v버전 — 제목', 항목은 '· 글')</summary>
    public static IReadOnlyList<string> Lines(IReadOnlyList<(Version Version, string Markdown)> picked)
    {
        var lines = new List<string>();
        foreach (var (version, markdown) in picked)
            foreach (var raw in markdown.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith('#')) lines.Add($"■ v{version.ToString(3)} — {line.TrimStart('#').Trim()}");
                else if (line.StartsWith("- ", StringComparison.Ordinal)) lines.Add("· " + line[2..].Trim());
                else lines.Add(line);
            }
        return lines;
    }

    /// <summary>버전 글을 읽음 (앞의 v는 뗌, 세 자리로 맞춤)</summary>
    private static bool TryVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text) || !Version.TryParse(text.Trim().TrimStart('v', 'V'), out var parsed)) return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }
}
