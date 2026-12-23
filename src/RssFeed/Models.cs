using System.Text.Json.Serialization;

namespace RssFeed;

public class Feed
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Url { get; set; } = "";
    public string? SiteUrl { get; set; }
    public string Title { get; set; } = "";
    public string Folder { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public DateTimeOffset? LastFetched { get; set; }
    public string? Error { get; set; }
}

public class Article
{
    public string Id { get; set; } = "";
    public string FeedId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Link { get; set; }
    public string Summary { get; set; } = "";
    public string? Image { get; set; }
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset Published { get; set; }
    public bool Read { get; set; }

    // Tokenised once per article, because every query checks every mute.
    private string[]? _title;
    private string[][]? _rest;

    [JsonIgnore] public string[] TitleTokens => _title ??= MuteMatcher.Tokenize(Title);

    [JsonIgnore]
    public string[][] OtherTokens => _rest ??=
        [MuteMatcher.Tokenize(Summary), MuteMatcher.Tokenize(MuteMatcher.Slug(Link)), .. Tags.Select(MuteMatcher.Tokenize)];
}

public class Mute
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Phrase { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    /// <summary>Null means the mute never ends.</summary>
    public DateTimeOffset? Until { get; set; }
    public bool HeadlineOnly { get; set; }

    private string[]? _tokens;
    [JsonIgnore] public string[] Tokens => _tokens ??= MuteMatcher.Tokenize(Phrase);

    public bool IsActive(DateTimeOffset now) => Until is null || Until > now;
}
