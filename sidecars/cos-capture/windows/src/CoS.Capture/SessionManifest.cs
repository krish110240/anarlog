using System.Text.Json.Serialization;

namespace CoS.Capture;

public sealed class SessionManifest
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }
    [JsonPropertyName("channel")]
    public required string Channel { get; init; }
    [JsonPropertyName("format")]
    public required PcmFormat Format { get; init; }
    [JsonPropertyName("started_at")]
    public DateTimeOffset StartedAt { get; init; }
    [JsonPropertyName("ended_at")]
    public DateTimeOffset? EndedAt { get; set; }
    [JsonPropertyName("recovered")]
    public bool Recovered { get; set; }
    [JsonPropertyName("chunks")]
    public List<ChunkManifestEntry> Chunks { get; init; } = [];
    [JsonPropertyName("discontinuities")]
    public List<DiscontinuityManifestEntry> Discontinuities { get; init; } = [];
}

public sealed record ChunkManifestEntry(
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("start_sample")] long StartSample,
    [property: JsonPropertyName("sample_count")] long SampleCount,
    [property: JsonPropertyName("written_at")] DateTimeOffset WrittenAt);

public sealed record DiscontinuityManifestEntry(
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("reason")] string Reason);
