namespace RssFeed.Tests;

public class MuteMatcherTests
{
    private static bool Hits(string phrase, string text) => MuteMatcher.Contains(MuteMatcher.Tokenize(text), MuteMatcher.Tokenize(phrase));

    [Theory]
    [InlineData("GTA 6", "GTA 6 ending leaked")]
    [InlineData("GTA 6", "Everything in gta6 so far")]
    [InlineData("GTA 6", "Why GTA VI's map matters")]
    [InlineData("GTA 6", "The GTA-6 trailer")]
    [InlineData("gta vi", "GTA 6 is out")]
    [InlineData("GTA 5", "GTA V’s online mode")]
    [InlineData("GTA 6", "GTA 6's map")]
    [InlineData("GTA 6", "GTA™ 6 review")]
    [InlineData("GTA V", "GTA 5 still sells")]
    [InlineData("Final Fantasy 10", "Final Fantasy X remaster")]
    [InlineData("Rockstar", "Rockstar’s next game")]
    [InlineData("Assassins Creed", "Assassin's Creed news")]
    [InlineData("Pokemon", "New Pokémon revealed")]
    [InlineData("ゼルダ", "新作ゼルダの伝説")]
    public void Catches(string phrase, string text) => Assert.True(Hits(phrase, text));

    [Theory]
    [InlineData("GTA 6", "GTA 5 turns 13")]
    [InlineData("GTA 6", "GTA 60fps patch")]
    [InlineData("GTA 6", "6 games like GTA")]
    [InlineData("art", "Start of a new party")]
    [InlineData("X", "10 best games")]
    [InlineData("!!!", "Anything at all")]
    public void Leaves(string phrase, string text) => Assert.False(Hits(phrase, text));

    [Fact]
    public void Checks_summary_tags_and_link_unless_headline_only()
    {
        Article[] coy =
        [
            new() { Title = "That ending, explained", Summary = "GTA 6 spoilers inside" },
            new() { Title = "That ending, explained", Tags = ["Grand Theft Auto", "GTA VI"] },
            new() { Title = "That ending, explained", Link = "https://x.test/news/gta-6-ending-explained" },
        ];
        Assert.All(coy, a => Assert.True(MuteMatcher.Matches(new Mute { Phrase = "GTA 6" }, a)));
        Assert.All(coy, a => Assert.False(MuteMatcher.Matches(new Mute { Phrase = "GTA 6", HeadlineOnly = true }, a)));
    }
}
