using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>손으로 지은 가짜 갤러리 사이트 — HTTP를 보내는 자리에 꽂음 (네트워크 없음, 사이트에서 받은 자료도 없음).
/// 목록·작품 정보·주소 규칙·그림을 진짜 사이트의 꼴로 답하고, 주소 규칙에 안 맞는 그림 요청은 404로 돌려줌. 하네스도 이 파일을 같이 씀</summary>
public sealed class FakeGallerySite
{
    public const string Site = "gallery.example", Data = "data.img.example", Images = "img.example";

    /// <summary>작품 하나 (목록의 차례 = Works의 차례, 새것부터)</summary>
    public sealed class Work
    {
        public required int Id { get; init; }
        public string Title { get; set; } = "";
        public string? JapaneseTitle { get; set; }
        public string Language { get; set; } = "japanese";
        public string Type { get; set; } = "manga";
        public List<string> Artists { get; set; } = [];
        public List<string> Groups { get; set; } = [];
        /// <summary>태그들 — "female:이름"·"male:이름"·"이름"</summary>
        public List<string> Tags { get; set; } = [];
        public List<(int Id, string Language)> Editions { get; set; } = [];
        public bool Blocked { get; set; }
        /// <summary>쪽들: 해시·그림(webp)·원본 크기</summary>
        public List<(string Hash, byte[] Picture, int Width, int Height)> Pages { get; } = [];
    }

    /// <summary>작품들 (새것부터)</summary>
    public List<Work> Works { get; } = [];
    /// <summary>받은 요청들 ("호스트/길 바이트 범위" — 온 차례)</summary>
    public List<string> Requests { get; } = [];
    /// <summary>보통의 답 대신 줄 답 (null을 돌려주면 보통대로)</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Instead { get; set; }
    /// <summary>답하는 데 걸리는 시간</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;
    /// <summary>답하기 전에 기다릴 일 (받는 도중의 상태를 붙들 때)</summary>
    public Func<HttpRequestMessage, Task>? Hold { get; set; }
    /// <summary>한꺼번에 돌던 요청 수의 가장 큰 값</summary>
    public int MostAtOnce { get; private set; }
    /// <summary>주소 규칙: 길의 앞머리와 둘째 하위 이름을 쓰는 번호들</summary>
    public string PathHead { get; set; } = "1700000000/";
    public HashSet<int> SecondHost { get; set; } = [.. Enumerable.Range(0, 4096).Where(n => n % 3 == 0)];
    /// <summary>낱말 찾아보기의 판 (바꾸면 옛 판의 파일은 없어짐, null이면 찾아보기가 없는 사이트)</summary>
    public string? WordVersion { get; set; } = "1700000001";
    private int _running;

    /// <summary>작품을 목록의 끝(가장 오래된 자리)에 더함. 쪽은 번호를 그린 작은 그림</summary>
    public Work Add(int id, string language = "japanese", int pages = 3, string[]? tags = null, string[]? artists = null, string type = "manga")
    {
        var work = new Work { Id = id, Title = $"Work {id}", Language = language, Type = type, Tags = [.. tags ?? []], Artists = [.. artists ?? []] };
        for (int n = 1; n <= pages; n++) work.Pages.Add(Page($"{id}-{n}", n));
        Works.Add(work);
        return work;
    }

    /// <summary>입력: 해시의 씨앗·그림 번호 / 반환: 쪽 하나 (원본 1200×1700으로 적고 줄인 120×170 그림을 줌 — 진짜 사이트도 줄인 것을 줌)</summary>
    public static (string Hash, byte[] Picture, int Width, int Height) Page(string seed, int number, int width = 120, int height = 170)
    {
        using var img = new Mat(height, width, MatType.CV_8UC3, new Scalar(230, 240, 250 - number * 7 % 90));
        img.Rectangle(new Rect(8, 8, width - 16, height - 16), new Scalar(40, 40, 40), 2);
        img.PutText(number.ToString(), new OpenCvSharp.Point(width / 4, height / 2), HersheyFonts.HersheySimplex, 1, new Scalar(20, 20, 120), 2);
        return (HashOf(seed), Webp(img), width * 10, height * 10);
    }

    /// <summary>입력: 그림 / 반환: webp 바이트</summary>
    public static byte[] Webp(Mat img)
    {
        Cv2.ImEncode(".webp", img, out var bytes, new ImageEncodingParam(ImwriteFlags.WebPQuality, 90));
        return bytes;
    }

