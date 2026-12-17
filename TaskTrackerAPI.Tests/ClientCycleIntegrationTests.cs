using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.IdentityModel.Tokens.Jwt;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;
using System.Collections.Concurrent;
using TaskTrackerAPI.Models;
using TaskTrackerAPI.Services.Auth;
using TaskTrackerAPI.Tests.Services;

namespace TaskTrackerAPI.Tests;

/// <summary>
/// Runs a customer-style API journey against the real application and an isolated
/// SQL Server database. Requires TASKTRACKER_SQL_TEST_CONNECTION_STRING with
/// CREATE/DROP DATABASE permissions. The configured catalog is never used.
/// </summary>
public sealed class ClientCycleIntegrationTests : IAsyncLifetime
{
    private const string AdminEmail = "cycle-admin@example.test";
    private const string AdminPassword = "CycleTest-Admin-Password-2048";
    private const string UserPassword = "CycleTest-User-Password-2048";
    private const string TestJwtSecret = "TaskTracker.ClientCycle.Tests.JWT.Secret.Key.At.Least.32.Bytes";
    private readonly string _databaseName = $"TaskTrackerClientCycle_{Guid.NewGuid():N}";
    private string _masterConnectionString = string.Empty;
    private string _databaseConnectionString = string.Empty;
    private bool _databaseCreated;
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private readonly ConcurrentQueue<string> _authenticationFailures = new();
    private readonly CapturingEmailSender _emailSender = new();

