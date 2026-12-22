using System.Net;
using System.Net.Http;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WindowsPlay;

public sealed partial class LandscapeService : IDisposable
{
    private readonly HttpClient _http;
    private readonly object _lock = new();
    private readonly Random _rng = new();
    private readonly List<LandscapeItem> _catalog;
    private readonly HashSet<string> _deadIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deadVideoIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LandscapeItem> _favoriteItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _favoritesPath;

    private static readonly (string Category, string Name, string Country, string TimeZone, string Query)[] DiscoveryPrompts =
    [
        ("playa", "Playa en Miami", "Estados Unidos", "America/New_York", "Miami Beach South Beach live cam 24/7"),
        ("playa", "Santorini", "Grecia", "Europe/Athens", "Santorini Greece live webcam 24/7"),
        ("playa", "Costas de Bali", "Indonesia", "Asia/Makassar", "Bali beach live webcam 24/7"),
        ("playa", "Costa de Florida", "Estados Unidos", "America/New_York", "Key West beach live webcam 24/7"),
        ("playa", "Tenerife", "España", "Atlantic/Canary", "Tenerife beach live webcam 24/7"),
        ("montana", "Banff / Rocosas", "Canadá", "America/Edmonton", "Banff Alberta mountain live cam 24/7"),
        ("montana", "Alpes Austriacos", "Austria", "Europe/Vienna", "Austrian Alps mountain live webcam 24/7"),
        ("montana", "Monte Etna", "Italia", "Europe/Rome", "Mount Etna volcano live cam 24/7"),
        ("montana", "Zermatt / Matterhorn", "Suiza", "Europe/Zurich", "Zermatt Matterhorn live webcam 24/7"),
        ("naturaleza", "Parque Yosemite", "Estados Unidos", "America/Los_Angeles", "Yosemite valley live webcam 24/7"),
        ("naturaleza", "Volcán Arenal", "Costa Rica", "America/Costa_Rica", "Costa Rica nature live webcam 24/7"),
        ("naturaleza", "Arrecife de Coral", "Océano Pacífico", "Pacific/Honolulu", "coral reef underwater live cam 24/7"),
        ("naturaleza", "Oso Pardo en Alaska", "Estados Unidos", "America/Anchorage", "Alaska brown bears river live cam 24/7"),
        ("ciudad", "Seúl", "Corea del Sur", "Asia/Seoul", "Seoul Korea live camera 24/7"),
        ("ciudad", "Estambul / Bósforo", "Turquía", "Europe/Istanbul", "Istanbul Bosphorus live webcam 24/7"),
        ("ciudad", "Barcelona", "España", "Europe/Madrid", "Barcelona live webcam 24/7"),
        ("ciudad", "Río de Janeiro", "Brasil", "America/Sao_Paulo", "Rio de Janeiro Copacabana live cam 24/7"),
        ("ciudad", "Chicago", "Estados Unidos", "America/Chicago", "Chicago skyline live webcam 24/7"),
        ("ciudad", "Hong Kong", "Hong Kong", "Asia/Hong_Kong", "Hong Kong Victoria Harbour live cam 24/7"),
        ("ciudad", "Roma", "Italia", "Europe/Rome", "Rome Italy live webcam 24/7"),
    ];

    public LandscapeService()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", "CONSENT=YES+1");

        var appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsPlay");
        Directory.CreateDirectory(appDir);
        _favoritesPath = Path.Combine(appDir, "favorites.json");

