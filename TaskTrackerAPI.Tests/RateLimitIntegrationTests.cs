using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TaskTrackerAPI.Services.Auth;

namespace TaskTrackerAPI.Tests;

public sealed class RateLimitIntegrationTests
{
    [Fact]
    public async Task AuthEndpoint_RejectsRequestsAfterConfiguredLimit()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Testing:SkipDatabaseSeeder"] = "true",
                    ["ConnectionStrings:TaskTrackerDatabase"] =
                        "Server=127.0.0.1,1;Database=RateLimitTests;User Id=test;Password=test;Encrypt=False;Connect Timeout=1",
                    ["JWT:SecretKey"] = "TaskTracker.RateLimit.Tests.JWT.Secret.Key.More.Than.32.Bytes",
                    ["JWT:IssuerIP"] = "TaskTracker.RateLimit.Tests",
                    ["JWT:AudienceIP"] = "TaskTracker.RateLimit.Tests.Client",
                    ["JWT:DurationInMinutes"] = "30",
                    ["DataProtection:KeysPath"] = Path.Combine(
                        Path.GetTempPath(),
                        "TaskTrackerAPI.RateLimit.Tests.DataProtection")
                });
            });
            builder.ConfigureTestServices(services =>
            {
                var retentionWorker = services.FirstOrDefault(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService) &&
                    descriptor.ImplementationType == typeof(LoginAttemptRetentionService));
                if (retentionWorker is not null)
                    services.Remove(retentionWorker);
            });
        });

        using var client = factory.CreateClient();
        for (var index = 0; index < 5; index++)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/login", new { });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var limitedResponse = await client.PostAsJsonAsync("/api/auth/login", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedResponse.StatusCode);
        var responseBody = await limitedResponse.Content.ReadAsStringAsync();
        using var payload = JsonDocument.Parse(responseBody);
        Assert.False(payload.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("TooManyRequests", payload.RootElement.GetProperty("errorType").GetString());
    }
}
