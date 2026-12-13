using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModManager;

// Mods come from the GitHub releases of the repositories in the mod list (collected from the Mods channels of The Long Dark Modding Discord
// and from GitHub's code search) and of those GitHub's repository search finds. A scheduled job running tools/CatalogBuilder gathers all of that every hour
// into one file on the catalog branch, so a game asks GitHub once instead of hundreds of times; it asks GitHub directly only for repositories
// that file does not cover (the user's own additions, tldmods.net mods) and when the file cannot be loaded.
// With tldmods.net turned on, its catalog comes first, and every catalog mod whose files come from a GitHub repository gets that repository's
// newest release when it is a higher version.
// Release pages are read instead of the REST API, which allows only 60 anonymous requests an hour; the search API (10 a minute) runs once a day.
public sealed partial class Core
{
    public sealed class Release
    {
        public string Tag { get; set; } = "";
        public string Date { get; set; } = "";
        public string[] Assets { get; set; } = Array.Empty<string>();
        public DateTime Checked { get; set; }
        /// <summary>README as plain text and its PNG/JPEG pictures; null = not read yet, read again for every new tag.</summary>
        public string Readme { get; set; }
        public string[] Images { get; set; } = Array.Empty<string>();
        /// <summary>Game version named in the release post, the release notes or the README; "" when none names one.</summary>
        public string Tld { get; set; } = "";
        /// <summary>The newest post about this repository in the Mods channels of the Discord server, or null.</summary>
        public Post Discord { get; set; }
    }

    /// <summary>A release post: "# Name v1.0" on the first line, then the text; the channel says how far the mod has been tested.</summary>
    public sealed class Post
    {
        public string Channel { get; set; } = "";
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";
        public string Image { get; set; }
        public string Date { get; set; } = "";
        public string Url { get; set; } = "";
    }

    public sealed class GitHubCache
    {
        public Dictionary<string, Release> Releases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Found { get; set; } = new();
        public DateTime Searched { get; set; }
        /// <summary>The curated list as the catalog file has it (built from Discord posts and GitHub's code search); auto-update trusts these.</summary>
        public List<string> Listed { get; set; } = new();
        /// <summary>Repositories the catalog file covers, and its ETag, so an unchanged file is not downloaded again.</summary>
        public List<string> Fed { get; set; } = new();
        public string FeedEtag { get; set; }
        /// <summary>Catalog builder only: when GitHub's code search last ran.</summary>
        public DateTime CodeSearched { get; set; }
        /// <summary>Catalog builder only: the newest message read in each Discord channel.</summary>
        public Dictionary<string, string> DiscordAfter { get; set; } = new();
    }

    const string FeedUrl = "https://raw.githubusercontent.com/" + SelfRepo + "/catalog/github.json";

    static readonly TimeSpan ReleaseTtl = TimeSpan.FromHours(6), SearchTtl = TimeSpan.FromDays(1);
    // github.com answers 429 to bursts: two requests at a time with a pause, a bounded number per round (oldest first), and the round stops at the first 429
    const int ParallelChecks = 2, ChecksPerRound = 120;
    public static readonly string[] SearchQueries = { "topic:thelongdark", "melonloader tld in:name,description,readme", "melonloader \"the long dark\" in:description,readme" };
    static readonly Regex RepoInUrl = new(@"github\.com/([\w.-]+)/([\w.-]+?)(?:\.git)?(?:[/?#]|$)", RegexOptions.IgnoreCase);

    List<ModEntry> _tldmods = new();
    GitHubCache _gh;
    readonly object _refreshLock = new();
    string GitHubCachePath => Path.Combine(DataDir, "github.json");

    GitHubCache Gh
    {
        get
        {
            if (_gh != null) return _gh;
            try { _gh = JsonSerializer.Deserialize<GitHubCache>(File.ReadAllText(GitHubCachePath)) ?? new(); }
            catch { _gh = new(); }
            _gh.Releases = new(_gh.Releases, StringComparer.OrdinalIgnoreCase);
            return _gh;
        }
    }

    /// <summary>The tldmods.net catalog (when on) and then GitHub; one refresh at a time. Blocking; call off the main thread.</summary>
    public void Refresh(bool catalog, bool force)
    {
        lock (_refreshLock)
        {
            if (catalog) LoadCatalog();
            LoadGitHub(force);
            Scan(); // installed mods point at the entries just published
        }
    }