    /// <summary>입력: 씨앗 글 / 반환: 쪽 해시 (16진 64자)</summary>
    public static string HashOf(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();

    /// <summary>지금까지의 요청 가운데 그 글이 든 것의 수</summary>
    public int Count(string part) { lock (Requests) return Requests.Count(r => r.Contains(part, StringComparison.Ordinal)); }

    /// <summary>HTTP 요청에 답함</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        lock (Requests)
        {
            Requests.Add($"{request.RequestUri!.Host}{request.RequestUri.AbsolutePath}{(range == null ? "" : $" {range.From}-{range.To}")}");
            MostAtOnce = Math.Max(MostAtOnce, ++_running);
        }
        try
        {
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            if (Hold is { } hold) await hold(request).WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            return Instead?.Invoke(request) ?? Answer(request);
        }
        finally { lock (Requests) _running--; }
    }

    public static HttpResponseMessage Status(HttpStatusCode code) => new(code) { Content = new ByteArrayContent([]) };
    public static HttpResponseMessage Html(string text = "<!DOCTYPE html><html><body>nothing here</body></html>") => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/html") };

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        string host = request.RequestUri!.Host, path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath.TrimStart('/'));
        // 어디서 왔는지(Referer)가 없으면 막음
        if (request.Headers.Referrer?.Host != Site) return Status(HttpStatusCode.Forbidden);
        if (host == Data)
        {
            if (path == "gg.js") return Bytes(Encoding.UTF8.GetBytes(Rules()));
            if (WordVersion is { } version && path.StartsWith("galleriesindex/"))
            {
                if (path == "galleriesindex/version") return Bytes(Encoding.UTF8.GetBytes(version));
                var (index, data) = WordFiles();
                if (path == $"galleriesindex/galleries.{version}.index") return Part(index, request.Headers.Range);
                if (path == $"galleriesindex/galleries.{version}.data") return Part(data, request.Headers.Range);
            }
            if (Regex.Match(path, @"^galleries/(\d+)\.js$") is { Success: true } g)
                return Works.FirstOrDefault(w => w.Id == int.Parse(g.Groups[1].Value)) is { } work ? Bytes(Encoding.UTF8.GetBytes("var galleryinfo = " + InfoOf(work))) : Status(HttpStatusCode.NotFound);
            if (Regex.Match(path, @"^(?:(\w+)/)?(.+)-([a-z]+)\.nozomi$") is { Success: true } l) return List(l.Groups[1].Value, l.Groups[2].Value, l.Groups[3].Value, request.Headers.Range);
            return Status(HttpStatusCode.NotFound);
        }
        // 그림: 하위 이름·길이 지금의 규칙과 맞아야 함
        if (Regex.Match(path, "([0-9a-f]{64})\\.webp$") is not { Success: true } h) return Status(HttpStatusCode.NotFound);
        string hash = h.Groups[1].Value;
        int number = Convert.ToInt32($"{hash[63]}{hash[61..63]}", 16), pick = SecondHost.Contains(number) ? 1 : 0;
        var found = Works.SelectMany(w => w.Pages).FirstOrDefault(p => p.Hash == hash);
        if (found.Hash == null) return Status(HttpStatusCode.NotFound);
        bool page = host == $"w{1 + pick}.{Images}" && path == $"{PathHead}{number}/{hash}.webp";
        bool cover = host == $"{(pick == 1 ? "b" : "a")}tn.{Images}" && path == $"webpbigtn/{hash[63]}/{hash[61..63]}/{hash}.webp";
        return page || cover ? Bytes(found.Picture) : Status(HttpStatusCode.NotFound);
    }

    private string Rules() =>
        "'use strict';\ngg = { m: function(g) {\nvar o = 0;\nswitch (g) {\n" + string.Concat(SecondHost.Order().Select(n => $"case {n}:\n")) + "o = 1; break;\n}\nreturn o;\n},\n" +
        "s: function(h) { var m = /(..)(.)$/.exec(h); return parseInt(m[2]+m[1], 16).toString(10); },\nb: '" + PathHead + "'\n};";

    private static string InfoOf(Work w) => JsonSerializer.Serialize(new
    {
        id = w.Id.ToString(), title = w.Title, japanese_title = w.JapaneseTitle, language = w.Language, type = w.Type, date = "2026-12-01 03:04:00-06", blocked = w.Blocked ? 1 : 0,
        artists = w.Artists.Count == 0 ? null : w.Artists.Select(a => new { artist = a, url = "/" }), groups = w.Groups.Count == 0 ? null : w.Groups.Select(a => new { group = a, url = "/" }),
        parodys = (object?)null, characters = (object?)null,
        tags = w.Tags.Select(t => new { tag = t.Split(':')[^1], female = t.StartsWith("female:") ? "1" : "", male = t.StartsWith("male:") ? "1" : "", url = "/" }),
        files = w.Pages.Select((p, i) => new { name = $"{i + 1}.jpg", hash = p.Hash, width = p.Width, height = p.Height, hasavif = 1 }),
        languages = w.Editions.Select(e => new { galleryid = e.Id.ToString(), name = e.Language, url = "/" }), related = Array.Empty<int>(),
    });

    /// <summary>목록: 종류·이름·언어에 맞는 작품 번호들 (하나도 없으면 파일이 없음)</summary>
    private HttpResponseMessage List(string area, string name, string language, RangeHeaderValue? range)
    {
        bool Has(Work w) => area switch
        {
            "" => name == "index",
            "tag" => w.Tags.Contains(name),
            "artist" => w.Artists.Contains(name),
            "group" => w.Groups.Contains(name),
            "type" => w.Type == name,
            _ => false,
        };
        var ids = Works.Where(w => (language == "all" || w.Language == language) && Has(w)).Select(w => w.Id).ToList();
        if (ids.Count == 0) return Status(HttpStatusCode.NotFound);
        return Part([.. ids.SelectMany(BigEndian)], range);
    }

    private static byte[] BigEndian(int n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];

    /// <summary>낱말 찾아보기의 한 마디 (열쇠 = 낱말의 SHA-256 앞 네 바이트, 자료의 자리와 길이, 아래 마디들)</summary>
    private sealed record WordNode(List<(byte[] Key, long At, int Length)> Words, WordNode?[] Below)
    {
        internal long Address;
        internal int Size => 4 + Words.Count * 8 + 4 + Words.Count * 12 + 17 * 8;
    }

    /// <summary>작품들의 찾아보기 (제목·원제·작가·모임·태그의 낱말 — 띄어 쓴 그대로와 둘레의 부호를 뗀 것): 낱말의 나무(열여섯 갈래 — 마디의 크기는 든 낱말 수만큼)와 낱말마다의 작품 번호</summary>
    private (byte[] Index, byte[] Data) WordFiles()
    {
        var data = new List<byte>();
        var words = new List<(byte[] Key, long At, int Length)>();
        static IEnumerable<string> WordsOf(Work w) => new[] { w.Title, w.JapaneseTitle ?? "" }.Concat(w.Artists).Concat(w.Groups).Concat(w.Tags.Select(t => t.Split(':')[^1]))
            .SelectMany(t => t.ToLowerInvariant().Split(' ')).SelectMany(t => new[] { t, Regex.Replace(t, @"^\W+|\W+$", "") }).Where(t => t.Length > 0).Distinct();
        foreach (var word in Works.SelectMany(w => WordsOf(w).Select(t => (Word: t, w.Id))).GroupBy(x => x.Word))
        {
            int[] ids = [.. word.Select(x => x.Id)];
            words.Add((SHA256.HashData(Encoding.UTF8.GetBytes(word.Key))[..4], data.Count, 4 + ids.Length * 4));
            data.AddRange(BigEndian(ids.Length));
            data.AddRange(ids.SelectMany(BigEndian));
        }
        words.Sort((a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        var nodes = new List<WordNode>();
        WordNode Grow(List<(byte[] Key, long At, int Length)> of)
        {
            var node = new WordNode([], new WordNode?[17]);
            nodes.Add(node);
            if (of.Count <= 16) { node.Words.AddRange(of); return node; }
            // 열여섯을 고르게 골라 이 마디에 두고 그 사이를 아래로
            for (int i = 0, from = 0; i <= 16; i++)
            {
                int to = i == 16 ? of.Count : (int)((long)(i + 1) * of.Count / 17);
                if (to > from) node.Below[i] = Grow(of[from..to]);
                if (i < 16) node.Words.Add(of[to]);
                from = to + 1;
            }
            return node;
        }
        Grow(words);
        for (int i = 1; i < nodes.Count; i++) nodes[i].Address = nodes[i - 1].Address + nodes[i - 1].Size;
        var index = new List<byte>();
        void Long(long n) { index.AddRange(BigEndian((int)(n >> 32))); index.AddRange(BigEndian((int)n)); }
        foreach (var node in nodes)
        {
            index.AddRange(BigEndian(node.Words.Count));
            foreach (var (key, _, _) in node.Words) { index.AddRange(BigEndian(key.Length)); index.AddRange(key); }
            index.AddRange(BigEndian(node.Words.Count));
            foreach (var (_, at, length) in node.Words) { Long(at); index.AddRange(BigEndian(length)); }
            foreach (var below in node.Below) Long(below?.Address ?? 0);
        }
        return ([.. index], [.. data]);
    }

    /// <summary>파일의 청한 부분 (범위를 안 청했으면 통째로)</summary>
    private static HttpResponseMessage Part(byte[] bytes, RangeHeaderValue? range)
    {
        if (range?.Ranges.FirstOrDefault() is not { } part) return Bytes(bytes);
        long from = part.From ?? 0, to = Math.Min(part.To ?? bytes.Length - 1, bytes.Length - 1);
        if (from >= bytes.Length) return Status(HttpStatusCode.RequestedRangeNotSatisfiable);
        var answer = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes[(int)from..(int)(to + 1)]) };
        answer.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, bytes.Length);
        return answer;
    }

    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
}
