using Doctor;
using Xunit;

public class ReleaseTests
{
    [Fact]
    public void OnlyStableNewerReleasesAreOffered()
    {
        Assert.Equal(new Version(1,1,1), ReleaseCheck.Installed);
        Assert.False(ReleaseCheck.Parse("""{"tag_name":"v1.1.1","draft":false,"prerelease":false}""").Available);
        Assert.False(ReleaseCheck.Parse("""{"tag_name":"v1.1.0","draft":false,"prerelease":false}""").Available);
        Assert.True(ReleaseCheck.Parse("""{"tag_name":"v1.1.2","draft":false,"prerelease":false}""").Available);
        Assert.False(ReleaseCheck.Parse("""{"tag_name":"v1.0.0","draft":false,"prerelease":false}""").Available);
        Assert.False(ReleaseCheck.Parse("""{"tag_name":"v0.9.0","draft":false,"prerelease":false}""").Available);
        var next = ReleaseCheck.Parse("""{"tag_name":"v1.10.1","draft":false,"prerelease":false,"html_url":"file:///local"}""");
        Assert.True(next.Available);
        Assert.Equal("https://github.com/lfabe/DXFDoctor/releases/tag/v1.10.1", next.Page);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"tag_name":"v1.1.2","draft":true,"prerelease":false}""")]
    [InlineData("""{"tag_name":"v1.1.2","draft":false,"prerelease":true}""")]
    [InlineData("""{"tag_name":"v1.1.2-rc1","draft":false,"prerelease":false}""")]
    [InlineData("""{"tag_name":"v1.1.2/..","draft":false,"prerelease":false}""")]
    public void InvalidTagsAndPreviewsAreRejected(string input) =>
        Assert.Throws<InvalidDataException>(() => ReleaseCheck.Parse(input));
}
