using System.Diagnostics;
using System.Net;
using System.Text;
using System.Xml;
using RssFeed;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

var builder = WebApplication.CreateBuilder(args);
var dataDir = builder.Configuration["DataDir"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");
builder.Services.AddSingleton(new Store(dataDir));
builder.Services.AddSingleton(_ =>
{
    var http = new HttpClient(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 15_000_000 };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; FeedReader/1.0)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, text/html;q=0.8, */*;q=0.5");
    return new FeedFetcher(http);
});
builder.Services.AddSingleton<Refresher>();
builder.Services.AddHostedService(s => s.GetRequiredService<Refresher>());

var app = builder.Build();

app.Use((context, next) =>
{
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src * data:; object-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    context.Response.Headers.CacheControl = "no-cache";
    return next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");
static IResult Problem(string message) => Results.BadRequest(new { error = message });
static IResult Found(bool ok) => ok ? Results.NoContent() : Results.NotFound(new { error = "That no longer exists." });

api.MapGet("/state", (Store store) =>
{
    var unread = store.UnreadCounts();
    return new
    {
        feeds = store.Feeds().OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => new { f.Id, f.Title, f.Url, f.SiteUrl, f.Folder, f.Error, f.LastFetched, unread = unread.GetValueOrDefault(f.Id) }),
        mutes = store.Mutes().OrderByDescending(m => m.Active).ThenBy(m => m.Mute.Until ?? DateTimeOffset.MaxValue)
            .Select(m => new { m.Mute.Id, m.Mute.Phrase, m.Mute.Until, m.Mute.HeadlineOnly, m.Active, m.Matches }),
    };
});

// ---- Feeds ----

api.MapPost("/feeds", async (NewFeed input, Store store, FeedFetcher fetcher, CancellationToken ct) =>
{
    try
    {
        var result = await fetcher.DiscoverAsync(input.Url ?? "", ct);
        var feed = store.AddFeed(result.Url.AbsoluteUri, result.Feed!.Title, result.Feed.SiteUrl, input.Folder);
        if (feed is null) return Problem("You already follow that feed.");
        store.Merge(feed.Id, result);
        return Results.Ok(new { feed.Id, feed.Title });
    }
    catch (FeedException e) { return Problem(e.Message); }
});
api.MapPatch("/feeds/{id}", (string id, FeedEdit edit, Store store) => Found(store.EditFeed(id, edit.Title, edit.Folder)));
api.MapDelete("/feeds/{id}", (string id, Store store) => Found(store.RemoveFeed(id)));
api.MapPost("/refresh", async (Refresher refresher, Store store, CancellationToken ct) =>
{
    await refresher.RefreshAsync(store.Feeds(), ct);
    return Results.NoContent();
});

api.MapGet("/opml", (Store store) => Results.File(Encoding.UTF8.GetBytes(Opml.Write(store.Feeds())), "text/x-opml", "subscriptions.opml"));
api.MapPost("/opml", async (OpmlImport input, Store store, Refresher refresher, CancellationToken ct) =>
{
    try
    {
        var outlines = Opml.Read(input.Xml ?? "");
        if (outlines.Count == 0) return Problem("That file has no feeds in it.");
        var added = outlines.Select(o => store.AddFeed(o.Url, o.Title, o.Site, o.Folder)).OfType<Feed>().ToList();
        await refresher.RefreshAsync(added, ct);
        return Results.Ok(new { added = added.Count, skipped = outlines.Count - added.Count });
    }
    catch (XmlException) { return Problem("That isn't an OPML file."); }
});

// ---- Articles ----

api.MapGet("/articles", (string? feed, string? folder, bool? unread, string? q, string? cursor, Store store) =>
    store.Articles(new(feed, folder, unread ?? false, q), cursor));
api.MapPatch("/articles/{id}", (string id, ArticleEdit edit, Store store) => Found(store.MarkArticle(id, edit.Read)));
api.MapPost("/articles/read", (ArticleQuery query, Store store) => new { marked = store.MarkAllRead(query) });

// ---- Mutes ----

static string[] Phrases(string? text) =>
    [.. (text ?? "").Split([',', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(p => MuteMatcher.Tokenize(p).Length > 0)];

api.MapPost("/mutes", (MuteInput input, Store store) =>
{
    var phrases = Phrases(input.Phrases);
    if (phrases.Length == 0) return Problem("Type a word or phrase to mute.");
    if (input.Until <= DateTimeOffset.UtcNow) return Problem("Pick an end date in the future.");
    store.AddMutes(phrases, input.Until, input.HeadlineOnly);
    return Results.NoContent();
});
api.MapPut("/mutes/{id}", (string id, MuteInput input, Store store) =>
    input.Until <= DateTimeOffset.UtcNow ? Problem("Pick an end date in the future.") : Found(store.EditMute(id, input.Until, input.HeadlineOnly)));
api.MapDelete("/mutes/{id}", (string id, Store store) => Found(store.RemoveMute(id)));
api.MapPost("/mutes/preview", (MuteInput input, Store store) => new { count = store.CountMatches(Phrases(input.Phrases), input.HeadlineOnly) });
api.MapGet("/mutes/{id}/hidden", (string id, Store store) => store.HiddenBy(id).Select(a => new { a.Title, a.Link, a.FeedId, a.Published }));

if (args.Contains("--open"))
    app.Lifetime.ApplicationStarted.Register(() => Process.Start(new ProcessStartInfo(app.Urls.First()) { UseShellExecute = true }));

app.Run();

record NewFeed(string? Url, string? Folder);
record FeedEdit(string? Title, string? Folder);
record OpmlImport(string? Xml);
record ArticleEdit(bool Read);
record MuteInput(string? Phrases, DateTimeOffset? Until, bool HeadlineOnly);
