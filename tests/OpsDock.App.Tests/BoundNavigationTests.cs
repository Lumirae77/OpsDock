using System.Text;
using OpsDock.App;
namespace OpsDock.App.Tests;
public sealed class BoundNavigationTests
{
    [Theory]
    [InlineData(",\"key\":\"Tab\"", "Tab")]
    [InlineData(",\"key\":\"Escape\"", "Escape")]
    [InlineData(",\"key\":\"Left\"", "Left")]
    [InlineData(",\"key\":\"Up\"", "Up")]
    [InlineData(",\"key\":\"Right\"", "Right")]
    [InlineData(",\"key\":\"Down\"", "Down")]
    [InlineData(",\"key\":\"Enter\"", null)]
    [InlineData(",\"key\":\"Ctrl+Tab\"", null)]
    [InlineData(",\"key\":\"Alt+F4\"", null)]
    [InlineData(",\"key\":9", null)]
    [InlineData(",\"key\":null", null)]
    [InlineData(",\"key\":\"tab\"", null)]
    [InlineData(",\"key\":\"Tab\",\"key\":\"Left\"", null)]
    [InlineData(",\"key\":\"Tab\",\"wheel\":1", null)]
    [InlineData(",\"key\":\"Tab\",\"right\":true", null)]
    [InlineData(",\"key\":\"Tab\",\"text\":\"hello\"", null)]
    [InlineData(",\"key\":\"Tab\",\"text\":\"hello\",\"clipboard\":true", null)]
    [InlineData(",\"key\":\"Tab\",\"toX\":200,\"toY\":200", null)]
    public void StrictNavigation(string suffix, string? expected)
    {
        var data = "{\"frame\":\"12345678-1234-1234-1234-123456789012\",\"version\":1,\"x\":100,\"y\":100" + suffix + "}";
        var parsed = BoundScreenCommandPipe.ReadRequest(Encoding.UTF8.GetBytes(data));
        if (expected is null) Assert.Null(parsed);
        else Assert.Equal(expected, parsed?.NavigationKey);
    }
}
