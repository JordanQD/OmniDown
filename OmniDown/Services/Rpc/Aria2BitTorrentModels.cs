using System.Text.Json.Serialization;

namespace OmniDown.Services.Rpc;

internal sealed record Aria2BtPeer(
    [property: JsonPropertyName("ip")] string? Ip,
    [property: JsonPropertyName("port")] string? Port,
    [property: JsonPropertyName("bitfield")] string? Bitfield,
    [property: JsonPropertyName("seeder")] string? Seeder,
    [property: JsonPropertyName("downloadSpeed")] string? DownloadSpeed,
    [property: JsonPropertyName("uploadSpeed")] string? UploadSpeed,
    [property: JsonPropertyName("amChoking")] string? AmChoking,
    [property: JsonPropertyName("peerChoking")] string? PeerChoking,
    [property: JsonPropertyName("peerClientName")] string? Client,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("transport")] string? Transport,
    [property: JsonPropertyName("progress")] string? Progress);

internal sealed record Aria2BtTracker(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("tier")] string Tier,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("seeders")] string? Seeders = null,
    [property: JsonPropertyName("leechers")] string? Leechers = null);

internal sealed record Aria2BtTrackerConfig(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("tier")] int Tier);

internal sealed record Aria2BtDetails(
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("fileSelectionState")] string? FileSelectionState,
    [property: JsonPropertyName("numPeers")] string? Peers,
    [property: JsonPropertyName("numSeeds")] string? Seeds,
    [property: JsonPropertyName("seedingTime")] string? SeedingTime,
    [property: JsonPropertyName("availability")] string? Availability,
    [property: JsonPropertyName("currentTracker")] string? CurrentTracker,
    [property: JsonPropertyName("announceList")] string[][]? AnnounceList,
    [property: JsonPropertyName("webSeeds")] string[]? WebSeeds);
