using System.Text.Json;

namespace Hcr2Server;

public sealed class ServerConfig
{
    public string BindHost { get; set; } = "0.0.0.0";
    public int GamePort { get; set; } = 22995;
    public int HttpPort { get; set; } = 3009;
    public int ChatPort { get; set; } = 31313;
    public string DataDir { get; set; } = "data";
    public string LogDir { get; set; } = "logs";
    public bool LogPackets { get; set; }
    public SeasonConfig Season { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // creates a config with the defaults if there is none. folders are relative to the config file
    public static ServerConfig Load(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
            File.WriteAllText(path, JsonSerializer.Serialize(new ServerConfig(), Json));

        var config = JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(path), Json) ?? new ServerConfig();
        var root = Path.GetDirectoryName(path)!;
        config.DataDir = Path.Combine(root, config.DataDir);
        config.LogDir = Path.Combine(root, config.LogDir);
        return config;
    }
}

public sealed class SeasonConfig
{
    public bool Enabled { get; set; } = true;
    public string Id { get; set; } = "s55";
    public int DurationDays { get; set; } = 31;

    // unix time. 0 = the season starts for each player when they reach legendary
    public long EndTimestamp { get; set; }
}
