namespace ServiceLib.Tests.Handler;

public class RealPingTests
{
    private const string Standard = "https://www.gstatic.com/generate_204";

    [Test]
    [Arguments(Standard, 204, 204, true)]
    [Arguments(Standard, 200, 200, false)]
    [Arguments(Standard, 204, 503, false)]
    [Arguments(Standard, 503, 503, false)]
    [Arguments("https://www.apple.com/library/test/success.html", 200, 200, true)]
    [Arguments("https://example.test/generate_204", 200, 201, true)]
    [Arguments("https://example.test/", 200, 403, false)]
    public async Task RequiresTwoExpectedResponses(string url, int first, int second, bool success)
    {
        var handler = new Replies(first, second);
        using var client = new HttpClient(handler);
        var pauses = 0;
        var result = await ConnectionHandler.MeasureRealPingAsync(client, url, delay: (_, _) =>
        {
            pauses++;
            return Task.CompletedTask;
        });

        await Assert.That(success ? result > 0 : result == -1).IsTrue();
        await Assert.That(handler.Sent).IsEqualTo(first == 503 || (url == Standard && first == 200) ? 1 : 2);
        await Assert.That(pauses).IsEqualTo(handler.Sent - 1);
        await Assert.That(handler.Disposed).IsEqualTo(handler.Sent);
    }

    [Test]
    public async Task CallerCanCancelBetweenRequests()
    {
        using var cts = new CancellationTokenSource();
        var handler = new Replies(204, 204);
        using var client = new HttpClient(handler);
        try
        {
            await ConnectionHandler.MeasureRealPingAsync(client, Standard, cts.Token, (_, token) =>
            {
                cts.Cancel();
                return Task.FromCanceled(token);
            });
            Assert.Fail("Caller cancellation was swallowed");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            await Assert.That(handler.Sent).IsEqualTo(1);
            await Assert.That(handler.Disposed).IsEqualTo(1);
        }
    }

    private sealed class Replies(params int[] codes) : HttpMessageHandler
    {
        public int Sent { get; private set; }
        public int Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult<HttpResponseMessage>(new Response((HttpStatusCode)codes[Sent++], () => Disposed++));
    }

    private sealed class Response(HttpStatusCode code, Action disposed) : HttpResponseMessage(code)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) disposed();
            base.Dispose(disposing);
        }
    }
}
