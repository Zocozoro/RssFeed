using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace RssFeed;

public record FetchResult(ParsedFeed? Feed, Uri Url, string? ETag, string? LastModified);

public class FeedException(string message) : Exception(message);

public class FeedFetcher(HttpClient http)
{
    private static readonly string[] CommonPaths = ["/feed", "/rss", "/rss.xml", "/feed.xml", "/atom.xml"];

    /// <summary>Fetches a known feed. A null Feed means the server said nothing has changed.</summary>
    public async Task<FetchResult> FetchAsync(Feed feed, CancellationToken ct = default)
    {
        var page = await GetAsync(new Uri(feed.Url), feed, ct);
        if (page is null) return new(null, new Uri(feed.Url), feed.ETag, feed.LastModified);
        var parsed = FeedParser.TryParse(page.Body, page.Charset, page.Url)
                     ?? throw new FeedException("The address no longer returns a readable feed.");
        return new(parsed, page.Url, page.ETag, page.LastModified);
    }

    /// <summary>Accepts a feed address or an ordinary web page, and finds the feed either way.</summary>
    public async Task<FetchResult> DiscoverAsync(string input, CancellationToken ct = default)
    {
        input = input.Trim();
        if (!input.Contains("://")) input = "https://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new FeedException("That doesn't look like a web address.");

        var page = (await GetAsync(url, null, ct))!;
        if (FeedParser.TryParse(page.Body, page.Charset, page.Url) is { } direct)
            return new(direct, url, page.ETag, page.LastModified);

        var candidates = FeedParser.FindFeedLinks(Encoding.UTF8.GetString(page.Body), page.Url)
            .Take(3).Concat(CommonPaths.Select(p => new Uri(page.Url, p)));
        foreach (var candidate in candidates)
        {
            try
            {
                var next = (await GetAsync(candidate, null, ct))!;
                if (FeedParser.TryParse(next.Body, next.Charset, next.Url) is { } found)
                    return new(found, candidate, next.ETag, next.LastModified);
            }
            catch (FeedException) { }
        }
        throw new FeedException("Couldn't find a feed at that address. Try pasting the feed's own link.");
    }

    private record Page(byte[] Body, string? Charset, Uri Url, string? ETag, string? LastModified);

    private async Task<Page?> GetAsync(Uri url, Feed? known, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (known?.ETag is { } tag && EntityTagHeaderValue.TryParse(tag, out var etag)) request.Headers.IfNoneMatch.Add(etag);
        if (known?.LastModified is { } modified) request.Headers.TryAddWithoutValidation("If-Modified-Since", modified);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotModified && known is not null) return null;
            if (!response.IsSuccessStatusCode)
                throw new FeedException($"The site answered with an error ({(int)response.StatusCode} {response.ReasonPhrase}).".Replace(" )", ")"));
            return new(await response.Content.ReadAsByteArrayAsync(ct), response.Content.Headers.ContentType?.CharSet,
                response.RequestMessage?.RequestUri ?? url, response.Headers.ETag?.ToString(),
                response.Content.Headers.TryGetValues("Last-Modified", out var v) ? v.First() : null);
        }
        catch (HttpRequestException) { throw new FeedException("Couldn't reach the site."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new FeedException("The site took too long to answer."); }
    }
}
