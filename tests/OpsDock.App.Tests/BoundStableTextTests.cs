using OpsDock.App;
using Request = OpsDock.App.BoundScreenCommandPipe.ClickRequest;
namespace OpsDock.App.Tests;
public sealed class BoundStableTextTests
{
    [Theory]
    [InlineData("hello", false, false, 0, true)]
    [InlineData("hello", true, false, 0, false)]
    [InlineData("hello", false, true, 0, false)]
    [InlineData("hello", false, false, 1, false)]
    [InlineData(null, false, false, 0, false)]
    [InlineData("hello\n", false, false, 0, false)]
    public void StableOfferAcceptsOnlyPlainDirectInput(string? text, bool copy, bool right, int wheel, bool allowed)
    {
        var request = new Request(Guid.NewGuid(), 42, 500, 300, wheel, right, text, copy);
        Assert.Equal(allowed, BoundTextField.AllowsStableRequest(request));
    }
}