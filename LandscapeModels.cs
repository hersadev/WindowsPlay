using System.Text.Json.Serialization;

namespace WindowsPlay;

public sealed class LandscapeItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("videoId")]
    public string VideoId { get; set; } = string.Empty;

    [JsonPropertyName("backupVideoId")]
    public string? BackupVideoId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("country")]
    public string Country { get; set; } = string.Empty;

    [JsonPropertyName("region")]
    public string Region { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = "naturaleza";

    [JsonPropertyName("timeZone")]
    public string TimeZone { get; set; } = "UTC";

    [JsonPropertyName("channelName")]
    public string ChannelName { get; set; } = string.Empty;

    [JsonPropertyName("searchQuery")]
    public string SearchQuery { get; set; } = string.Empty;

    [JsonPropertyName("isDiscovered")]
    public bool IsDiscovered { get; set; }

    [JsonPropertyName("isFavorite")]
    public bool IsFavorite { get; set; }

    [JsonPropertyName("verified")]
    public bool Verified { get; set; }

    public LandscapeItem Clone(bool isFavorite) => new()
    {
        Id = Id,
        VideoId = VideoId,
        BackupVideoId = BackupVideoId,
        Name = Name,
        Country = Country,
        Region = Region,
        Category = Category,
        TimeZone = TimeZone,
        ChannelName = ChannelName,
        SearchQuery = SearchQuery,
        IsDiscovered = IsDiscovered,
        IsFavorite = isFavorite,
        Verified = Verified
    };
}

public sealed class CatalogResponse
{
    [JsonPropertyName("items")]
    public List<LandscapeItem> Items { get; set; } = [];

    [JsonPropertyName("favorites")]
    public List<string> Favorites { get; set; } = [];

    [JsonPropertyName("deadIds")]
    public List<string> DeadIds { get; set; } = [];

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; set; }
}

public sealed class NextResponse
{
    [JsonPropertyName("item")]
    public LandscapeItem? Item { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = "catalog";

    [JsonPropertyName("remainingInPool")]
    public int RemainingInPool { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class DiscoverResponse
{
    [JsonPropertyName("added")]
    public List<LandscapeItem> Added { get; set; } = [];

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; set; }
}

public sealed class ReportDeadRequest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("videoId")]
    public string? VideoId { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

public sealed class FavoriteRequest
{
    [JsonPropertyName("item")]
    public LandscapeItem? Item { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }
}

public sealed class FavoriteResponse
{
    [JsonPropertyName("isFavorite")]
    public bool IsFavorite { get; set; }

    [JsonPropertyName("favorites")]
    public List<string> Favorites { get; set; } = [];
}
