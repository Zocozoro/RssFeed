namespace RssFeed.Tests;

public sealed class StoreTests : IDisposable
{
    private class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "feeds-" + Guid.NewGuid().ToString("n"));
    private readonly Clock _clock = new();
    private readonly Store _store;
    private readonly Feed _feed;

    public StoreTests()
    {
        _store = new Store(_dir, _clock);
        _feed = _store.AddFeed("https://a.test/feed", "A", null, "Gaming")!;
        Fetch("GTA 6 ending leaked", "Halo patch notes");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private void Fetch(params string[] titles) => _store.Merge(_feed.Id, new(new("A", null,
        [.. titles.Select(t => new Article { Id = t, Title = t, Published = _clock.Now.AddHours(-1) })]), new Uri(_feed.Url), null, null));

    private string[] Titles(ArticleQuery? q = null) => [.. _store.Articles(q ?? new()).Items.Select(a => a.Title).Order()];

    [Fact]
    public void Mute_hides_until_it_ends_then_articles_return_unread()
    {
        _store.AddMutes(["GTA 6"], _clock.Now.AddDays(7), false);
        Fetch("GTA VI review", "GTA 6 ending leaked", "Halo patch notes");

        Assert.Equal(["Halo patch notes"], Titles());
        Assert.Equal(2, _store.Articles(new()).Hidden);
        Assert.Equal(1, _store.UnreadCounts()[_feed.Id]);
        Assert.Equal(1, _store.MarkAllRead(new()));

        _clock.Now = _clock.Now.AddDays(7).AddSeconds(-1);
        Assert.Single(Titles());
        _clock.Now = _clock.Now.AddSeconds(1);
        Assert.Equal(["GTA 6 ending leaked", "GTA VI review"], Titles(new(Unread: true)));
        Assert.False(_store.Mutes()[0].Active);
    }

    [Fact]
    public void Forever_stays_and_remuting_replaces()
    {
        _store.AddMutes(["GTA 6"], _clock.Now.AddDays(1), false);
        _store.AddMutes(["gta vi"], null, false);
        Assert.Single(_store.Mutes());
        _clock.Now = _clock.Now.AddYears(5);
        Assert.Equal(["Halo patch notes"], Titles());
    }

    [Fact]
    public void Muted_articles_stay_out_of_search_and_folders()
    {
        Assert.Single(Titles(new(Search: "GTA")));
        _store.AddMutes(["GTA 6"], null, false);
        Assert.Empty(Titles(new(Search: "GTA")));
        Assert.Equal(["Halo patch notes"], Titles(new(Folder: "Gaming")));
    }

    [Fact]
    public void Everything_survives_a_restart_and_a_refetch()
    {
        _store.AddMutes(["Halo"], _clock.Now.AddDays(3), true);
        _store.MarkArticle(_store.Articles(new()).Items.Single().Id, true);
        Fetch("GTA 6 ending leaked", "Halo patch notes");
        _store.SaveArticles();

        var again = new Store(_dir, _clock);
        var article = Assert.Single(again.Articles(new()).Items);
        Assert.True(article.Read);
        Assert.Equal(_clock.Now.AddDays(3), again.Mutes().Single().Mute.Until);
    }

    [Fact]
    public void Pages_do_not_skip_or_repeat()
    {
        Fetch([.. Enumerable.Range(0, 95).Select(i => $"Story {i}")]);
        var seen = new List<string>();
        string? cursor = null;
        do { var page = _store.Articles(new(), cursor); seen.AddRange(page.Items.Select(a => a.Id)); cursor = page.Next; } while (cursor is not null);
        Assert.Equal(97, seen.Count);
        Assert.Equal(97, seen.Distinct().Count());
    }

    [Fact]
    public void Same_feed_is_not_added_twice() => Assert.Null(_store.AddFeed("http://a.test/feed/", "A", null, null));
}
