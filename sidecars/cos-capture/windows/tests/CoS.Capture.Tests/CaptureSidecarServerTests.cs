using System.Text.Json;

namespace CoS.Capture.Tests;

public sealed class CaptureSidecarServerTests
{
    [Fact]
    public async Task Hello_reports_protocol_and_capabilities()
    {
        var input = new StringReader("{\"id\":\"one\",\"method\":\"hello\"}\n{\"id\":\"two\",\"method\":\"shutdown\"}\n");
        var output = new StringWriter();
        var server = new CaptureSidecarServer(input, output);

        await server.RunAsync();

        var messages = ParseLines(output.ToString());
        Assert.Equal("ready", messages[0].GetProperty("event").GetString());
        Assert.Equal(CaptureSidecarServer.ProtocolVersion,
            messages[1].GetProperty("result").GetProperty("protocolVersion").GetInt32());
        Assert.Contains("call", messages[1].GetProperty("result").GetProperty("capabilities")
            .EnumerateArray().Select(value => value.GetString()));
        Assert.True(messages[2].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Invalid_method_returns_structured_error_and_keeps_serving()
    {
        var input = new StringReader("{\"id\":\"bad\",\"method\":\"missing\"}\n{\"id\":\"done\",\"method\":\"shutdown\"}\n");
        var output = new StringWriter();
        var server = new CaptureSidecarServer(input, output);

        await server.RunAsync();

        var messages = ParseLines(output.ToString());
        Assert.False(messages[1].GetProperty("ok").GetBoolean());
        Assert.Equal("method_not_found", messages[1].GetProperty("error").GetProperty("code").GetString());
        Assert.True(messages[2].GetProperty("ok").GetBoolean());
    }

    private static JsonElement[] ParseLines(string value) => value
        .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
        .Select(line => JsonDocument.Parse(line).RootElement.Clone())
        .ToArray();
}
