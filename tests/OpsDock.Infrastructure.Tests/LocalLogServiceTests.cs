using OpsDock.Infrastructure.Logging;

namespace OpsDock.Infrastructure.Tests;

public sealed class LocalLogServiceTests
{
    [Fact]
    public async Task WriteAsync_RedactsSensitiveFieldsAndBearerValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"OpsDock.Log.Tests-{Guid.NewGuid():N}");
        try
        {
            var service = new LocalLogService(directory);
            await service.WriteAsync(LocalLogLevel.Information, "agent.status.checked", new Dictionary<string, object?>
            {
                ["status"] = "Running",
                ["token"] = "super-secret-token",
                ["commandLine"] = "node.exe --token=super-secret-token",
                ["details"] = "Authorization: Bearer abc123"
            });

            var log = await File.ReadAllTextAsync(service.GetLogPath(DateTimeOffset.UtcNow));
            Assert.Contains("Running", log);
            Assert.Contains("[REDACTED]", log);
            Assert.DoesNotContain("super-secret-token", log);
            Assert.DoesNotContain("abc123", log);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}