        _catalog = BuildCuratedCatalog();
        LoadFavorites();
    }

    public CatalogResponse GetCatalog()
    {
        lock (_lock)
        {
            var items = _catalog
                .Where(x => !_deadIds.Contains(x.Id))
                .Select(x => x.Clone(_favoriteItems.ContainsKey(x.Id)))
                .ToList();

            return new CatalogResponse
            {
                Items = items,
                Favorites = _favoriteItems.Keys.ToList(),
                DeadIds = _deadIds.ToList(),
                TotalCount = items.Count
            };
        }
    }

    public async Task<NextResponse> GetNextRandomAsync(
        string category,
        IEnumerable<string> excludeIds,
        bool verify,
        CancellationToken ct)
    {
        var normalizedCategory = string.IsNullOrWhiteSpace(category) ? "all" : category.Trim().ToLowerInvariant();
        var exclude = new HashSet<string>(excludeIds, StringComparer.OrdinalIgnoreCase);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            LandscapeItem? candidate;
            int poolSize;
            lock (_lock)
            {
                var pool = _catalog
                    .Where(x => !_deadIds.Contains(x.Id))
                    .Where(x => MatchesCategory(x, normalizedCategory))
                    .ToList();

                poolSize = pool.Count;
                if (pool.Count == 0)
                {
                    if (normalizedCategory == "favoritos")
                    {
                        return new NextResponse { Error = "Aún no tienes favoritos guardados." };
                    }
                    candidate = null;
                }
                else
                {
                    var fresh = pool.Where(x => !exclude.Contains(x.Id)).ToList();
                    var sourceList = fresh.Count > 0 ? fresh : pool;
                    var chosen = sourceList[_rng.Next(sourceList.Count)];
                    candidate = chosen.Clone(_favoriteItems.ContainsKey(chosen.Id));
                }
            }

            if (candidate is null)
            {
                var discovered = await DiscoverMoreAsync(normalizedCategory, 3, ct);
                if (discovered.Added.Count > 0)
                {
                    var picked = discovered.Added[_rng.Next(discovered.Added.Count)];
                    return new NextResponse
                    {
                        Item = picked,
                        Source = "discovered",
                        RemainingInPool = discovered.TotalCount
                    };
                }
                return new NextResponse { Error = "No se encontraron cámaras en vivo ahora mismo." };
            }

            // If recently verified in this session or verification disabled, return immediately for crisp switching.
            if (!verify || candidate.Verified)
            {
                return new NextResponse
                {
                    Item = candidate,
                    Source = "catalog",
                    RemainingInPool = poolSize
                };
            }

            // Check primary stream
            var liveInfo = await CheckStreamAsync(candidate.VideoId, ct);
            if (liveInfo is { IsLive: true, Embeddable: true })
            {
                MarkVerified(candidate.Id, candidate.VideoId, liveInfo.ChannelName);
                candidate.Verified = true;
                if (!string.IsNullOrWhiteSpace(liveInfo.ChannelName))
                    candidate.ChannelName = liveInfo.ChannelName;
                return new NextResponse { Item = candidate, Source = "verified", RemainingInPool = poolSize };
            }

            // Check backup stream
            if (!string.IsNullOrWhiteSpace(candidate.BackupVideoId) && candidate.BackupVideoId != candidate.VideoId)
            {
                var backupInfo = await CheckStreamAsync(candidate.BackupVideoId, ct);
                if (backupInfo is { IsLive: true, Embeddable: true })
                {
                    SwapToBackup(candidate.Id, candidate.BackupVideoId, backupInfo.ChannelName);
                    candidate.VideoId = candidate.BackupVideoId;
                    candidate.Verified = true;
                    if (!string.IsNullOrWhiteSpace(backupInfo.ChannelName))
                        candidate.ChannelName = backupInfo.ChannelName;
                    return new NextResponse { Item = candidate, Source = "backup", RemainingInPool = poolSize };
                }
            }

            // Self-heal by searching a live replacement for the same location
            if (!string.IsNullOrWhiteSpace(candidate.SearchQuery))
            {
                var replacement = await FindLiveByQueryAsync(candidate.SearchQuery, ct);
                if (replacement is not null)
                {
                    ReplaceVideoId(candidate.Id, replacement.VideoId, replacement.ChannelName);
                    candidate.VideoId = replacement.VideoId;
                    candidate.ChannelName = replacement.ChannelName;
                    candidate.Verified = true;
                    return new NextResponse { Item = candidate, Source = "healed", RemainingInPool = poolSize };
                }
            }

            // Could not revive; skip for this session and try another.
            ReportDead(candidate.Id, candidate.VideoId);
            exclude.Add(candidate.Id);
        }

        return new NextResponse { Error = "No se pudo verificar una cámara en vivo en este momento." };
    }

    public async Task<DiscoverResponse> DiscoverMoreAsync(string category, int maxAdd, CancellationToken ct)
    {
        var norm = string.IsNullOrWhiteSpace(category) ? "all" : category.Trim().ToLowerInvariant();
        var candidates = DiscoveryPrompts
            .Where(p => norm is "all" or "favoritos" || p.Category == norm)
            .OrderBy(_ => _rng.Next())
            .Take(Math.Max(maxAdd * 2, 4))
            .ToList();

        var added = new List<LandscapeItem>();

        foreach (var prompt in candidates)
        {
            if (added.Count >= maxAdd || ct.IsCancellationRequested)
                break;

            var found = await FindLiveByQueryAsync(prompt.Query, ct);
            if (found is null)
                continue;

            lock (_lock)
            {
                if (_catalog.Any(x => x.VideoId.Equals(found.VideoId, StringComparison.OrdinalIgnoreCase)) ||
                    _deadVideoIds.Contains(found.VideoId))
                {
                    continue;
                }

                var newItem = new LandscapeItem
                {
                    Id = $"disc-{found.VideoId}",
                    VideoId = found.VideoId,
                    Name = prompt.Name,
                    Country = prompt.Country,
                    Category = prompt.Category,
                    TimeZone = prompt.TimeZone,
                    ChannelName = found.ChannelName,
                    SearchQuery = prompt.Query,
                    IsDiscovered = true,
                    Verified = true
                };

                _catalog.Add(newItem);
                added.Add(newItem.Clone(false));
            }
        }

        int total;
        lock (_lock)
        {
            total = _catalog.Count(x => !_deadIds.Contains(x.Id));
        }

        return new DiscoverResponse { Added = added, TotalCount = total };
    }

    public void ReportDead(string id, string? videoId = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(videoId))
            {
                _deadVideoIds.Add(videoId);
            }
            var item = _catalog.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is not null)
            {
                if (!string.IsNullOrWhiteSpace(videoId) &&
                    !string.IsNullOrWhiteSpace(item.BackupVideoId) &&
                    item.VideoId.Equals(videoId, StringComparison.OrdinalIgnoreCase) &&
                    !item.BackupVideoId.Equals(videoId, StringComparison.OrdinalIgnoreCase))
                {
                    // Promote backup stream before marking location dead
                    item.VideoId = item.BackupVideoId;
                    item.BackupVideoId = null;
                    item.Verified = false;
                    return;
                }
                item.Verified = false;
            }
            _deadIds.Add(id);
        }
    }

    public FavoriteResponse ToggleFavorite(string? id, LandscapeItem? item)
    {
        bool isNowFav = false;
        List<string> allIds;
        lock (_lock)
        {
            var key = !string.IsNullOrWhiteSpace(id) ? id : item?.Id;
            if (string.IsNullOrWhiteSpace(key))
            {
                return new FavoriteResponse { IsFavorite = false, Favorites = _favoriteItems.Keys.ToList() };
            }

            if (_favoriteItems.ContainsKey(key))
            {
                _favoriteItems.Remove(key);
                isNowFav = false;
            }
            else
            {
                var source = item ?? _catalog.FirstOrDefault(x => x.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (source is not null)
                {
                    var clone = source.Clone(true);
                    _favoriteItems[key] = clone;
                    if (!_catalog.Any(x => x.Id.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    {
                        _catalog.Add(clone);
                    }
                    isNowFav = true;
                }
            }

            allIds = _favoriteItems.Keys.ToList();
            SaveFavoritesLocked();
        }

        return new FavoriteResponse { IsFavorite = isNowFav, Favorites = allIds };
    }

    private bool MatchesCategory(LandscapeItem item, string normalizedCategory) => normalizedCategory switch
    {
        "all" => true,
        "favoritos" => _favoriteItems.ContainsKey(item.Id),
        _ => item.Category.Equals(normalizedCategory, StringComparison.OrdinalIgnoreCase)
    };

    private void MarkVerified(string id, string videoId, string? channelName)
    {
        lock (_lock)
        {
            var item = _catalog.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            item.VideoId = videoId;
            item.Verified = true;
            if (!string.IsNullOrWhiteSpace(channelName))
                item.ChannelName = channelName;
        }
    }

    private void SwapToBackup(string id, string backupVideoId, string? channelName)
    {
        lock (_lock)
        {
            var item = _catalog.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            item.VideoId = backupVideoId;
            item.BackupVideoId = null;
            item.Verified = true;
            if (!string.IsNullOrWhiteSpace(channelName))
                item.ChannelName = channelName;
        }
    }

    private void ReplaceVideoId(string id, string newVideoId, string? channelName)
    {
        lock (_lock)
        {
            var item = _catalog.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            item.VideoId = newVideoId;
            item.Verified = true;
            if (!string.IsNullOrWhiteSpace(channelName))
                item.ChannelName = channelName;
        }
    }

    private async Task<StreamCheckResult?> CheckStreamAsync(string videoId, CancellationToken ct)
    {
        try
        {
            var url = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}";
            var html = await _http.GetStringAsync(url, ct);
            var isLive = html.Contains("\"isLiveNow\":true", StringComparison.Ordinal) ||
                         html.Contains("\"isLive\":true", StringComparison.Ordinal);
            var embeddable = html.Contains("\"playableInEmbed\":true", StringComparison.Ordinal);
            var channelMatch = ChannelRegex().Match(html);
            var titleMatch = TitleRegex().Match(html);

            return new StreamCheckResult(
                videoId,
                isLive,
                embeddable,
                titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim() : string.Empty,
                channelMatch.Success ? WebUtility.HtmlDecode(channelMatch.Groups[1].Value).Trim() : string.Empty);
        }
        catch
        {
            return null;
        }
    }

    private async Task<StreamCheckResult?> FindLiveByQueryAsync(string query, CancellationToken ct)
    {
        try
        {
            var url = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}&sp=EgJAAQ%3D%3D";
            var html = await _http.GetStringAsync(url, ct);
            var matches = VideoIdRegex().Matches(html);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int checkedCount = 0;
            foreach (Match m in matches)
            {
                if (ct.IsCancellationRequested || checkedCount >= 6)
                    break;

                var vid = m.Groups[1].Value;
                if (!seen.Add(vid))
                    continue;

                lock (_lock)
                {
                    if (_deadVideoIds.Contains(vid))
                        continue;
                }

                checkedCount++;
                var info = await CheckStreamAsync(vid, ct);
                if (info is { IsLive: true, Embeddable: true })
                    return info;
            }
        }
        catch
        {
            // Ignore transient network errors.
        }
        return null;
    }

    private void LoadFavorites()
    {
        try
        {
            if (!File.Exists(_favoritesPath))
                return;
            var json = File.ReadAllText(_favoritesPath);
            var list = JsonSerializer.Deserialize<List<LandscapeItem>>(json);
            if (list is null) return;
            foreach (var item in list)
            {
                if (string.IsNullOrWhiteSpace(item.Id)) continue;
                item.IsFavorite = true;
                _favoriteItems[item.Id] = item;
                if (!_catalog.Any(x => x.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    _catalog.Add(item);
                }
            }
        }
        catch
        {
            // Ignore corrupt favorites file.
        }
    }

    private void SaveFavoritesLocked()
    {
        try
        {
            var list = _favoriteItems.Values.ToList();
            var json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_favoritesPath, json);
        }
        catch
        {
            // Ignore write errors.
        }
    }

    private static List<LandscapeItem> BuildCuratedCatalog() =>
    [
        // Naturaleza
        new()
        {
            Id = "tromso-aurora",
            VideoId = "jnOzc1or-oE",
            BackupVideoId = "xYqhMHETOgI",
            Name = "Tromsø — Aurora Boreal",
            Country = "Noruega",
            Category = "naturaleza",
            TimeZone = "Europe/Oslo",
            ChannelName = "Arctic Campers",
            SearchQuery = "Norway live webcam aurora fjord 24/7",
            Verified = true
        },
        new()
        {
            Id = "namib-desert",
            VideoId = "ydYDqZQpim8",
            BackupVideoId = "AeMUdOPFcXI",
            Name = "Desierto del Namib",
            Country = "Namibia",
            Category = "naturaleza",
            TimeZone = "Africa/Windhoek",
            ChannelName = "NamibiaCam",
            SearchQuery = "Namibia desert waterhole live cam 24/7",
            Verified = true
        },
        new()
        {
            Id = "etosha-waterhole",
            VideoId = "AeMUdOPFcXI",
            BackupVideoId = "ydYDqZQpim8",
            Name = "Parque Nacional Etosha",
            Country = "Namibia",
            Category = "naturaleza",
            TimeZone = "Africa/Windhoek",
            ChannelName = "NamibiaCam",
            SearchQuery = "Etosha Okaukuejo waterhole live cam 24/7",
            Verified = true
        },
        new()
        {
            Id = "iceland-volcano",
            VideoId = "qkSvU9j4kqM",
            BackupVideoId = "7DCu5ijvHSE",
            Name = "Volcanes de Islandia",
            Country = "Islandia",
            Category = "naturaleza",
            TimeZone = "Atlantic/Reykjavik",
            ChannelName = "afarTV",
            SearchQuery = "Iceland live webcam volcano aurora 24/7",
            Verified = true
        },
        new()
        {
            Id = "niagara-falls",
            VideoId = "7gBzLGlJnwk",
            BackupVideoId = "qx7gry390YA",
            Name = "Cataratas del Niágara",
            Country = "Canadá / EE. UU.",
            Category = "naturaleza",
            TimeZone = "America/Toronto",
            ChannelName = "Niagara Falls Live",
            SearchQuery = "Niagara Falls live cam 24/7",
            Verified = true
        },
        new()
        {
            Id = "kenya-safari",
            VideoId = "XsOU8JnEpNM",
            BackupVideoId = "qpukdDslCjk",
            Name = "Sabana — ol Donyo Lodge",
            Country = "Kenia",
            Category = "naturaleza",
            TimeZone = "Africa/Nairobi",
            ChannelName = "Africam",
            SearchQuery = "Kenya safari watering hole live cam 24/7",
            Verified = true
        },

        // Playas y costa
        new()
        {
            Id = "waikiki-beach",
            VideoId = "_tF6BRZxzXI",
            BackupVideoId = "kCPppYpcY_s",
            Name = "Playa de Waikiki",
            Country = "Hawái, EE. UU.",
            Category = "playa",
            TimeZone = "Pacific/Honolulu",
            ChannelName = "Ozolio Plus",
            SearchQuery = "Waikiki beach Hawaii live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "maldives-tropical",
            VideoId = "h9ba5qkpNA4",
            BackupVideoId = "xA7txncoo6o",
            Name = "Playa Tropical — Maldivas",
            Country = "Maldivas",
            Category = "playa",
            TimeZone = "Indian/Maldives",
            ChannelName = "Luxury Maldives",
            SearchQuery = "tropical beach ocean live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "madeira-funchal",
            VideoId = "QZeuP3PjPDw",
            BackupVideoId = "5t9gnSYzIpw",
            Name = "Costa de Funchal",
            Country = "Madeira, Portugal",
            Category = "playa",
            TimeZone = "Atlantic/Madeira",
            ChannelName = "Portal Netmadeira",
            SearchQuery = "Madeira live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "sydney-harbour",
            VideoId = "5uZa3-RMFos",
            BackupVideoId = "VoKDW0yS8WY",
            Name = "Bahía de Sídney 4K",
            Country = "Australia",
            Category = "playa",
            TimeZone = "Australia/Sydney",
            ChannelName = "WebcamSydney",
            SearchQuery = "Sydney harbour beach live cam 24/7",
            Verified = true
        },

        // Montañas
        new()
        {
            Id = "mount-fuji",
            VideoId = "Sv9hcJ3k5h4",
            BackupVideoId = "5RBzuyZZCEs",
            Name = "Monte Fuji 4K — Kawaguchiko",
            Country = "Japón",
            Category = "montana",
            TimeZone = "Asia/Tokyo",
            ChannelName = "Fujiyama NAVI",
            SearchQuery = "Mount Fuji live camera 24/7",
            Verified = true
        },
        new()
        {
            Id = "dolomites",
            VideoId = "Y1qp-EVF_oU",
            BackupVideoId = "Tbx35fWLy3k",
            Name = "Dolomitas — Panorama Alpino",
            Country = "Italia",
            Category = "montana",
            TimeZone = "Europe/Rome",
            ChannelName = "feratel",
            SearchQuery = "Dolomites Alps live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "swiss-alps",
            VideoId = "enYFXf8u7Lc",
            BackupVideoId = "43RDXijy_EE",
            Name = "Alpes Suizos — Panorama",
            Country = "Suiza",
            Category = "montana",
            TimeZone = "Europe/Zurich",
            ChannelName = "feratel",
            SearchQuery = "Swiss Alps mountain live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "jackson-hole",
            VideoId = "h5l7GbpXV_U",
            BackupVideoId = "DyvzXyJ_fVg",
            Name = "Jackson Hole — Grand Targhee",
            Country = "Wyoming, EE. UU.",
            Category = "montana",
            TimeZone = "America/Denver",
            ChannelName = "See Jackson Hole",
            SearchQuery = "Jackson Hole live webcam 24/7",
            Verified = true
        },

        // Ciudades
        new()
        {
            Id = "tokyo-shibuya",
            VideoId = "dfVK7ld38Ys",
            BackupVideoId = "5B4LmH4JbnY",
            Name = "Cruce de Shibuya",
            Country = "Tokio, Japón",
            Category = "ciudad",
            TimeZone = "Asia/Tokyo",
            ChannelName = "FNN",
            SearchQuery = "Tokyo Shibuya Crossing live camera 24/7",
            Verified = true
        },
        new()
        {
            Id = "venice-canals",
            VideoId = "mt7uE-n0YPI",
            BackupVideoId = "a1mcaV3Sf9U",
            Name = "Venecia — Ponte delle Guglie",
            Country = "Italia",
            Category = "ciudad",
            TimeZone = "Europe/Rome",
            ChannelName = "I Love You Venice",
            SearchQuery = "Venice Grand Canal live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "nyc-times-square",
            VideoId = "ZxCeWQ3Lcig",
            BackupVideoId = "VGnFLdQW39A",
            Name = "Times Square 4K",
            Country = "Nueva York, EE. UU.",
            Category = "ciudad",
            TimeZone = "America/New_York",
            ChannelName = "EarthCam",
            SearchQuery = "New York Times Square live cam 24/7",
            Verified = true
        },
        new()
        {
            Id = "paris-eiffel",
            VideoId = "QI-PPEW2Bgc",
            BackupVideoId = "HfgIFGbdGJ0",
            Name = "París — Torre Eiffel",
            Country = "Francia",
            Category = "ciudad",
            TimeZone = "Europe/Paris",
            ChannelName = "Paris75Webcam",
            SearchQuery = "Paris Eiffel Tower live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "amsterdam-dam",
            VideoId = "Gd9d4q6WvUY",
            BackupVideoId = "HpgnXXHsmfE",
            Name = "Ámsterdam — Plaza Dam",
            Country = "Países Bajos",
            Category = "ciudad",
            TimeZone = "Europe/Amsterdam",
            ChannelName = "Now4Rent",
            SearchQuery = "Amsterdam live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "london-abbey-road",
            VideoId = "zMCea32gpmg",
            BackupVideoId = "WKGK_hYnlGE",
            Name = "Londres — Abbey Road",
            Country = "Reino Unido",
            Category = "ciudad",
            TimeZone = "Europe/London",
            ChannelName = "EarthCam",
            SearchQuery = "London live webcam 24/7",
            Verified = true
        },
        new()
        {
            Id = "prague-live",
            VideoId = "kvYMIaXclIE",
            BackupVideoId = "0_QZAD69_xI",
            Name = "Praga — Vista en directo",
            Country = "República Checa",
            Category = "ciudad",
            TimeZone = "Europe/Prague",
            ChannelName = "CamStreamer",
            SearchQuery = "Prague live webcam 24/7",
            Verified = true
        },
    ];

    private sealed record StreamCheckResult(string VideoId, bool IsLive, bool Embeddable, string Title, string ChannelName);

    [GeneratedRegex("\"videoId\":\"([a-zA-Z0-9_-]{11})\"")]
    private static partial Regex VideoIdRegex();

    [GeneratedRegex("\"ownerChannelName\":\"([^\"]+)\"")]
    private static partial Regex ChannelRegex();

    [GeneratedRegex("<title>(.*?) - YouTube</title>")]
    private static partial Regex TitleRegex();

    public void Dispose()
    {
        _http.Dispose();
    }
}
