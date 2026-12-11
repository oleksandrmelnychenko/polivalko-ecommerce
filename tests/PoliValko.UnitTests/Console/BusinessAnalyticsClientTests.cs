using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Primitives;
using PoliValko.Console.Features.Analytics;

namespace PoliValko.UnitTests.Console;

public sealed class BusinessAnalyticsClientTests
{
    [Fact]
    public void NormalizeQuery_canonicalizes_coverdays_to_coverDays()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues>
        {
            ["analysis"] = "stock-turnover",
            ["coverdays"] = "60",
            ["pagesize"] = "25",
            ["refresh"] = "true",
        });

        var normalized = BusinessAnalyticsClient.NormalizeQuery(query);

        normalized.ShouldContain("coverDays=60");
        normalized.ShouldContain("pageSize=25");
        normalized.ShouldContain("refresh=1");
        normalized.ShouldNotContain("coverdays=", Case.Sensitive);
    }

    [Fact]
    public void NormalizeQuery_canonicalizes_yoy_parameters()
    {
        var query = new QueryCollection(new Dictionary<string, StringValues>
        {
            ["window"] = "months",
            ["frommonth"] = "3",
            ["tomonth"] = "5",
            ["baseyear"] = "2024",
            ["compareyear"] = "2026",
            ["metric"] = "profit",
            ["trend"] = "falling",
            ["scope"] = "direct",
            ["brand"] = "Hunter",
            ["origin"] = "web",
            ["stockout"] = "1",
            ["groupby"] = "brand",
            ["priceupqtydown"] = "1",
        });

        var normalized = BusinessAnalyticsClient.NormalizeQuery(query);

        normalized.ShouldContain("window=months");
        normalized.ShouldContain("fromMonth=3");
        normalized.ShouldContain("toMonth=5");
        normalized.ShouldContain("baseYear=2024");
        normalized.ShouldContain("compareYear=2026");
        normalized.ShouldContain("metric=profit");
        normalized.ShouldContain("trend=falling");
        normalized.ShouldContain("scope=direct");
        normalized.ShouldContain("brand=Hunter");
        normalized.ShouldContain("origin=web");
        normalized.ShouldContain("stockout=1");
        normalized.ShouldContain("groupBy=brand");
        normalized.ShouldContain("priceUpQtyDown=1");
    }

    [Fact]
    public async Task Send_maps_unexpected_upstream_401_to_503_instead_of_logging_out_console()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StringContent("{\"title\":\"Unauthorized\"}", Encoding.UTF8, "application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = content });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics.local/") };
        var client = new BusinessAnalyticsClient(http);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Response.Body = new MemoryStream();

        var result = await client.Send("yoy", context, TestContext.Current.CancellationToken);

        var problem = result.ShouldBeOfType<ProblemHttpResult>();
        problem.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task Send_aborts_and_returns_empty_when_io_exception_occurs_mid_stream()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(new FailingAfterFirstReadStream(Encoding.UTF8.GetBytes("{\"partial\":"), useIoException: true));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics.local/") };
        var client = new BusinessAnalyticsClient(http);

        var responseFeature = new TrackingResponseFeature();
        var lifetimeFeature = new TrackingLifetimeFeature();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Features.Set<IHttpResponseFeature>(responseFeature);
        context.Features.Set<IHttpRequestLifetimeFeature>(lifetimeFeature);
        context.Response.Body = new TrackingStream(responseFeature);

        var result = await client.Send("yoy", context, TestContext.Current.CancellationToken);

        result.ShouldBeSameAs(Results.Empty);
        responseFeature.HasStarted.ShouldBeTrue();
        lifetimeFeature.Aborted.ShouldBeTrue();
    }

    [Fact]
    public async Task Send_rejects_oversized_upstream_payload_before_streaming()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StringContent("{}", Encoding.UTF8, "application/json");
            content.Headers.ContentLength = BusinessAnalyticsClient.MaxResponseBytes + 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics.local/") };
        var client = new BusinessAnalyticsClient(http);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Response.Body = new MemoryStream();

        var result = await client.Send("yoy", context, TestContext.Current.CancellationToken);

        var problem = result.ShouldBeOfType<ProblemHttpResult>();
        problem.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task Send_aborts_and_returns_empty_when_upstream_fails_after_response_started()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(new FailingAfterFirstReadStream(Encoding.UTF8.GetBytes("{\"partial\":")));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics.local/") };
        var client = new BusinessAnalyticsClient(http);

        var responseFeature = new TrackingResponseFeature();
        var lifetimeFeature = new TrackingLifetimeFeature();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Features.Set<IHttpResponseFeature>(responseFeature);
        context.Features.Set<IHttpRequestLifetimeFeature>(lifetimeFeature);
        context.Response.Body = new TrackingStream(responseFeature);

        var result = await client.Send("report", context, TestContext.Current.CancellationToken);

        result.ShouldBeSameAs(Results.Empty);
        responseFeature.HasStarted.ShouldBeTrue();
        lifetimeFeature.Aborted.ShouldBeTrue();
    }

    [Fact]
    public async Task Send_clears_content_length_and_returns_503_when_upstream_fails_before_response_starts()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(new FailingImmediatelyStream());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            content.Headers.ContentLength = 4096;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://analytics.local/") };
        var client = new BusinessAnalyticsClient(http);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Response.Body = new MemoryStream();

        var result = await client.Send("report", context, TestContext.Current.CancellationToken);

        var problem = result.ShouldBeOfType<ProblemHttpResult>();
        problem.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
        context.Response.ContentLength.ShouldBeNull();
        context.Response.Headers.CacheControl.ToString().ShouldBe("private, no-store");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    private sealed class FailingAfterFirstReadStream(byte[] firstChunk, bool useIoException = false) : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                firstChunk.CopyTo(buffer);
                return ValueTask.FromResult(firstChunk.Length);
            }
            if (useIoException) throw new IOException("Upstream socket reset mid-body");
            throw new HttpRequestException("Upstream reset mid-body");
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FailingImmediatelyStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("Upstream reset before body");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Upstream reset before body");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingResponseFeature : HttpResponseFeature
    {
        private bool _started;
        public override bool HasStarted => _started;
        public void MarkStarted() => _started = true;
    }

    private sealed class TrackingStream(TrackingResponseFeature feature) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            feature.MarkStarted();
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            feature.MarkStarted();
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }
    }

    private sealed class TrackingLifetimeFeature : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }
        public bool Aborted { get; private set; }
        public void Abort() => Aborted = true;
    }
}
