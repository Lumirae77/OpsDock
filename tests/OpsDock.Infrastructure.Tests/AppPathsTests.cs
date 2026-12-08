using OpsDock.Infrastructure;

namespace OpsDock.Infrastructure.Tests;

public sealed class AppPathsTests
{
    [Fact]
    public void RootDirectory_UsesExplicitDataHomeOverride()
    {
        const string variable = "OPSDOCK_DATA_HOME";
        var previous = Environment.GetEnvironmentVariable(variable);
        var expected = Path.Combine(Path.GetTempPath(), "OpsDock-Path-Test");

        try
        {
            Environment.SetEnvironmentVariable(variable, expected);

            Assert.Equal(Path.GetFullPath(expected), AppPaths.RootDirectory);
            Assert.Equal(Path.Combine(Path.GetFullPath(expected), "data", "opsdock.db"), AppPaths.DatabasePath);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }
}
