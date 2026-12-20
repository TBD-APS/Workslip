using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Workslip.Api.Telemetry;

namespace Workslip.Tests.Telemetry;

public sealed class HealthProbeTelemetryProcessorTests
{
    [Theory]
    [InlineData("/health")]
    [InlineData("/health/")]
    [InlineData("/ready")]
    [InlineData("/live")]
    [InlineData("/healthz/")]
    public void Process_DropsSuccessfulProbeRequests(string path)
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, path, StatusCodes.Status200OK, responseStarted: true);
        var request = SuccessfulRequest($"GET {path}", path);

        processor.Process(request);

        Assert.Empty(next.Items);
    }

    [Fact]
    public void Process_KeepsFailedProbeRequests()
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, "/health", 499, responseStarted: true);
        var request = SuccessfulRequest("GET /health", "/health");
        request.Success = false;
        request.ResponseCode = "499";

        processor.Process(request);

        Assert.Same(request, Assert.Single(next.Items));
    }

    [Fact]
    public void Process_DropsInFlightProbeDependencies()
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, "/health", StatusCodes.Status200OK, responseStarted: false);
        var dependency = new DependencyTelemetry { Name = "SQL", Success = true };

        processor.Process(dependency);

        Assert.Empty(next.Items);
    }

    [Fact]
    public void Process_KeepsFailedProbeDependenciesAfterTheResponseStarts()
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, "/health", StatusCodes.Status500InternalServerError, responseStarted: true);
        var dependency = new DependencyTelemetry { Name = "SQL", Success = false };

        processor.Process(dependency);

        Assert.Same(dependency, Assert.Single(next.Items));
    }

    [Fact]
    public void Process_DropsSuccessfulProbeDependencies()
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, "/health", StatusCodes.Status200OK, responseStarted: true);
        var dependency = new DependencyTelemetry { Name = "SQL", Success = true };

        processor.Process(dependency);

        Assert.Empty(next.Items);
    }

    [Fact]
    public void Process_KeepsBusinessRequestsAndTheirDependencies()
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, "/api/jobs", StatusCodes.Status200OK, responseStarted: true);
        var request = SuccessfulRequest("GET /api/jobs", "/api/jobs");
        var dependency = new DependencyTelemetry { Name = "SQL", Success = true };

        processor.Process(request);
        processor.Process(dependency);

        Assert.Equal(2, next.Items.Count);
    }

    [Fact]
    public void Process_KeepsProbeExceptions()
    {
        var next = new CollectingProcessor();
        var processor = CreateProcessor(next, "/health", StatusCodes.Status500InternalServerError, responseStarted: true);
        var exception = new ExceptionTelemetry(new InvalidOperationException("probe failed"));

        processor.Process(exception);

        Assert.Same(exception, Assert.Single(next.Items));
    }

    private static HealthProbeTelemetryProcessor CreateProcessor(
        ITelemetryProcessor next,
        string path,
        int statusCode,
        bool responseStarted)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Response.StatusCode = statusCode;
        if (responseStarted)
            context.Features.Set<IHttpResponseFeature>(new StartedResponseFeature(statusCode));

        return new HealthProbeTelemetryProcessor(next, new HttpContextAccessor { HttpContext = context });
    }

    private static RequestTelemetry SuccessfulRequest(string name, string path) =>
        new()
        {
            Name = name,
            Url = new Uri($"https://app.mrsoftware.dk{path}"),
            Success = true,
            ResponseCode = "200"
        };

    private sealed class CollectingProcessor : ITelemetryProcessor
    {
        public List<ITelemetry> Items { get; } = [];

        public void Process(ITelemetry item) => Items.Add(item);
    }

    private sealed class StartedResponseFeature(int statusCode) : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = statusCode;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }
}
