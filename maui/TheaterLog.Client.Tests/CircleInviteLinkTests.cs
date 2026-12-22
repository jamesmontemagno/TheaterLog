namespace TheaterLog.Client.Tests;

public sealed class CircleInviteLinkTests
{
    [Fact]
    public void InviteLinksRoundTrip()
    {
        var link = CircleInviteLink.Create("ABCDEFGH");
        Assert.Equal("https://theaterlog.app/join/#code=ABCDEFGH", link);
        Assert.True(CircleInviteLink.TryParse(link, out var code));
        Assert.Equal("ABCDEFGH", code);
    }

    [Theory]
    [InlineData("https://example.com/join/#code=ABCDEFGH")]
    [InlineData("https://theaterlog.app/join/#code=ABCDEFGH&other=x")]
    [InlineData("https://theaterlog.app/join/?code=ABCDEFGH")]
    [InlineData("https://theaterlog.app/join/#code=ABCDEFG")]
    [InlineData("https://theaterlog.app/join/#code=ABCDEFG0")]
    public void RejectsInvalidLinks(string link) => Assert.False(CircleInviteLink.TryParse(link, out _));
}
