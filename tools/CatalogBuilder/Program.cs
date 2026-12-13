using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModManager;

// Builds the catalog file every mod manager downloads instead of asking GitHub itself: the latest release, README and game version of
// every repository in the mod list and of GitHub's search results. Once a day GitHub's code search adds every repository whose source
// declares a MelonLoader mod for the game to the list. With a Discord bot token it also reads the Mods channels of the server:
// repositories posted there are added to the list, and each repository keeps its newest release post as its card.
// Usage: CatalogBuilder <mod list> <catalog file>; GITHUB_TOKEN is required, DISCORD_BOT_TOKEN is optional.

var listPath = args.Length > 0 ? args[0] : "github.txt";
var feedPath = args.Length > 1 ? args[1] : "github.json";
var ghToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
if (string.IsNullOrEmpty(ghToken)) { Console.Error.WriteLine("GITHUB_TOKEN is not set"); return 1; }
var botToken = Environment.GetEnvironmentVariable("DISCORD_BOT_TOKEN");

var http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("TLD-ModManager-catalog");
var now = DateTime.UtcNow;

Core.GitHubCache old;
try { old = JsonSerializer.Deserialize<Core.GitHubCache>(File.ReadAllText(feedPath)) ?? new(); }
catch { old = new(); }
var listLines = File.ReadAllLines(listPath);
var listed = new SortedSet<string>(listLines.Select(l => l.Trim()).Where(IsRepo), StringComparer.OrdinalIgnoreCase);
var posts = new Dictionary<string, (Core.Post post, ulong id)>(StringComparer.OrdinalIgnoreCase);
foreach (var (repo, r) in old.Releases)
    if (r.Discord != null) posts[repo] = (r.Discord, MessageId(r.Discord.Url));
var after = new Dictionary<string, string>(old.DiscordAfter);

if (!string.IsNullOrEmpty(botToken))
{
    await ReadDiscord();
    await RefreshImages();
}
else Console.WriteLine("DISCORD_BOT_TOKEN is not set: Discord is not read");

var codeSearched = old.CodeSearched;
if (now - codeSearched > TimeSpan.FromDays(1))
    try { await CodeSearch(); codeSearched = now; }
    catch (Exception e) { Console.WriteLine("Code search failed, trying again next run: " + e.Message); }
var found = await Search();
var repos = listed.Concat(found).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
var releases = new Dictionary<string, Core.Release>(StringComparer.OrdinalIgnoreCase);
foreach (var chunk in repos.Chunk(40)) await ReadRepositories(chunk, releases);
// pictures travel in the catalog file, so the manager shows them without talking to tldmods.net itself
try { Core.FillPictures(releases, Core.ParseCatalog(await http.GetStringAsync(Core.ApiUrl))); }
catch (Exception e) { Console.WriteLine("Pictures of tldmods.net not added: " + e.Message); }

var feed = new Core.GitHubCache
{
    Releases = releases, Found = found, Searched = now, Listed = listed.ToList(), DiscordAfter = after, CodeSearched = codeSearched,
};
File.WriteAllText(feedPath, JsonSerializer.Serialize(feed));
Console.WriteLine($"{releases.Count} repositories, {releases.Values.Count(r => r.Tag.Length > 0)} with a release, {posts.Count} Discord posts -> {feedPath}");

var header = listLines.TakeWhile(l => l.StartsWith('#')).ToList();
var newList = header.Concat(listed).ToArray();
if (!newList.SequenceEqual(listLines.Select(l => l.TrimEnd())))
{
    File.WriteAllLines(listPath, newList);
    Console.WriteLine($"mod list: {listed.Count} repositories");
}
return 0;

// ---------------- Discord ----------------

