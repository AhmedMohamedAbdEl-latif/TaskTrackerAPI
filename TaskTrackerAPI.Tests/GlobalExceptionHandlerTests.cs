using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using TaskTrackerAPI.Common;

namespace TaskTrackerAPI.Tests;

public sealed class GlobalExceptionHandlerTests
{
    [Fact]
    public async Task RequestAbortedOperationCancellation_IsHandledWithoutWritingServerError()
    {
        var handler = new GlobalExceptionHandler(Mock.Of<ILogger<GlobalExceptionHandler>>());
        using var cancellation = new CancellationTokenSource();
        var context = new DefaultHttpContext
        {
            RequestAborted = cancellation.Token
        };
        cancellation.Cancel();

        var handled = await handler.TryHandleAsync(
            context,
            new OperationCanceledException(cancellation.Token),
            cancellation.Token);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.False(context.Response.HasStarted);
    }

    [Fact]
    public async Task UnexpectedException_ReturnsSanitizedStandardErrorEnvelope()
    {
        var handler = new GlobalExceptionHandler(Mock.Of<ILogger<GlobalExceptionHandler>>());
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        var handled = await handler.TryHandleAsync(
            context,
            new InvalidOperationException("internal diagnostic secret"),
            CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        responseBody.Position = 0;
        using var payload = await JsonDocument.ParseAsync(responseBody);
        Assert.False(payload.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("InternalServerError", payload.RootElement.GetProperty("errorType").GetString());
        Assert.Equal(context.TraceIdentifier, payload.RootElement.GetProperty("traceId").GetString());
        Assert.DoesNotContain("internal diagnostic secret", payload.RootElement.GetRawText());
    }
}
