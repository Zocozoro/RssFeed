namespace RssFeed;

/// <summary>Keeps feeds up to date in the background for as long as the app is running.</summary>
public class Refresher(Store store, FeedFetcher fetcher, IConfiguration config, ILogger<Refresher> log) : BackgroundService
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public async Task RefreshAsync(IEnumerable<Feed> feeds, CancellationToken ct = default)
    {
        await _oneAtATime.WaitAsync(ct);
        try
        {
            await Parallel.ForEachAsync(feeds, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (feed, token) =>
            {
                try { store.Merge(feed.Id, await fetcher.FetchAsync(feed, token)); }
                catch (FeedException e) { store.SetError(feed.Id, e.Message); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogError(e, "Refreshing {Url} failed", feed.Url);
                    store.SetError(feed.Id, "Something went wrong reading this feed.");
                }
            });
        }
        finally { _oneAtATime.Release(); }
    }

    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(RefreshLoop(ct), SaveLoop(ct));

    private async Task RefreshLoop(CancellationToken ct)
    {
        var every = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("RefreshMinutes", 15)));
        while (!ct.IsCancellationRequested)
        {
            await RefreshAsync(store.Feeds(), ct);
            await Task.Delay(every, ct);
        }
    }

    private async Task SaveLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            try { store.SaveArticles(); }
            catch (IOException e) { log.LogWarning(e, "Couldn't save articles; will try again"); }
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        store.SaveArticles();
    }
}
