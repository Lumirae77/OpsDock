using System.IO;
using System.Text;
using OpsDock.App;

namespace OpsDock.App.Tests;

public sealed class BoundClipboardTests
{
    [Theory]
    [InlineData(",\"clipboard\":true,\"text\":\"First\\nSecond\"", true)]
    [InlineData(",\"clipboard\":true", false)]
    [InlineData(",\"clipboard\":false,\"text\":\"First\"", false)]
    [InlineData(",\"clipboard\":true,\"text\":\"First\",\"right\":true", false)]
    [InlineData(",\"clipboard\":true,\"text\":\"First\",\"wheel\":1", false)]
    [InlineData(",\"clipboard\":true,\"text\":\"First\\u0000\"", false)]
    public void ClipboardIsExplicitAndCanCarryLines(string suffix, bool expected)
    {
        var data = "{\"frame\":\"12345678-1234-1234-1234-123456789012\",\"version\":1,\"x\":10,\"y\":20" + suffix + "}";
        Assert.Equal(expected, BoundScreenCommandPipe.ReadRequest(Encoding.UTF8.GetBytes(data))?.ToClipboard == true);
    }

    [Fact]
    public void DataObjectIsPlainTextWithPrivacyMarker()
    {
        var payload = BoundClipboard.MakePayload("First\nSecond");
        Assert.Equal("First\nSecond", payload.GetData(System.Windows.DataFormats.UnicodeText, false));
        Assert.IsType<MemoryStream>(payload.GetData(BoundClipboard.NoHistoryOrCloud, false));
    }
}