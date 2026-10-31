using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class TelemetryTests
{
    [Theory]
    [InlineData("movies.details")]
    [InlineData("movies.details.upstream")]
    public void ExtendedDetailsEventsAreAllowed(string operation)
    {
        Assert.Equal("movies.details", SafeTelemetryProcessor.Operation("GET", ["movies", "42", "details"]));
        var sink = new Sink();
        var telemetry = new EventTelemetry("theaterlog.request");
        telemetry.Properties["operation"] = operation;
        telemetry.Properties["status"] = "200";
        new SafeTelemetryProcessor(sink).Process(telemetry);
        Assert.Single(sink.Items);
    }
    [Fact]
    public void AutomaticTelemetryAndUnknownEventsAreDiscarded()
    {
        var sink = new Sink();
        var processor = new SafeTelemetryProcessor(sink);
        processor.Process(new RequestTelemetry { Url = new Uri("https://example.invalid/?q=private") });
        processor.Process(new DependencyTelemetry { Data = "https://example.invalid/secret" });
        processor.Process(new ExceptionTelemetry(new Exception("private")));
        processor.Process(new TraceTelemetry("private"));
        processor.Process(new EventTelemetry("unexpected"));
        var injected = new EventTelemetry("theaterlog.request");
        injected.Properties["operation"] = "secret";
        injected.Properties["status"] = "200";
        processor.Process(injected);
        Assert.Empty(sink.Items);
    }

    [Fact]
    public void SafeEventsContainOnlyBoundedOperationAndStatus()
    {
        var sink = new Sink();
        var processor = new SafeTelemetryProcessor(sink);
        var telemetry = new EventTelemetry("theaterlog.request");
        telemetry.Properties["operation"] = SafeTelemetryProcessor.Operation("GET", ["groups", Security.Id(), "feed"]);
        telemetry.Properties["status"] = "200";
        telemetry.Properties["query"] = "private";
        telemetry.Context.User.Id = "private";
        telemetry.Context.Operation.Id = "private";
        telemetry.Context.GlobalProperties["credential"] = "private";
        processor.Process(telemetry);
        Assert.Single(sink.Items);
        Assert.Equal(2, telemetry.Properties.Count);
        Assert.Equal("groups.feed", telemetry.Properties["operation"]);
        Assert.Null(telemetry.Context.User.Id);
        Assert.Null(telemetry.Context.Operation.Id);
        Assert.Empty(telemetry.Context.GlobalProperties);
    }

    private sealed class Sink : ITelemetryProcessor
    {
        public List<ITelemetry> Items { get; } = [];
        public void Process(ITelemetry item) => Items.Add(item);
    }
}