    public async Task InitializeAsync()
    {
        var configuredConnectionString = Environment.GetEnvironmentVariable(
            "TASKTRACKER_SQL_TEST_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configuredConnectionString))
            throw new InvalidOperationException(
                "Set TASKTRACKER_SQL_TEST_CONNECTION_STRING to run the isolated client-cycle test.");

        var connectionBuilder = new SqlConnectionStringBuilder(configuredConnectionString);
        connectionBuilder.InitialCatalog = "master";
        _masterConnectionString = connectionBuilder.ConnectionString;
        connectionBuilder.InitialCatalog = _databaseName;
        _databaseConnectionString = connectionBuilder.ConnectionString;

        await using (var connection = new SqlConnection(_masterConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{_databaseName}]";
            await command.ExecuteNonQueryAsync();
            _databaseCreated = true;
        }

        await using (var db = CreateDbContext())
            await db.Database.MigrateAsync();

        var dataProtectionPath = Path.Combine(
            Path.GetTempPath(),
            $"TaskTrackerAPI.ClientCycle.{Guid.NewGuid():N}");

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:TaskTrackerDatabase"] = _databaseConnectionString,
                    ["AdminBootstrap:Name"] = "Cycle Test Admin",
                    ["AdminBootstrap:Email"] = AdminEmail,
                    ["AdminBootstrap:Password"] = AdminPassword,
                    ["JWT:SecretKey"] = TestJwtSecret,
                    ["JWT:IssuerIP"] = "TaskTracker.ClientCycle.Tests",
                    ["JWT:AudienceIP"] = "TaskTracker.ClientCycle.Tests.Client",
                    ["JWT:DurationInMinutes"] = "30",
                    ["DataProtection:KeysPath"] = dataProtectionPath
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(_emailSender);
                // The end-to-end journey exercises the real services and SQL.
                // Disable only the background retention worker and the HTTP
                // limiter so the ordered auth calls don't obscure business flow.
                var retentionWorker = services.FirstOrDefault(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService) &&
                    descriptor.ImplementationType == typeof(LoginAttemptRetentionService));
                if (retentionWorker is not null)
                    services.Remove(retentionWorker);

                services.RemoveAll<IConfigureOptions<RateLimiterOptions>>();
                services.Configure<RateLimiterOptions>(options =>
                    options.AddPolicy("AuthPolicy", context =>
                        RateLimitPartition.GetNoLimiter(
                            context.Connection.RemoteIpAddress?.ToString() ?? "client-cycle")));

                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.TokenValidationParameters.IssuerSigningKey =
                        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtSecret));
                    options.TokenValidationParameters.ValidIssuer =
                        "TaskTracker.ClientCycle.Tests";
                    options.TokenValidationParameters.ValidAudience =
                        "TaskTracker.ClientCycle.Tests.Client";
                    options.TokenValidationParameters.ValidateIssuerSigningKey = true;
                    options.TokenValidationParameters.ValidateIssuer = true;
                    options.TokenValidationParameters.ValidateAudience = true;

                    var previousHandler = options.Events.OnAuthenticationFailed;
                    options.Events.OnAuthenticationFailed = async context =>
                    {
                        _authenticationFailures.Enqueue(
                            $"{context.Exception.GetType().Name}: {context.Exception.Message}");
                        if (previousHandler is not null)
                            await previousHandler(context);
                    };
                });
            });
        });

        _client = _factory.CreateClient();

        var effectiveConfiguration = _factory.Services.GetRequiredService<IConfiguration>();
        Assert.True(string.Equals(
            TestJwtSecret,
            effectiveConfiguration["JWT:SecretKey"],
            StringComparison.Ordinal),
            "The test JWT configuration override was not applied to the API host.");
        var bearerOptions = _factory.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.True(bearerOptions.TokenValidationParameters.IssuerSigningKey is SymmetricSecurityKey actualKey &&
            CryptographicOperations.FixedTimeEquals(
                actualKey.Key,
                Encoding.UTF8.GetBytes(TestJwtSecret)),
            "JWT bearer validation is using a different signing key than the test host configuration.");
    }

    [SqlServerFact]
    public async Task ClientCanCompleteAuthProjectTaskCommentAndAdminCycles()
    {
        var client = _client!;

        // Baseline: anonymous clients are challenged; the bootstrap admin can log in.
        await ExpectAsync(HttpMethod.Get, "/api/projects", HttpStatusCode.Unauthorized);
        var adminToken = await LoginAsync(AdminEmail, AdminPassword);

        // Register three normal users and verify duplicate email handling.
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/register", new
        {
            name = "Project Owner",
            email = "owner-cycle@example.test",
            password = UserPassword
        }, HttpStatusCode.OK);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/register", new
        {
            name = "Assigned User",
            email = "assignee-cycle@example.test",
            password = UserPassword
        }, HttpStatusCode.OK);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/register", new
        {
            name = "Unrelated User",
            email = "outsider-cycle@example.test",
            password = UserPassword
        }, HttpStatusCode.OK);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/register", new
        {
            name = "Duplicate User",
            email = "owner-cycle@example.test",
            password = UserPassword
        }, HttpStatusCode.Conflict);

        var ownerId = await GetUserIdAsync("owner-cycle@example.test");
        var assigneeId = await GetUserIdAsync("assignee-cycle@example.test");
        var outsiderId = await GetUserIdAsync("outsider-cycle@example.test");
        var ownerToken = await LoginAsync("owner-cycle@example.test", UserPassword);
        var assigneeToken = await LoginAsync("assignee-cycle@example.test", UserPassword);
        var outsiderToken = await LoginAsync("outsider-cycle@example.test", UserPassword);

        // User endpoints: self access is allowed, cross-user access is forbidden.
        await ExpectAsync(HttpMethod.Get, $"/api/users/{ownerId}", HttpStatusCode.OK, ownerToken);
        await ExpectAsync(HttpMethod.Get, $"/api/users/{ownerId}", HttpStatusCode.Forbidden, assigneeToken);
        await ExpectAsync(HttpMethod.Get, "/api/users", HttpStatusCode.Forbidden, ownerToken);
        await ExpectAsync(HttpMethod.Get, "/api/users", HttpStatusCode.OK, adminToken);

        // Registration creates an unassigned normal user. Only the SuperAdmin can create
        // projects and choose their initial owner; unrelated users cannot see the project.
        await ExpectAsync(HttpMethod.Get, "/api/projects", HttpStatusCode.OK, ownerToken);
        await ExpectJsonAsync(HttpMethod.Post, "/api/projects", new
        {
            name = "Unauthorized Project",
            ownerId
        }, HttpStatusCode.Forbidden, ownerToken);
        var project = await ExpectJsonAsync(HttpMethod.Post, "/api/projects", new
        {
            name = "Client Cycle Project",
            ownerId
        }, HttpStatusCode.Created, adminToken);
        var projectId = GetInt(project, "data", "id");
        await ExpectAsync(HttpMethod.Get, $"/api/projects/{projectId}", HttpStatusCode.NotFound, outsiderToken);
        await ExpectAsync(HttpMethod.Get, $"/api/projects/{projectId}", HttpStatusCode.OK, ownerToken);
        await ExpectJsonAsync(HttpMethod.Put, $"/api/projects/{projectId}", new
        {
            name = "Unauthorized Change",
            ownerId
        }, HttpStatusCode.Forbidden, outsiderToken);

        // Only the SuperAdmin may add users or assign their initial project role.
        var availableRoles = await ExpectJsonAsync(HttpMethod.Get,
            $"/api/projects/{projectId}/available-roles", new { }, HttpStatusCode.OK, adminToken);
        var memberRoleId = availableRoles.RootElement.GetProperty("data").EnumerateArray()
            .Single(role => role.GetProperty("name").GetString() == "Member")
            .GetProperty("id").GetInt32();
        await ExpectJsonAsync(HttpMethod.Post, $"/api/projects/{projectId}/members",
            new { userId = assigneeId, roleId = memberRoleId }, HttpStatusCode.Forbidden, ownerToken);
        await ExpectJsonAsync(HttpMethod.Post, $"/api/projects/{projectId}/members",
            new { userId = assigneeId, roleId = memberRoleId }, HttpStatusCode.OK, adminToken);
        await ExpectAsync(HttpMethod.Get, $"/api/projects/{projectId}", HttpStatusCode.OK, assigneeToken);

        // SuperAdmin creates and assigns a custom role with only the selected permissions.
        await ExpectAsync(HttpMethod.Get, "/api/access-roles", HttpStatusCode.Forbidden, ownerToken);
        await ExpectAsync(HttpMethod.Get, "/api/access-roles", HttpStatusCode.OK, adminToken);
        var customRole = await ExpectJsonAsync(HttpMethod.Post, "/api/access-roles", new
        {
            name = "Cycle Reviewer",
            permissionKeys = new[]
            {
                "Projects.Read", "Tasks.Read", "Comments.Read", "Comments.Create",
                "Comments.UpdateOwn", "Comments.DeleteOwn", "Members.Read", "Reports.Read"
            },
            assignableByProjectOwner = true
        }, HttpStatusCode.OK, adminToken);
        var customRoleId = GetInt(customRole, "data", "id");
        await ExpectAsync(HttpMethod.Get, $"/api/projects/{projectId}/available-roles",
            HttpStatusCode.Forbidden, ownerToken);
        await ExpectAsync(HttpMethod.Get, $"/api/projects/{projectId}/available-roles",
            HttpStatusCode.OK, adminToken);
        await ExpectJsonAsync(HttpMethod.Put,
            $"/api/projects/{projectId}/members/{assigneeId}/role",
            new { roleId = customRoleId }, HttpStatusCode.Forbidden, ownerToken);
        await ExpectJsonAsync(HttpMethod.Put,
            $"/api/projects/{projectId}/members/{assigneeId}/role",
            new { roleId = customRoleId }, HttpStatusCode.OK, adminToken);
        await ExpectAsync(HttpMethod.Get, $"/api/audit/projects/{projectId}", HttpStatusCode.OK, ownerToken);
        await ExpectAsync(HttpMethod.Get, $"/api/audit/projects/{projectId}", HttpStatusCode.Forbidden, assigneeToken);
        await ExpectAsync(HttpMethod.Get, "/api/audit", HttpStatusCode.Forbidden, ownerToken);
        await ExpectAsync(HttpMethod.Get, "/api/audit", HttpStatusCode.OK, adminToken);
        await ExpectAsync(HttpMethod.Get, $"/api/projects/{projectId}", HttpStatusCode.NotFound, outsiderToken);
        await ExpectJsonAsync(HttpMethod.Put, $"/api/projects/{projectId}", new
        {
            name = "Unauthorized Change",
            ownerId
        }, HttpStatusCode.Forbidden, outsiderToken);

        // Owner creates a task assigned to the second user.
        var task = await ExpectJsonAsync(HttpMethod.Post, "/api/tasks", new
        {
            title = "Cycle Task",
            description = "Created in the client journey test",
            dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            status = 1,
            projectId,
            assignedUserId = assigneeId
        }, HttpStatusCode.Created, ownerToken);
        var taskId = GetInt(task, "data", "id");
        await ExpectAsync(HttpMethod.Get, $"/api/reports/projects/{projectId}", HttpStatusCode.OK, ownerToken);
        await ExpectAsync(HttpMethod.Get, $"/api/reports/projects/{projectId}", HttpStatusCode.OK, assigneeToken);
        await ExpectAsync(HttpMethod.Get, $"/api/reports/projects/{projectId}", HttpStatusCode.Forbidden, outsiderToken);
        await ExpectAsync(HttpMethod.Get, $"/api/tasks/{taskId}", HttpStatusCode.OK, assigneeToken);
        await ExpectAsync(HttpMethod.Get, $"/api/tasks/{taskId}", HttpStatusCode.Forbidden, outsiderToken);
        await ExpectAsync(HttpMethod.Get, $"/api/tasks/user/{ownerId}", HttpStatusCode.Forbidden, assigneeToken);

        // Only the project owner controls status. The assigned member is forbidden;
        // the owner can advance normally but cannot move a completed task backward.
        await ExpectJsonAsync(HttpMethod.Patch, $"/api/tasks/{taskId}/status", new { status = 2 },
            HttpStatusCode.Forbidden, assigneeToken);
        await ExpectJsonAsync(HttpMethod.Patch, $"/api/tasks/{taskId}/status", new { status = 2 },
            HttpStatusCode.OK, ownerToken);
        await ExpectJsonAsync(HttpMethod.Patch, $"/api/tasks/{taskId}/status", new { status = 3 },
            HttpStatusCode.OK, ownerToken);
        await ExpectJsonAsync(HttpMethod.Patch, $"/api/tasks/{taskId}/status", new { status = 2 },
            HttpStatusCode.BadRequest, ownerToken);
        await ExpectJsonAsync(HttpMethod.Patch, $"/api/tasks/{taskId}/status", new { status = 99 },
            HttpStatusCode.BadRequest, ownerToken);

        // Project owner can cancel and reopen an open task; reopening returns it to ToDo.
        var cancellationTask = await ExpectJsonAsync(HttpMethod.Post, "/api/tasks", new
        {
            title = "Cycle Cancellation Task",
            description = "Exercises cancel and reopen",
            dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            status = 1,
            projectId,
            assignedUserId = assigneeId
        }, HttpStatusCode.Created, ownerToken);
        var cancellationTaskId = GetInt(cancellationTask, "data", "id");
        await ExpectAsync(HttpMethod.Post, $"/api/tasks/{cancellationTaskId}/cancel",
            HttpStatusCode.Forbidden, assigneeToken);
        await ExpectAsync(HttpMethod.Post, $"/api/tasks/{cancellationTaskId}/cancel",
            HttpStatusCode.OK, ownerToken);
        await ExpectAsync(HttpMethod.Post, $"/api/tasks/{cancellationTaskId}/reopen",
            HttpStatusCode.Forbidden, assigneeToken);
        await ExpectAsync(HttpMethod.Post, $"/api/tasks/{cancellationTaskId}/reopen",
            HttpStatusCode.OK, ownerToken);
        var reopenedReport = await ExpectJsonAsync(HttpMethod.Get,
            $"/api/reports/projects/{projectId}", new { }, HttpStatusCode.OK, ownerToken);
        Assert.Equal(1, reopenedReport.RootElement.GetProperty("data").GetProperty("toDo").GetInt32());
        Assert.Equal(1, reopenedReport.RootElement.GetProperty("data").GetProperty("done").GetInt32());
        await ExpectAsync(HttpMethod.Delete, $"/api/tasks/{cancellationTaskId}",
            HttpStatusCode.OK, ownerToken);
        // Assigned user writes a comment. The author can edit it; project owner cannot.
        var comment = await ExpectJsonAsync(HttpMethod.Post, "/api/comments", new
        {
            taskId,
            content = "Client cycle comment"
        }, HttpStatusCode.Created, assigneeToken);
        var commentId = GetInt(comment, "data", "id");
        await ExpectJsonAsync(HttpMethod.Put, $"/api/comments/{commentId}", new
        {
            content = "Updated by the author"
        }, HttpStatusCode.OK, assigneeToken);
        await ExpectJsonAsync(HttpMethod.Put, $"/api/comments/{commentId}", new
        {
            content = "Updated by the project owner"
        }, HttpStatusCode.Forbidden, ownerToken);
        await ExpectAsync(HttpMethod.Get, $"/api/comments/{commentId}", HttpStatusCode.Forbidden, outsiderToken);

        // Comments protect their task from deletion. Projects with work are archived,
        // then restored, so their history and task relationships remain intact.
        await ExpectAsync(HttpMethod.Delete, $"/api/tasks/{taskId}", HttpStatusCode.Conflict, ownerToken);
        await ExpectAsync(HttpMethod.Post, $"/api/projects/{projectId}/archive", HttpStatusCode.OK, ownerToken);
        await ExpectJsonAsync(HttpMethod.Post, $"/api/projects/{projectId}/restore", new { },
            HttpStatusCode.OK, ownerToken);
        await ExpectAsync(HttpMethod.Delete, $"/api/comments/{commentId}", HttpStatusCode.OK, assigneeToken);
        await ExpectAsync(HttpMethod.Delete, $"/api/tasks/{taskId}", HttpStatusCode.OK, ownerToken);

        // Admin-only projections and statistics are protected; invalid pagination is validated.
        await ExpectAsync(HttpMethod.Get, "/api/tasks/stats", HttpStatusCode.Forbidden, ownerToken);
        await ExpectAsync(HttpMethod.Get, "/api/tasks/stats", HttpStatusCode.OK, adminToken);
        await ExpectAsync(HttpMethod.Get, "/api/projects?pageNumber=0&pageSize=20",
            HttpStatusCode.BadRequest, ownerToken);
        await ExpectAsync(HttpMethod.Get, "/api/endpoint-that-does-not-exist", HttpStatusCode.NotFound);


        // Full 2FA client flow: setup, enable, login challenge, TOTP, one-use recovery, disable.
        var setup = await ExpectJsonAsync(HttpMethod.Post, "/api/auth/two-factor/setup",
            new { password = UserPassword }, HttpStatusCode.OK, assigneeToken);
        var sharedKey = setup.RootElement.GetProperty("data").GetProperty("sharedKey").GetString()!;
        var setupStep = CurrentTimeStep();
        var enableCode = CreateTotp(sharedKey, setupStep);
        var enable = await ExpectJsonAsync(HttpMethod.Post, "/api/auth/two-factor/enable",
            new { code = enableCode }, HttpStatusCode.OK, assigneeToken);
        var recoveryCodes = enable.RootElement.GetProperty("data")
            .EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal(10, recoveryCodes.Length);

        var challenge = await ExpectJsonAsync(HttpMethod.Post, "/api/auth/login", new
        {
            email = "assignee-cycle@example.test",
            password = UserPassword
        }, HttpStatusCode.Unauthorized);
        Assert.True(challenge.RootElement.GetProperty("requiresTwoFactor").GetBoolean());

        var loginStep = setupStep + 1;
        while (CreateTotp(sharedKey, loginStep) == enableCode)
            loginStep++;
        while (CurrentTimeStep() < loginStep)
            await Task.Delay(250);
        var secondFactorToken = await LoginAsync(
            "assignee-cycle@example.test",
            UserPassword,
            CreateTotp(sharedKey, loginStep));
        Assert.False(string.IsNullOrWhiteSpace(secondFactorToken));

        await LoginAsync("assignee-cycle@example.test", UserPassword, recoveryCodes[0]);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/login", new
        {
            email = "assignee-cycle@example.test",
            password = UserPassword,
            twoFactorCode = recoveryCodes[0]
        }, HttpStatusCode.Unauthorized);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/two-factor/disable",
            new { code = recoveryCodes[1] }, HttpStatusCode.OK, assigneeToken);

        // Documented endpoints are reachable in Development and browser CORS is configured.
        using var swagger = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/projects");
        preflight.Headers.Add("Origin", "http://localhost:4200");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        using var preflightResponse = await client.SendAsync(preflight);
        Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
        Assert.Equal("http://localhost:4200",
            preflightResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());

        // Password reset sends an opaque one-time token; unknown addresses keep the same response.
        const string resetEmail = "owner-cycle@example.test";
        var sendsBeforeUnknownAddress = _emailSender.SendCount;
        var unknownForgot = await ExpectJsonAsync(HttpMethod.Post, "/api/auth/forgot-password",
            new { email = "unknown-cycle@example.test" }, HttpStatusCode.OK);
        Assert.Equal(sendsBeforeUnknownAddress, _emailSender.SendCount);
        var forgot = await ExpectJsonAsync(HttpMethod.Post, "/api/auth/forgot-password",
            new { email = resetEmail }, HttpStatusCode.OK);
        Assert.Equal(forgot.RootElement.GetProperty("data").GetString(),
            unknownForgot.RootElement.GetProperty("data").GetString());
        Assert.Equal(sendsBeforeUnknownAddress + 1, _emailSender.SendCount);
        var resetToken = _emailSender.LastBody!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[2];
        const string newOwnerPassword = "CycleTest-New-Password-2048";
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/reset-password",
            new { token = resetToken, newPassword = newOwnerPassword }, HttpStatusCode.OK);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/reset-password",
            new { token = resetToken, newPassword = UserPassword }, HttpStatusCode.BadRequest);
        await LoginAsync(resetEmail, newOwnerPassword);
        await ExpectJsonAsync(HttpMethod.Post, "/api/auth/login",
            new { email = resetEmail, password = UserPassword }, HttpStatusCode.Unauthorized);
    }

    private async Task<string> LoginAsync(string email, string password, string? code = null)
    {
        var response = await ExpectJsonAsync(HttpMethod.Post, "/api/auth/login", new
        {
            email,
            password,
            twoFactorCode = code
        }, HttpStatusCode.OK);
        var token = response.RootElement.GetProperty("data").GetString()!;
        var decodedToken = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.Equal("TaskTracker.ClientCycle.Tests", decodedToken.Issuer);
        Assert.Contains("TaskTracker.ClientCycle.Tests.Client", decodedToken.Audiences);
        new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "TaskTracker.ClientCycle.Tests",
            ValidateAudience = true,
            ValidAudience = "TaskTracker.ClientCycle.Tests.Client",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtSecret)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        }, out _);
        return token;
    }

    private async Task<JsonDocument> ExpectJsonAsync(
        HttpMethod method,
        string path,
        object body,
        HttpStatusCode expectedStatus,
        string? bearerToken = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body)
        };
        if (bearerToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

        using var response = await _client!.SendAsync(request);
        var responseBody = await response.Content.ReadAsStringAsync();
        var authenticationFailure = _authenticationFailures.TryPeek(out var failure)
            ? $" Authentication failure: {failure}"
            : string.Empty;
        Assert.True(response.StatusCode == expectedStatus,
            $"{method} {path} returned {(int)response.StatusCode}; expected {(int)expectedStatus}. Body: {responseBody}.{authenticationFailure}");
        return JsonDocument.Parse(responseBody);
    }

    private async Task ExpectAsync(
        HttpMethod method,
        string path,
        HttpStatusCode expectedStatus,
        string? bearerToken = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (bearerToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

        using var response = await _client!.SendAsync(request);
        var responseBody = await response.Content.ReadAsStringAsync();
        var authenticationFailure = _authenticationFailures.TryPeek(out var failure)
            ? $" Authentication failure: {failure}"
            : string.Empty;
        Assert.True(response.StatusCode == expectedStatus,
            $"{method} {path} returned {(int)response.StatusCode}; expected {(int)expectedStatus}. Body: {responseBody}.{authenticationFailure}");
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            using var json = JsonDocument.Parse(responseBody);
            Assert.True(json.RootElement.TryGetProperty("success", out _),
                $"{method} {path} did not use the standard API response envelope.");
        }
    }

    private TaskTrackerContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<TaskTrackerContext>()
            .UseSqlServer(_databaseConnectionString)
            .Options;
        return new TaskTrackerContext(options);
    }

    private async Task<int> GetUserIdAsync(string email)
    {
        await using var db = CreateDbContext();
        return await db.Users.Where(user => user.Email == email)
            .Select(user => user.Id).SingleAsync();
    }

    private static int GetInt(JsonDocument document, string parent, string property) =>
        document.RootElement.GetProperty(parent).GetProperty(property).GetInt32();

    private static long CurrentTimeStep() =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;

    private static string CreateTotp(string secret, long step)
    {
        var key = DecodeBase32(secret);
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var digest = HMACSHA1.HashData(key, counter);
        var offset = digest[^1] & 0x0f;
        var binary = ((digest[offset] & 0x7f) << 24)
            | ((digest[offset + 1] & 0xff) << 16)
            | ((digest[offset + 2] & 0xff) << 8)
            | (digest[offset + 3] & 0xff);
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static byte[] DecodeBase32(string secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var result = new List<byte>();
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var character in secret)
        {
            var value = alphabet.IndexOf(character);
            if (value < 0)
                throw new ArgumentException("Invalid Base32 test secret.", nameof(secret));
            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                result.Add((byte)((buffer >> (bitsLeft - 8)) & 0xff));
                bitsLeft -= 8;
            }
        }
        return result.ToArray();
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        public int SendCount { get; private set; }
        public string? LastBody { get; private set; }

        public Task<bool> SendAsync(
            string recipient,
            string subject,
            string body,
            CancellationToken cancellationToken = default)
        {
            SendCount++;
            LastBody = body;
            return Task.FromResult(true);
        }
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();

        if (!_databaseCreated)
            return;

        await using var connection = new SqlConnection(_masterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}]";
        await command.ExecuteNonQueryAsync();
        _databaseCreated = false;
    }
}
