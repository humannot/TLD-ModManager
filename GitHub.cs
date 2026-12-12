using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModManager;

// Mods come from the GitHub releases of the repositories in github.txt (collected from the Mods channels of The Long Dark Modding Discord)
// and of those GitHub's repository search finds. With tldmods.net turned on, its catalog comes first, and every catalog mod whose files
// come from a GitHub repository gets that repository's newest release when it is a higher version.
// Release pages are read instead of the REST API, which allows only 60 anonymous requests an hour; the search API (10 a minute) runs once a day.
public sealed partial class Core
{
    public sealed class Release
    {
        public string Tag { get; set; } = "";
        public string Date { get; set; } = "";
        public string[] Assets { get; set; } = Array.Empty<string>();
        public DateTime Checked { get; set; }
    }

    public sealed class GitHubCache
    {
        public Dictionary<string, Release> Releases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Found { get; set; } = new();
        public DateTime Searched { get; set; }
    }

    static readonly TimeSpan ReleaseTtl = TimeSpan.FromHours(6), SearchTtl = TimeSpan.FromDays(1);
    // github.com answers 429 to bursts: two requests at a time with a pause, a bounded number per round (oldest first), and the round stops at the first 429
    const int ParallelChecks = 2, ChecksPerRound = 120;
    static readonly string[] SearchQueries = { "topic:thelongdark", "melonloader tld in:name,description,readme", "melonloader \"the long dark\" in:description,readme" };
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
        if (force || DateTime.UtcNow - gh.Searched > SearchTtl) { FetchSharedList(); Search(gh); }

        var repos = RepoList(gh, out _);

        DateTime Last(string r) => gh.Releases.TryGetValue(r, out var c) ? c.Checked : DateTime.MinValue;
        var stale = repos.Where(r => force || DateTime.UtcNow - Last(r) > ReleaseTtl).OrderBy(Last).Take(ChecksPerRound).ToList();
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
        _log($"GitHub: checked {done} of {repos.Count} repositories" + (done < stale.Count ? $", {stale.Count - done} left for the next round" : ""));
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
    /// The mod list: the one built into the plugin, the shared copy of it from the plugin's repository (so mods released after this build show up too),
    /// the user's own additions in UserData/ModManager/github.txt, then tldmods.net's GitHub-hosted mods when it is on, then the search results.
    /// </summary>
    List<string> RepoList(GitHubCache gh, out HashSet<string> listed)
    {
        using var res = typeof(Core).Assembly.GetManifestResourceStream("github.txt");
        var text = res == null ? "" : new StreamReader(res).ReadToEnd();
        foreach (var f in new[] { SharedListPath, Path.Combine(DataDir, "github.txt") })
            if (File.Exists(f)) text += "\n" + File.ReadAllText(f);
        listed = new(text.Split('\n').Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"^[\w.-]+/[\w.-]+$")), StringComparer.OrdinalIgnoreCase);
        return listed.Concat(_tldmods.SelectMany(Repos)).Concat(gh.Found).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    string SharedListPath => Path.Combine(DataDir, "github-shared.txt");

    void FetchSharedList()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var text = Http.GetStringAsync($"https://raw.githubusercontent.com/{SelfRepo}/main/github.txt", cts.Token).GetAwaiter().GetResult();
            File.WriteAllText(SharedListPath, text);
        }
        catch (Exception e) { _log("Shared mod list not updated (" + e.Message + ")"); }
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
        using var head = Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{repo}/releases/latest"), cts.Token).GetAwaiter().GetResult();
        if (head.StatusCode == System.Net.HttpStatusCode.NotFound) return new Release { Checked = DateTime.UtcNow }; // deleted or private
        head.EnsureSuccessStatusCode();
        // followed redirects end at .../releases/tag/<tag>, also for renamed repositories; without releases they end at .../releases
        var url = head.RequestMessage!.RequestUri!.AbsoluteUri;
        int i = url.IndexOf("/releases/tag/", StringComparison.Ordinal);
        if (i < 0) return new Release { Checked = DateTime.UtcNow };
        var tag = Uri.UnescapeDataString(url[(i + "/releases/tag/".Length)..]);
        if (old != null && old.Tag == tag && old.Assets.Length > 0) { old.Checked = DateTime.UtcNow; return old; } // the asset list of a tag rarely changes
        var html = Http.GetStringAsync(url[..i] + "/releases/expanded_assets/" + Uri.EscapeDataString(tag), cts.Token).GetAwaiter().GetResult();
        return ParseAssets(tag, html);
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
                int i = target == null ? -1 : result.IndexOf(target);
                if (i < 0 || version.Length == 0 || CompareVersions(version, target.Version) <= 0) continue;
                // files hosted elsewhere would be lost by swapping the download list
                if (!target.Files.All(f => string.Equals(RepoOf(f), repo, StringComparison.OrdinalIgnoreCase))) continue;
                var newer = target.Copy();
                newer.Version = version; newer.Downloads = files; newer.Updated = r.Date; newer.FromGitHub = true;
                newer.TestedTld = ""; // the tested game version belongs to the older files
                result[i] = newer;
                continue;
            }

            if (stems.Any(s => names.Contains(Norm(s)))) continue; // already in the catalog under another repository (a fork or a mirror)
            // a new entry needs a release that is a mod (not only an archive of a tool) and a version; another mod manager would fight this one over the same files
            // the list goes back to 2017; releases older than the game's Il2Cpp build (2.06, December 2022) cannot load in the current game
            if (string.CompareOrdinal(r.Date, OldestUsableRelease) < 0 && r.Date.Length > 0) continue;
            if (version.Length == 0 || !files.Any(f => f.EndsWith(".dll", true, null) || f.EndsWith(".modcomponent", true, null))) continue;
            if (repo.Equals(SelfRepo, StringComparison.OrdinalIgnoreCase) || stems.Any(s => Norm(s).Contains("modmanager"))) continue;
            var name = stems.FirstOrDefault(s => !s.Equals(repo.Split('/')[0], StringComparison.OrdinalIgnoreCase)) ?? stems[0];
            names.Add(Norm(name));
            result.Add(new ModEntry
            {
                Name = name, Title = name.Replace('_', ' ').Replace('.', ' '), Author = repo.Split('/')[0], Version = version, FromGitHub = true, AutoUpdate = trusted?.Contains(repo) == true,
                ModUrl = "https://github.com/" + repo, Updated = r.Date, Downloads = files, Categories = new[] { "GitHub" },
                Description = "https://github.com/" + repo,
            });
        }
        return result.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    const string OldestUsableRelease = "2022-12-01";

    static readonly HashSet<string> LoaderFiles = new(StringComparer.OrdinalIgnoreCase) { "winhttp", "version", "dinput8", "dobby", "d3d11", "dxgi", "MelonLoader", "0Harmony" };

    /// <summary>"Forager.s.Delight", "Forager's Delight" and "ForagersDelight" are one name.</summary>
    static string Norm(string s) => Regex.Replace(s, "[^a-zA-Z0-9]", "").ToLowerInvariant();

    /// <summary>"FireForecast-v1.0.0.zip" is the mod "FireForecast".</summary>
    static string Stem(string file) => Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[-_. ]v?\d+(\.\d+)+$", "", RegexOptions.IgnoreCase);
}