async Task ReadDiscord()
{
    const string guild = "322211727192358914";
    var channels = new (string name, string id)[]
    {
        ("New mod releases", "323038653049995265"), ("Untested mod releases", "1159596536485924934"),
        ("Probational mod releases", "1163595985881157642"), ("Contributor mod releases", "1570106230658306108"),
    };
    foreach (var (name, id) in channels)
    {
        var messages = new List<JsonNode>();
        if (after.TryGetValue(id, out var last))
            for (var page = await Discord($"channels/{id}/messages?limit=100&after={last}"); page.Count > 0; page = await Discord($"channels/{id}/messages?limit=100&after={last}"))
            {
                messages.AddRange(page!);
                last = page.Max(m => ulong.Parse((string)m!["id"]!)).ToString();
                if (page.Count < 100) break;
            }
        else // the first run reads the whole history, newest first
            for (string before = null; ;)
            {
                var page = await Discord($"channels/{id}/messages?limit=100" + (before != null ? "&before=" + before : ""));
                if (page.Count == 0) break;
                messages.AddRange(page!);
                before = page.Min(m => ulong.Parse((string)m!["id"]!)).ToString();
                if (page.Count < 100) break;
            }
        if (messages.Count == 0) continue;
        after[id] = messages.Max(m => ulong.Parse((string)m["id"]!)).ToString();

        foreach (var m in messages.OrderBy(m => ulong.Parse((string)m["id"]!)))
        {
            var content = (string)m["content"] ?? "";
            var links = Regex.Matches(content, @"https?://[^\s<>()\]]+").Select(x => x.Value)
                .Concat((m["embeds"]?.AsArray() ?? new JsonArray()).Select(e => (string)e?["url"]).Where(u => u != null)).ToList();
            var repoLinks = links.Select(Core.RepoOf).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (repoLinks.Count == 0) continue;
            foreach (var r in repoLinks) listed.Add(r);

            var post = Core.ParsePost(content);
            if (post == null) continue;
            // the card belongs to the mod's own repository: the one linked as "Repo", else the first one
            var own = Core.RepoOf(Regex.Match(content, @"\[\s*Repo(?:sitory)?\s*\]\((https?://[^)\s]+)", RegexOptions.IgnoreCase).Groups[1].Value) ?? repoLinks[0];
            ulong mid = ulong.Parse((string)m["id"]!);
            if (posts.TryGetValue(own, out var have) && have.id > mid) continue;
            post.Channel = name;
            post.Date = ((string)m["timestamp"] ?? "").Length >= 10 ? ((string)m["timestamp"])![..10] : "";
            post.Url = $"https://discord.com/channels/{guild}/{id}/{mid}";
            post.Image = (m["attachments"]?.AsArray() ?? new JsonArray())
                .Where(a => ((string)a?["content_type"] ?? "") is "image/png" or "image/jpeg")
                .Select(a => (string)a!["url"]).FirstOrDefault();
            posts[own] = (post, mid);
        }
        Console.WriteLine($"Discord #{name}: {messages.Count} new messages");
    }
}

// attachment links are signed and expire after about a day, so every run asks Discord for fresh ones
async Task RefreshImages()
{
    var urls = posts.Values.Select(p => p.post.Image).Where(u => u != null && u.Contains("discordapp")).Distinct().ToList();
    var fresh = new Dictionary<string, string>();
    foreach (var chunk in urls.Chunk(50))
    {
        var body = new JsonObject { ["attachment_urls"] = new JsonArray(chunk.Select(u => (JsonNode)u).ToArray()) };
        var res = await Send(() => new HttpRequestMessage(HttpMethod.Post, "https://discord.com/api/v10/attachments/refresh-urls")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), Headers = { { "Authorization", "Bot " + botToken } },
        });
        foreach (var r in JsonNode.Parse(res)?["refreshed_urls"]?.AsArray() ?? new JsonArray())
            fresh[(string)r!["original"]!] = (string)r["refreshed"]!;
    }
    foreach (var p in posts.Values) if (p.post.Image != null && fresh.TryGetValue(p.post.Image, out var u)) p.post.Image = u;
}

async Task<JsonArray> Discord(string path) =>
    JsonNode.Parse(await Send(() => new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/" + path) { Headers = { { "Authorization", "Bot " + botToken } } }))!.AsArray();

// ---------------- GitHub ----------------

// every mod for the game declares [assembly: MelonGame("Hinterland", "TheLongDark")]; code search allows 10 requests a minute and 1000 results
async Task CodeSearch()
{
    int before = listed.Count;
    for (int page = 1; page <= 10; page++)
    {
        var json = await Send(() => new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/search/code?per_page=100&page=" + page + "&q=" + Uri.EscapeDataString("\"MelonGame(\\\"Hinterland\\\", \\\"TheLongDark\\\")\""))
        { Headers = { { "Authorization", "Bearer " + ghToken } } });
        var items = JsonNode.Parse(json)!["items"]!.AsArray();
        foreach (var it in items)
            if (!(bool)(it!["repository"]!["fork"] ?? false)) listed.Add((string)it["repository"]!["full_name"]!);
        if (items.Count < 100) break;
        await Task.Delay(TimeSpan.FromSeconds(7));
    }
    Console.WriteLine($"Code search: {listed.Count - before} new repositories");
}

