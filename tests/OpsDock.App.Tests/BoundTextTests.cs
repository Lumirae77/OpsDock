using System.Text;
using OpsDock.App;
namespace OpsDock.App.Tests;
public sealed class BoundTextTests
{
    [Theory]
    [InlineData(",\"text\":\"Hello 123\"", "Hello 123")]
    [InlineData(",\"text\":\"\\u0422\\u0435\\u0441\\u0442\"", "\u0422\u0435\u0441\u0442")]
    [InlineData(",\"text\":\"line\\nnext\"", null)]
    [InlineData(",\"text\":\"\\u202eabc\"", null)]
    [InlineData(",\"text\":\"\\t\"", null)]
    [InlineData(",\"text\":\"\"", null)]
    [InlineData(",\"text\":\"ok\",\"right\":true", null)]
    [InlineData(",\"text\":\"ok\",\"wheel\":1", null)]
    public void StrictWireText(string suffix, string? expected)
    {
        var data = "{\"frame\":\"12345678-1234-1234-1234-123456789012\",\"version\":1,\"x\":10,\"y\":20" + suffix + "}";
        var parsed = BoundScreenCommandPipe.ReadRequest(Encoding.UTF8.GetBytes(data));
        if (expected is null) Assert.Null(parsed);
        else Assert.Equal(expected, parsed?.InputText);
    }
}