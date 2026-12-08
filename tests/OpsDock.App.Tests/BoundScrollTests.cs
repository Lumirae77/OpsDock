using System.Text;
using OpsDock.App;
namespace OpsDock.App.Tests;
public sealed class BoundScrollTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData(",\"wheel\":-3", -3)]
    [InlineData(",\"wheel\":1", 1)]
    [InlineData(",\"wheel\":3", 3)]
    [InlineData(",\"wheel\":0", null)]
    [InlineData(",\"wheel\":4", null)]
    [InlineData(",\"wheel\":-4", null)]
    [InlineData(",\"wheel\":1.5", null)]
    [InlineData(",\"wheel\":\"1\"", null)]
    [InlineData(",\"wheel\":1,\"wheel\":-1", null)]
    [InlineData(",\"wheel\":1,\"key\":\"Enter\"", null)]
    public void StrictWireFormat(string suffix, int? expected)
    {
        var data = "{\"frame\":\"12345678-1234-1234-1234-123456789012\",\"version\":1,\"x\":10,\"y\":20" + suffix + "}";
        Assert.Equal(expected, BoundScreenCommandPipe.ReadRequest(Encoding.UTF8.GetBytes(data))?.Wheel);
    }
}