async Task<List<string>> Search()
{
    var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var q in Core.SearchQueries)
    {
        var json = await Send(() => new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/search/repositories?per_page=100&sort=updated&q=" + Uri.EscapeDataString(q))
        { Headers = { { "Authorization", "Bearer " + ghToken } } });
        foreach (var it in JsonNode.Parse(json)!["items"]!.AsArray())
            if (!(bool)it!["fork"]! && DateTime.TryParse((string)it["pushed_at"], out var pushed) && now - pushed < TimeSpan.FromDays(730))
                result.Add((string)it["full_name"]!);
    }
    result.ExceptWith(listed);
    return result.ToList();
}

async Task ReadRepositories(string[] chunk, Dictionary<string, Core.Release> into)
{
    var q = new StringBuilder("query{");
    for (int i = 0; i < chunk.Length; i++)
    {
        var parts = chunk[i].Split('/');
        q.Append($"r{i}:repository(owner:{JsonSerializer.Serialize(parts[0])},name:{JsonSerializer.Serialize(parts[1])}){{")
         .Append("latestRelease{tagName publishedAt description releaseAssets(first:50){nodes{downloadUrl}}}")
         .Append(string.Concat(Core.ReadmeNames.Select((n, k) => $" m{k}:object(expression:\"HEAD:{n}\"){{...on Blob{{text}}}}")) + "}");
    }
    q.Append('}');
    var body = new JsonObject { ["query"] = q.ToString() }.ToJsonString();
    var json = await Send(() => new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql")
    { Content = new StringContent(body, Encoding.UTF8, "application/json"), Headers = { { "Authorization", "Bearer " + ghToken } } });
    var data = JsonNode.Parse(json)?["data"];
    if (data == null) throw new InvalidDataException("GraphQL: " + json[..Math.Min(500, json.Length)]);
    for (int i = 0; i < chunk.Length; i++)
    {
        var repo = chunk[i];
        var node = data[$"r{i}"]; // null: deleted, renamed away or private
        var r = new Core.Release { Checked = now };
        var rel = node?["latestRelease"];
        if (rel != null)
        {
            r.Tag = (string)rel["tagName"] ?? "";
            r.Date = ((string)rel["publishedAt"] ?? "").Length >= 10 ? ((string)rel["publishedAt"])![..10] : "";
            r.Assets = rel["releaseAssets"]!["nodes"]!.AsArray().Select(a => (string)a!["downloadUrl"]).Where(u => u != null).ToArray()!;
        }
        var md = Enumerable.Range(0, Core.ReadmeNames.Length).Select(k => (string)node?[$"m{k}"]?["text"]).FirstOrDefault(t => t != null);
        (r.Readme, r.Images) = md == null ? ("", Array.Empty<string>()) : Core.ParseReadme(repo, md);
        posts.TryGetValue(repo, out var post);
        r.Discord = post.post;
        r.Tld = new[] { post.post?.Text, (string)rel?["description"], r.Readme }.Select(t => Core.StatedTld(t ?? "")).FirstOrDefault(v => v.Length > 0) ?? "";
        into[repo] = r;
    }
}

// ---------------- helpers ----------------

// both APIs answer 429 / 403 with a time to wait; anything else is an error that stops the run, so a broken file is never published
async Task<string> Send(Func<HttpRequestMessage> make)
{
    for (int attempt = 0; ; attempt++)
    {
        using var res = await http.SendAsync(make());
        var text = await res.Content.ReadAsStringAsync();
        if (res.IsSuccessStatusCode) return text;
        if (attempt < 5 && (res.StatusCode == HttpStatusCode.TooManyRequests || res.StatusCode == HttpStatusCode.Forbidden && res.Headers.RetryAfter != null || (int)res.StatusCode >= 500))
        {
            var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(double.TryParse((string)JsonNode.Parse(text.StartsWith('{') ? text : "{}")?["retry_after"]?.ToString(), out var s) ? s + 0.5 : 10 * (attempt + 1));
            await Task.Delay(wait);
            continue;
        }
        throw new HttpRequestException($"{(int)res.StatusCode} {res.RequestMessage?.RequestUri}: {text[..Math.Min(300, text.Length)]}");
    }
}

static bool IsRepo(string l) => Regex.IsMatch(l, @"^[\w.-]+/[\w.-]+$");

static ulong MessageId(string url) => ulong.TryParse(url?.Split('/').LastOrDefault(), out var id) ? id : 0;
