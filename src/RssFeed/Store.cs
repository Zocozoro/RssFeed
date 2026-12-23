using System.Text.Json;

namespace RssFeed;

public record ArticleQuery(string? Feed = null, string? Folder = null, bool Unread = false, string? Search = null);
public record ArticlePage(List<Article> Items, string? Next, int Hidden);

/// <summary>
/// Everything the app remembers, held in memory and written to two JSON files.
/// Muted articles are filtered here, so their headlines never reach the browser unasked.
/// </summary>
public class Store
{
    private const int KeepDays = 60;

    private class Library
    {
        public List<Feed> Feeds { get; set; } = [];
        public List<Mute> Mutes { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _lock = new();
    private readonly string _libraryPath, _articlesPath;
    private readonly TimeProvider _clock;
    private readonly Library _library;
    private readonly Dictionary<string, Article> _articles;
    private bool _articlesDirty;

    public Store(string directory, TimeProvider? clock = null)
    {
        Directory.CreateDirectory(directory);
        _clock = clock ?? TimeProvider.System;
        _libraryPath = Path.Combine(directory, "library.json");
        _articlesPath = Path.Combine(directory, "articles.json");
        _library = Read<Library>(_libraryPath) ?? new();
        _articles = (Read<List<Article>>(_articlesPath) ?? []).ToDictionary(a => a.Id);
    }

    private DateTimeOffset Now => _clock.GetUtcNow();

    // ---- Feeds ----

    public List<Feed> Feeds() { lock (_lock) return [.. _library.Feeds]; }

    public Feed? AddFeed(string url, string title, string? siteUrl, string? folder)
    {
        lock (_lock)
        {
            if (_library.Feeds.Any(f => SameUrl(f.Url, url))) return null;
            var feed = new Feed { Url = url, Title = title, SiteUrl = siteUrl, Folder = folder?.Trim() ?? "" };
            _library.Feeds.Add(feed);
            SaveLibrary();
            return feed;
        }
    }

    public bool EditFeed(string id, string? title, string? folder)
    {
        lock (_lock)
        {
            if (_library.Feeds.Find(f => f.Id == id) is not { } feed) return false;
            if (!string.IsNullOrWhiteSpace(title)) feed.Title = title.Trim();
            if (folder is not null) feed.Folder = folder.Trim();
            SaveLibrary();
            return true;
        }
    }

    public bool RemoveFeed(string id)
    {
        lock (_lock)
        {
            if (_library.Feeds.RemoveAll(f => f.Id == id) == 0) return false;
            foreach (var a in _articles.Values.Where(a => a.FeedId == id).ToList()) _articles.Remove(a.Id);
            _articlesDirty = true;
            SaveLibrary();
            return true;
        }
    }

    public void Merge(string feedId, FetchResult result)
    {
        lock (_lock)
        {
            // The feed may have been removed while it was being fetched.
            if (_library.Feeds.Find(f => f.Id == feedId) is not { } feed) return;
            var now = Now;
            feed.LastFetched = now;
            feed.Error = null;
            if (result.Feed is { } parsed)
            {
                feed.ETag = result.ETag;
                feed.LastModified = result.LastModified;
                feed.SiteUrl ??= parsed.SiteUrl;

                var current = new HashSet<string>();
                foreach (var a in parsed.Articles)
                {
                    a.Id = feedId[..8] + a.Id;
                    a.FeedId = feedId;
                    current.Add(a.Id);
                    var old = _articles.GetValueOrDefault(a.Id);
                    a.Read = old?.Read ?? false;
                    // Undated articles take the time first seen; dates in the future would pin themselves to the top.
                    if (a.Published == default) a.Published = old?.Published ?? now;
                    else if (a.Published > now) a.Published = old is not null && old.Published < now ? old.Published : now;
                    _articles[a.Id] = a;
                }
                // Anything still in the feed stays, or it would come back as unread.
                foreach (var a in _articles.Values.Where(a => a.FeedId == feedId && !current.Contains(a.Id) && a.Published < now.AddDays(-KeepDays)).ToList())
                    _articles.Remove(a.Id);
                _articlesDirty = true;
            }
            SaveLibrary();
        }
    }

    public void SetError(string feedId, string error)
    {
        lock (_lock)
        {
            if (_library.Feeds.Find(f => f.Id == feedId) is not { } feed) return;
            feed.Error = error;
            feed.LastFetched = Now;
            SaveLibrary();
        }
    }

    // ---- Articles ----

    public ArticlePage Articles(ArticleQuery query, string? cursor = null, int take = 40)
    {
        lock (_lock)
        {
            var mutes = ActiveMutes();
            var hidden = 0;
            var visible = new List<Article>();
            foreach (var a in Select(query))
            {
                if (mutes.Any(m => MuteMatcher.Matches(m, a))) hidden++;
                else visible.Add(a);
            }
            visible.Sort((x, y) => string.CompareOrdinal(Cursor(y), Cursor(x)));
            var rest = cursor is null ? visible : visible.Where(a => string.CompareOrdinal(Cursor(a), cursor) < 0).ToList();
            var items = rest.Take(take).ToList();
            return new(items, rest.Count > take ? Cursor(items[^1]) : null, hidden);
        }
    }

    public bool MarkArticle(string id, bool read)
    {
        lock (_lock)
        {
            if (!_articles.TryGetValue(id, out var a)) return false;
            a.Read = read;
            _articlesDirty = true;
            return true;
        }
    }

    /// <summary>Muted articles are skipped, so they're still unread when their mute ends.</summary>
    public int MarkAllRead(ArticleQuery query)
    {
        lock (_lock)
        {
            var mutes = ActiveMutes();
            var changed = Select(query with { Unread = true }).Where(a => !mutes.Any(m => MuteMatcher.Matches(m, a))).ToList();
            foreach (var a in changed) a.Read = true;
            _articlesDirty |= changed.Count > 0;
            return changed.Count;
        }
    }

    public Dictionary<string, int> UnreadCounts()
    {
        lock (_lock)
        {
            var mutes = ActiveMutes();
            return _articles.Values.Where(a => !a.Read && !mutes.Any(m => MuteMatcher.Matches(m, a)))
                .GroupBy(a => a.FeedId).ToDictionary(g => g.Key, g => g.Count());
        }
    }

    private IEnumerable<Article> Select(ArticleQuery q)
    {
        var feeds = q.Folder is null ? null : _library.Feeds.Where(f => f.Folder == q.Folder).Select(f => f.Id).ToHashSet();
        var search = q.Search?.Trim();
        return _articles.Values.Where(a =>
            (q.Feed is null || a.FeedId == q.Feed) && (feeds is null || feeds.Contains(a.FeedId)) &&
            (!q.Unread || !a.Read) &&
            (string.IsNullOrEmpty(search) || a.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || a.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)));
    }

