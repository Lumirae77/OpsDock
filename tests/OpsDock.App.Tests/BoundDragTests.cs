using System.Text;
using OpsDock.App;
namespace OpsDock.App.Tests;
public sealed class BoundDragTests
{
    [Theory]
    [InlineData(",\"toX\":1050,\"toY\":250", true)]
    [InlineData(",\"toX\":100,\"toY\":100", false)]
    [InlineData(",\"toX\":103,\"toY\":100", false)]
    [InlineData(",\"toX\":1110,\"toY\":100", false)]
    [InlineData(",\"toX\":-1,\"toY\":100", false)]
    [InlineData(",\"toX\":200", false)]
    [InlineData(",\"toY\":200", false)]
    [InlineData(",\"toX\":200,\"toY\":200,\"right\":true", false)]
    [InlineData(",\"toX\":200,\"toY\":200,\"wheel\":1", false)]
    [InlineData(",\"toX\":200,\"toY\":200,\"text\":\"hello\"", false)]
    [InlineData(",\"toX\":200,\"toY\":200,\"toY\":500", false)]
    public void StrictWireDrag(string suffix, bool expected)
    {
        var data = "{\"frame\":\"12345678-1234-1234-1234-123456789012\",\"version\":1,\"x\":100,\"y\":100" + suffix + "}";
        var parsed = BoundScreenCommandPipe.ReadRequest(Encoding.UTF8.GetBytes(data));
        if (expected) Assert.True(parsed?.IsDrag == true);
        else Assert.Null(parsed);
    }
}