    /// <summary>"owner/repo" of a GitHub address, or null.</summary>
    public static string RepoOf(string url)
    {
        var m = RepoInUrl.Match(url ?? "");
        if (!m.Success || m.Groups[1].Value is "orgs" or "sponsors" or "user-attachments" or "topics") return null;
        return m.Groups[1].Value + "/" + m.Groups[2].Value;
    }

    static IEnumerable<string> Repos(ModEntry e) => e.Files.Append(e.ModUrl).Select(RepoOf).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase);

    void LoadGitHub(bool force)
    {
        var gh = Gh;
        bool fed = FetchFeed(gh, force);
        if (!fed && (force || DateTime.UtcNow - gh.Searched > SearchTtl)) Search(gh);

        var repos = RepoList(gh, out _);
        var covered = fed ? new HashSet<string>(gh.Fed, StringComparer.OrdinalIgnoreCase) : new HashSet<string>();

        DateTime Last(string r) => gh.Releases.TryGetValue(r, out var c) ? c.Checked : DateTime.MinValue;
        var stale = repos.Where(r => !covered.Contains(r) && (force || DateTime.UtcNow - Last(r) > ReleaseTtl)).OrderBy(Last).Take(ChecksPerRound).ToList();
        int failed = 0, done = 0;
        using var stop = new CancellationTokenSource();
        try
        {
            Parallel.ForEach(stale, new ParallelOptions { MaxDegreeOfParallelism = ParallelChecks, CancellationToken = stop.Token }, repo =>
            {
                Release old;
                lock (gh) gh.Releases.TryGetValue(repo, out old);
                try { var r = FetchRelease(repo, old); lock (gh) gh.Releases[repo] = r; Interlocked.Increment(ref done); Thread.Sleep(500); }
                catch (Exception e)
                {
                    if (Interlocked.Increment(ref failed) == 1) _log("GitHub: " + repo + ": " + e.Message); // offline or rate limited: the cached release stays
                    if (e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }) stop.Cancel();
                }
            });
        }
        catch (OperationCanceledException) { }
        if (stale.Count > 0) _log($"GitHub: checked {done} of {repos.Count - covered.Count} repositories" + (done < stale.Count ? $", {stale.Count - done} left for the next round" : ""));
        if (done > 0) SaveGh();
        PublishMerged();
    }

    void PublishMerged()
    {
        var gh = Gh;
        var repos = RepoList(gh, out var listed);
        Publish(MergeGitHub(_tldmods, repos.Where(gh.Releases.ContainsKey).Select(r => (r, gh.Releases[r])), listed));
    }

    /// <summary>
    /// The mod list: the one in the catalog file, the user's own additions in UserData/ModManager/github.txt, then tldmods.net's GitHub-hosted mods when it is on, then the search results.
    /// </summary>
    List<string> RepoList(GitHubCache gh, out HashSet<string> listed)
    {
        var text = string.Join("\n", gh.Listed);
        var own = Path.Combine(DataDir, "github.txt");
        if (File.Exists(own)) text += "\n" + File.ReadAllText(own);
        listed = new(text.Split('\n').Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"^[\w.-]+/[\w.-]+$")), StringComparer.OrdinalIgnoreCase);
        return listed.Concat(_tldmods.SelectMany(Repos)).Concat(gh.Found).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Loads the catalog file into the cache; false when it cannot be loaded, and GitHub is then asked directly.</summary>
    bool FetchFeed(GitHubCache gh, bool force)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, FeedUrl);
            if (!force && gh.FeedEtag != null && gh.Fed.Count > 0) req.Headers.TryAddWithoutValidation("If-None-Match", gh.FeedEtag);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var res = Http.SendAsync(req, cts.Token).GetAwaiter().GetResult();
            if (res.StatusCode == System.Net.HttpStatusCode.NotModified) return true;
            res.EnsureSuccessStatusCode();
            var feed = JsonSerializer.Deserialize<GitHubCache>(res.Content.ReadAsStringAsync().GetAwaiter().GetResult()) ?? throw new InvalidDataException("empty catalog file");
            lock (gh)
            {
                foreach (var p in feed.Releases) gh.Releases[p.Key] = p.Value;
                gh.Found = feed.Found; gh.Searched = feed.Searched; gh.Listed = feed.Listed;
                gh.Fed = feed.Releases.Keys.ToList(); gh.FeedEtag = res.Headers.ETag?.Tag;
            }
            _log($"Catalog file: {feed.Releases.Count} repositories, built {feed.Searched:yyyy-MM-dd HH:mm} UTC");
            SaveGh();
            return true;
        }
        catch (Exception e) { _log("Catalog file not loaded (" + e.Message + "), asking GitHub directly"); return false; }
    }

    void SaveGh() { lock (_gh) File.WriteAllText(GitHubCachePath, JsonSerializer.Serialize(_gh)); }

    /// <summary>Repositories of TLD mods pushed to in the last two years (older ones predate the game's current mod loader).</summary>
    void Search(GitHubCache gh)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var q in SearchQueries)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var json = Http.GetStringAsync("https://api.github.com/search/repositories?per_page=100&sort=updated&q=" + Uri.EscapeDataString(q), cts.Token).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                foreach (var it in doc.RootElement.GetProperty("items").EnumerateArray())
                    if (!Bool(it, "fork") && DateTime.TryParse(Str(it, "pushed_at"), out var pushed) && DateTime.UtcNow - pushed < TimeSpan.FromDays(730))
                        found.Add(Str(it, "full_name"));
            }
        }
        catch (Exception e) { _log("GitHub search failed (" + e.Message + "), keeping the last results"); return; }
        gh.Found = found.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
        gh.Searched = DateTime.UtcNow;
    }

    static Release FetchRelease(string repo, Release old)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        // a GET rather than a HEAD: the same one request also brings the release notes
        using var page = Http.GetAsync($"https://github.com/{repo}/releases/latest", cts.Token).GetAwaiter().GetResult();
        if (page.StatusCode == System.Net.HttpStatusCode.NotFound) return new Release { Checked = DateTime.UtcNow }; // deleted or private
        page.EnsureSuccessStatusCode();
        // followed redirects end at .../releases/tag/<tag>, also for renamed repositories; without releases they end at .../releases
        var url = page.RequestMessage!.RequestUri!.AbsoluteUri;
        int i = url.IndexOf("/releases/tag/", StringComparison.Ordinal);
        if (i < 0) return new Release { Checked = DateTime.UtcNow };
        var tag = Uri.UnescapeDataString(url[(i + "/releases/tag/".Length)..]);
        Release r;
        if (old != null && old.Tag == tag && old.Assets.Length > 0) { r = old; r.Checked = DateTime.UtcNow; } // the asset list of a tag rarely changes
        else r = ParseAssets(tag, Http.GetStringAsync(url[..i] + "/releases/expanded_assets/" + Uri.EscapeDataString(tag), cts.Token).GetAwaiter().GetResult());
        if (r.Readme == null) (r.Readme, r.Images) = FetchReadme(repo);
        var notes = Regex.Match(page.Content.ReadAsStringAsync().GetAwaiter().GetResult(), "class=\"markdown-body[^\"]*\"[^>]*>(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
        r.Tld = StatedTld(Regex.Replace(notes, "<[^>]+>", " ")) is { Length: > 0 } v ? v : StatedTld(r.Readme ?? "");
        return r;
    }

    /// <summary>A release post as a card: its "# " line is the name (without the version), the rest is the text up to the "Links" part; null without a "# " line.</summary>
    public static Post ParsePost(string content)
    {
        content = (content ?? "").Replace("\r", "");
        var m = Regex.Match(content, @"^[ \t]*#[ \t]+(.+)$", RegexOptions.Multiline);
        if (!m.Success) return null;
        var body = Regex.Replace(content[(m.Index + m.Length)..], @"^[ \t]*#{1,6}[ \t]*Links[ \t]*$[\s\S]*", "", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var title = Regex.Replace(Regex.Replace(m.Groups[1].Value, @"\*\*|__|`", ""), @"\s+v?\d+(\.\d+)+.*$", "").Trim();
        return new Post { Title = title, Text = ParseReadme("", body).text };
    }

    /// <summary>The newest game version the text says the mod is made or tested for ("updated for 2.60", "TLD v2.59"), or "".</summary>
    public static string StatedTld(string text) => Regex.Matches(text,
            @"(?:TLD|Long\s?Dark|game(?:\s+version)?|updated?\s+(?:for|to)|compatible\s+with|tested\s+(?:on|with)|works\s+(?:on|with))[^0-9\n]{0,12}v?([12]\.\d{2})(?!\d)",
            RegexOptions.IgnoreCase)
        .Select(m => m.Groups[1].Value).OrderBy(v => v, Comparer<string>.Create(CompareVersions)).LastOrDefault() ?? "";

    // Release dates of the game's Survival versions from 2.00 on (Steam announcements); a mod that names no game version gets the one current at its release.
    static readonly (string date, string version)[] GameReleases =
    {
        ("2022-04-06", "2.00"), ("2022-12-06", "2.03"), ("2022-12-10", "2.04"), ("2022-12-16", "2.05"), ("2022-12-20", "2.06"), ("2023-03-17", "2.07"),
        ("2023-03-21", "2.08"), ("2023-03-30", "2.10"), ("2023-04-05", "2.12"), ("2023-04-20", "2.15"), ("2023-04-26", "2.16"), ("2023-06-21", "2.17"),
        ("2023-06-23", "2.18"), ("2023-06-28", "2.19"), ("2023-07-13", "2.20"), ("2023-12-05", "2.25"), ("2023-12-14", "2.26"), ("2024-01-24", "2.27"),
        ("2024-06-24", "2.28"), ("2024-06-25", "2.29"), ("2024-07-04", "2.31"), ("2024-08-07", "2.32"), ("2024-12-06", "2.35"), ("2024-12-16", "2.36"),
        ("2024-12-17", "2.38"), ("2024-12-19", "2.39"), ("2025-03-19", "2.40"), ("2025-05-27", "2.42"), ("2025-05-28", "2.43"), ("2025-06-10", "2.44"),
        ("2025-12-03", "2.50"), ("2025-12-11", "2.51"), ("2026-03-31", "2.52"), ("2026-04-08", "2.54"), ("2026-04-23", "2.55"), ("2026-10-30", "2.59"),
        ("2026-11-05", "2.60"), ("2026-12-08", "2.61"),
    };

    /// <summary>
    /// The newer of the game version the release names and the one current on its date (yyyy-MM-dd); "" when neither is known.
    /// READMEs often keep naming the version a mod was first written for, so a named version never makes a later release look older.
    /// </summary>
    public static string TldOf(Release r)
    {
        var byDate = GameReleases.LastOrDefault(g => r.Date.Length > 0 && string.CompareOrdinal(g.date, r.Date) <= 0).version ?? "";
        var named = r.Tld ?? "";
        return CompareVersions(named, byDate) > 0 ? named : byDate.Length > 0 ? byDate : named;
    }

    /// <summary>The README from raw.githubusercontent.com (not limited like github.com pages); null text when it could not be read, so it is tried again.</summary>
    static (string text, string[] images) FetchReadme(string repo)
    {
        try
        {
            foreach (var name in ReadmeNames)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var res = Http.GetAsync($"https://raw.githubusercontent.com/{repo}/HEAD/{name}", cts.Token).GetAwaiter().GetResult();
                if (res.StatusCode == System.Net.HttpStatusCode.NotFound) continue;
                res.EnsureSuccessStatusCode();
                return ParseReadme(repo, res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
            return ("", Array.Empty<string>());
        }
        catch { return (null, Array.Empty<string>()); }
    }

    // a picture dropped into the GitHub editor can stand in a README as a bare address on its own line
    const string Attachment = @"^[ \t]*(https://github\.com/user-attachments/assets/[\w-]+)[ \t]*\r?$";

    public static readonly string[] ReadmeNames = { "README.md", "readme.md", "Readme.md", "README.MD", "ReadMe.md", "README" };

    /// <summary>
    /// Markdown to the rich text the details panel shows (headings, bold, italic and lists as GitHub lays them out), and the pictures
    /// it links (badges and SVG left out), in order.
    /// </summary>
    public static (string text, string[] images) ParseReadme(string repo, string md)
    {
        md = md.Replace("\r", "");
        string Abs(string u)
        {
            u = u.Trim().Trim('<', '>');
            if (u.StartsWith("//")) u = "https:" + u;
            if (!Regex.IsMatch(u, "^https?://", RegexOptions.IgnoreCase)) u = $"https://raw.githubusercontent.com/{repo}/HEAD/" + u.TrimStart('.', '/');
            return Regex.Replace(u, @"^https://github\.com/([\w.-]+/[\w.-]+)/blob/", "https://github.com/$1/raw/"); // a page that shows the file -> the file
        }
        var images = Regex.Matches(md, @"!\[[^\]]*\]\(\s*(<[^>]+>|[^)\s]+)|<img[^>]*?\ssrc\s*=\s*[""']([^""']+)|" + Attachment, RegexOptions.IgnoreCase | RegexOptions.Multiline)
            .Select(m => Abs(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value))
            .Select(u => Regex.IsMatch(u, @"\.(webp|gif)(\?|$)", RegexOptions.IgnoreCase) ? AsPng(u) : u)
            .Where(u => Decodable(u) && !Regex.IsMatch(u, "shields\\.io|badge|/workflows/", RegexOptions.IgnoreCase))
            .Distinct().ToArray();

        var t = Regex.Replace(md, "```.*?```", "", RegexOptions.Singleline);
        t = Regex.Replace(t, @"!\[[^\]]*\]\([^)]*\)", "");
        t = Regex.Replace(t, Attachment, "", RegexOptions.Multiline);
        t = Regex.Replace(t, @"\[([^\]]*)\]\([^)]*\)", "$1");
        t = Regex.Replace(t, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, "<!--.*?-->|<[^>]+>", "", RegexOptions.Singleline);
        // headings, the two top levels larger (no match evaluator: the game's assemblies hide the attribute such a lambda needs)
        foreach (var (level, open, close) in new[] { ("#", "<size=20><b>", "</b></size>"), ("##", "<size=17><b>", "</b></size>"), ("#{3,6}", "<b>", "</b>") })
            t = Regex.Replace(t, @"^ {0,3}" + level + @"(?!#)[ \t]*(.*?)[ \t#]*$", "\n" + open + "$1" + close + "\n\n", RegexOptions.Multiline);
        t = Regex.Replace(t, @"^ {0,3}>\s?|^\|?[\s:|-]*-[\s:|-]*$", "", RegexOptions.Multiline);
        t = Regex.Replace(t, @"^([ \t]*)[-*+][ \t]+", "$1• ", RegexOptions.Multiline);
        t = Regex.Replace(t, @"(?<!\w)(\*\*|__)(?=\S)([^\n]+?)(?<=\S)\1(?!\w)", "<b>$2</b>");
        t = Regex.Replace(t, @"(?<![*\w])\*(?=[^\s*])([^*\n]+?)(?<=[^\s*])\*(?![*\w])", "<i>$1</i>");
        t = Regex.Replace(t, @"\*\*|__|`", "");
        t = Regex.Replace(System.Net.WebUtility.HtmlDecode(t), @"[ \t]+\n", "\n");
        t = Regex.Replace(t, @"(?<=\S)\n(?![\n|]|[ \t]*•|[ \t]*\d+\. )", " "); // Markdown joins the lines of a paragraph
        t = Regex.Replace(t, @"\n{3,}", "\n\n").Trim();
        if (t.Length > 3000) t = Cut(t, 3000);
        return (t, images);
    }

    /// <summary>The first characters of a rich text, without a half tag and with the open ones closed (Unity shows broken markup as it is).</summary>
    static string Cut(string t, int length)
    {
        t = Regex.Replace(t[..length], @"<[^>]*$", "") + "…";
        var open = new Stack<string>();
        foreach (Match m in Regex.Matches(t, @"<(/?)(b|i|size)\b[^>]*>"))
            if (m.Groups[1].Length == 0) open.Push(m.Groups[2].Value);
            else if (open.Count > 0) open.Pop();
        return t + string.Concat(open.Select(tag => "</" + tag + ">"));
    }

    /// <summary>Gives a repository whose README shows no picture the ones tldmods.net lists for its mod.</summary>
    public static void FillPictures(Dictionary<string, Release> releases, List<ModEntry> tldmods)
    {
        foreach (var e in tldmods)
        {
            var pictures = e.Images.Select(u => Regex.Replace(u, @"^https://github\.com/([\w.-]+/[\w.-]+)/blob/", "https://github.com/$1/raw/"))
                .Select(u => Regex.IsMatch(u, @"\.(webp|gif)(\?|$)", RegexOptions.IgnoreCase) ? AsPng(u) : u)
                .Where(Decodable).ToArray();
            if (pictures.Length == 0) continue;
            foreach (var repo in Repos(e))
                if (releases.TryGetValue(repo, out var r) && (r.Images == null || r.Images.Length == 0)) r.Images = pictures;
        }
    }

    public static Release ParseAssets(string tag, string html) => new()
    {
        Tag = tag,
        Date = Regex.Match(html, "datetime=\"(\\d{4}-\\d\\d-\\d\\d)").Groups[1].Value,
        Assets = Regex.Matches(html, "href=\"(/[\\w.-]+/[\\w.-]+/releases/download/[^\"]+)\"").Select(m => "https://github.com" + m.Groups[1].Value).Distinct().ToArray(),
        Checked = DateTime.UtcNow,
    };

    /// <summary>
    /// A release updates a catalog mod only from the repository the catalog itself downloads that mod from, so a fork can never take it over;
    /// a repository the catalog does not know becomes a new entry unless one of its files is already a catalog mod.
    /// New entries auto-update only when their repository is in the curated list (<paramref name="trusted"/>), never from search results.
    /// </summary>
    public static List<ModEntry> MergeGitHub(List<ModEntry> catalog, IEnumerable<(string repo, Release release)> releases, ISet<string> trusted = null)
    {
        var result = catalog.ToList();
        var byRepo = new Dictionary<string, List<ModEntry>>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in catalog)
        {
            foreach (var r in Repos(e)) { if (!byRepo.TryGetValue(r, out var l)) byRepo[r] = l = new(); l.Add(e); }
            foreach (var n in new[] { e.Name, e.Title }.Concat(e.Aliases).Concat(e.Files.Select(f => Stem(ModEntry.FileName(f))))) names.Add(Norm(n));
        }

        var added = new List<(ModEntry entry, string readme)>();
        foreach (var (repo, r) in releases)
        {
            // loader proxy DLLs shipped next to a mod (winhttp.dll and the like) must never land in Mods
            var files = new ModEntry { Downloads = r.Assets }.Files.Where(f => !LoaderFiles.Contains(Stem(ModEntry.FileName(f)))).ToArray();
            if (files.Length == 0) continue;
            // "RebornV1" or "v1.4_beta" are not versions to update to
            var version = Regex.IsMatch(r.Tag, "alpha|beta|test|rc\\d|pre|dev|nightly", RegexOptions.IgnoreCase) ? "" : Regex.Match(r.Tag, @"\d+(\.\d+)+").Value;
            var stems = files.Select(u => Stem(ModEntry.FileName(u))).ToArray();

            if (byRepo.TryGetValue(repo, out var linked))
            {
                // a repository holding several catalog mods: its latest release belongs to the one with the same file name
                // the release must carry a file of that mod: a repository can hold several mods, and its latest release belongs to one of them
                var target = linked.FirstOrDefault(e => e.Files.Any(f => stems.Any(s => Norm(s) == Norm(Stem(ModEntry.FileName(f))))));
                // a catalog mod that only links a release page takes its files from that release
                if (target == null && linked.Count == 1 && !linked[0].CanInstall) target = linked[0];
                int i = target == null ? -1 : result.IndexOf(target);
                if (i < 0 || version.Length == 0 || CompareVersions(version, target.Version) < (target.CanInstall ? 1 : 0)) continue;
                // files hosted elsewhere would be lost by swapping the download list
                if (!target.Files.All(f => string.Equals(RepoOf(f), repo, StringComparison.OrdinalIgnoreCase))) continue;
                var newer = target.Copy();
                newer.Version = version; newer.Downloads = files; newer.Updated = r.Date; newer.FromGitHub = true;
                newer.TestedTld = TldOf(r); // the catalog's tested version belongs to the older files
                result[i] = newer;
                continue;
            }

            if (stems.Any(s => names.Contains(Norm(s)))) continue; // already in the catalog under another repository (a fork or a mirror)
            // a new entry needs a release with a version and a file the loader or the installer can place (a .zip is unpacked into the mod folders); another mod manager would fight this one over the same files
            // the list goes back to 2017; releases older than the game's Il2Cpp build (2.06, December 2022) cannot load in the current game
            if (string.CompareOrdinal(r.Date, OldestUsableRelease) < 0 && r.Date.Length > 0) continue;
            if (version.Length == 0 || !files.Any(f => f.EndsWith(".dll", true, null) || f.EndsWith(".modcomponent", true, null) || f.EndsWith(".zip", true, null))) continue;
            if (repo.Equals(SelfRepo, StringComparison.OrdinalIgnoreCase) || stems.Any(s => Norm(s).Contains("modmanager"))) continue;
            var name = stems.FirstOrDefault(s => !s.Equals(repo.Split('/')[0], StringComparison.OrdinalIgnoreCase)) ?? stems[0];
            names.Add(Norm(name));
            var post = r.Discord;
            var entry = new ModEntry
            {
                Name = name, Title = post is { Title.Length: > 0 } ? post.Title : name.Replace('_', ' ').Replace('.', ' '), Author = repo.Split('/')[0], Version = version, FromGitHub = true, AutoUpdate = trusted?.Contains(repo) == true,
                ModUrl = "https://github.com/" + repo, Updated = r.Date, Downloads = files, TestedTld = TldOf(r),
                // the Discord channel is the section the mod is listed under
                Categories = new[] { post is { Channel.Length: > 0 } ? post.Channel : "GitHub" },
                Description = (post is { Text.Length: > 0 } ? post.Text + "\n\n" : r.Readme is { Length: > 0 } ? r.Readme + "\n\n" : "") + "https://github.com/" + repo,
                // the picture of the post, then those of the README, then GitHub's preview card of the repository (PNG)
                Images = new[] { post?.Image }.Where(i => i != null).Concat(r.Images ?? Array.Empty<string>()).Append("https://opengraph.githubassets.com/1/" + repo).ToArray(),
            };
            result.Add(entry);
            added.Add((entry, post is { Text.Length: > 0 } ? post.Text : r.Readme ?? ""));
        }

        // a GitHub release carries no dependency list: the other mods its README names where it speaks of requirements
        var patterns = result.Select(m => (m, rx: new[] { m.Name, m.Title }.Concat(m.Files.Select(f => Stem(ModEntry.FileName(f)))).Select(NamePattern).Where(p => p != null).Distinct().ToArray())).ToList();
        foreach (var (entry, readme) in added)
        {
            var paras = readme.Split("\n\n");
            int i = Array.FindIndex(paras, p => Regex.IsMatch(p, @"requir|dependen|prerequisite|you (?:will )?need|needs? to be installed", RegexOptions.IgnoreCase));
            if (i < 0) continue;
            var text = paras[i] + "\n" + (i + 1 < paras.Length ? paras[i + 1] : "");
            entry.Dependencies = patterns.Where(p => p.m != entry && p.rx.Any(rx => Regex.IsMatch(text, rx, RegexOptions.IgnoreCase))).Select(p => p.m.Name).Distinct().ToArray();
        }
        return result.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"ModSettings" also as "Mod Settings" or "Mod-Settings", as a whole word; null for names too short to tell apart from ordinary words.</summary>
    static string NamePattern(string name)
    {
        var words = Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\\d+").Select(m => m.Value).ToArray();
        if (string.Concat(words).Length < 5) return null;
        return @"(?<![A-Za-z0-9])" + string.Join(@"[\s_.-]*", words.Select(Regex.Escape)) + @"(?![A-Za-z0-9])";
    }

    const string OldestUsableRelease = "2022-12-01";

    static readonly HashSet<string> LoaderFiles = new(StringComparer.OrdinalIgnoreCase) { "winhttp", "version", "dinput8", "dobby", "d3d11", "dxgi", "MelonLoader", "0Harmony" };

    /// <summary>"Forager.s.Delight", "Forager's Delight" and "ForagersDelight" are one name.</summary>
    static string Norm(string s) => Regex.Replace(s, "[^a-zA-Z0-9]", "").ToLowerInvariant();

    /// <summary>"FireForecast-v1.0.0.zip" is the mod "FireForecast".</summary>
    static string Stem(string file) => Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[-_. ]v?\d+(\.\d+)+$", "", RegexOptions.IgnoreCase);
}