    private static string Cursor(Article a) => $"{a.Published.UtcTicks:D19}_{a.Id}";

    // ---- Mutes ----

    public List<(Mute Mute, bool Active, int Matches)> Mutes()
    {
        lock (_lock)
            return [.. _library.Mutes.Select(m => (m, m.IsActive(Now), _articles.Values.Count(a => MuteMatcher.Matches(m, a))))];
    }

    /// <summary>Muting a phrase that's already muted replaces the old entry and its end date.</summary>
    public void AddMutes(IEnumerable<string> phrases, DateTimeOffset? until, bool headlineOnly)
    {
        lock (_lock)
        {
            foreach (var phrase in phrases)
            {
                var mute = new Mute { Phrase = phrase, Created = Now, Until = until, HeadlineOnly = headlineOnly };
                if (mute.Tokens.Length == 0) continue;
                _library.Mutes.RemoveAll(m => m.Tokens.SequenceEqual(mute.Tokens));
                _library.Mutes.Add(mute);
            }
            SaveLibrary();
        }
    }

    public bool EditMute(string id, DateTimeOffset? until, bool headlineOnly)
    {
        lock (_lock)
        {
            if (_library.Mutes.Find(m => m.Id == id) is not { } mute) return false;
            mute.Until = until;
            mute.HeadlineOnly = headlineOnly;
            SaveLibrary();
            return true;
        }
    }

    public bool RemoveMute(string id)
    {
        lock (_lock)
        {
            var removed = _library.Mutes.RemoveAll(m => m.Id == id) > 0;
            if (removed) SaveLibrary();
            return removed;
        }
    }

    public List<Article> HiddenBy(string muteId)
    {
        lock (_lock)
            return _library.Mutes.Find(m => m.Id == muteId) is { } mute
                ? [.. _articles.Values.Where(a => MuteMatcher.Matches(mute, a)).OrderByDescending(a => a.Published).Take(100)] : [];
    }

    public int CountMatches(IEnumerable<string> phrases, bool headlineOnly)
    {
        var mutes = phrases.Select(p => new Mute { Phrase = p, HeadlineOnly = headlineOnly }).ToList();
        lock (_lock) return _articles.Values.Count(a => mutes.Any(m => MuteMatcher.Matches(m, a)));
    }

    private List<Mute> ActiveMutes() { var now = Now; return [.. _library.Mutes.Where(m => m.IsActive(now))]; }

    // ---- Files ----

    /// <summary>Called every few seconds, so a run of clicks doesn't rewrite the article file each time.</summary>
    public void SaveArticles()
    {
        lock (_lock)
        {
            if (!_articlesDirty) return;
            Write(_articlesPath, _articles.Values);
            _articlesDirty = false;
        }
    }

    private void SaveLibrary() => Write(_libraryPath, _library);

    // Write beside the file, then swap, so a crash can't leave half a file behind.
    private static void Write<T>(string path, T value)
    {
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(value, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static T? Read<T>(string path) => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : default;

    private static bool SameUrl(string a, string b) => Bare(a) == Bare(b);
    private static string Bare(string url) => url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..].TrimEnd('/').ToLowerInvariant();
}
