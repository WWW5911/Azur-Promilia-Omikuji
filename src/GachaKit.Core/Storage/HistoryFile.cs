using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GachaKit.Model;

namespace GachaKit.Storage;

public static class AtomicFile
{
    /// <summary>Replaces a file in one step so a crash or full disk cannot leave it half written.</summary>
    public static void WriteAllText(string path, string text, bool withBom = false)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, text, new UTF8Encoding(withBom));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

/// <summary>Who the rows belong to and where they came from.</summary>
public sealed record AccountInfo(string Uid, string? ServerId, string Source);

/// <summary>One saved file: one account's rows in one pool.</summary>
public sealed record SavedHistory(string GameId, string PoolId, AccountInfo Account, IReadOnlyList<PullRow> Rows);

/// <summary>
/// The saved history format, version 1. It is plain JSON so other tools and players can read it, and
/// carries the game's own fields in <c>extra</c> so the framework need not know them.
/// </summary>
public static class HistoryFile
{
    public const string Format = "gachakit_history";
    public const int Version = 1;

    public static readonly string FrameworkVersion =
        typeof(HistoryFile).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string FileName(string uid, PoolDefinition pool) => $"{Safe(uid.Length > 0 ? uid : "unknown")}_{Safe(pool.FilePrefix)}.json";

    public static string ToJson(SavedHistory history)
    {
        var document = new JsonObject
        {
            ["format"] = Format,
            ["format_version"] = Version,
            ["framework_version"] = FrameworkVersion,
            ["game"] = history.GameId,
            ["pool"] = history.PoolId,
            ["account"] = new JsonObject
            {
                ["uid"] = history.Account.Uid,
                ["server"] = history.Account.ServerId,
                ["source"] = history.Account.Source,
            },
            ["record_count"] = history.Rows.Count,
            ["records"] = new JsonArray(history.Rows.Select(row => (JsonNode?)RowNode(row)).ToArray()),
        };
        return document.ToJsonString(Options);
    }

    public static JsonObject RowNode(PullRow row)
    {
        var node = new JsonObject
        {
            ["uid"] = row.Uid,
            ["time"] = row.Timestamp,
            ["time_key"] = row.TimestampKey,
            ["ordinal"] = row.Ordinal,
            ["reward_id"] = row.RewardId,
            ["reward_name"] = row.RewardName,
            ["reward_type"] = row.RewardType,
            ["rank"] = row.Rank,
            ["category"] = row.CategoryId,
            ["mapped"] = row.IsMapped,
            ["counts_as_pull"] = row.CountsAsPull,
        };
        if (row.EventId is not null)
        {
            node["event"] = row.EventId;
        }
        if (row.SubPool is not null)
        {
            node["sub_pool"] = row.SubPool;
        }
        if (row.Quantity is not null)
        {
            node["quantity"] = row.Quantity;
        }
        if (row.Unverified)
        {
            node["unverified"] = true;
        }
        if (row.Extra.Count > 0)
        {
            node["extra"] = new JsonObject(row.Extra.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));
        }
        return node;
    }

    /// <exception cref="InvalidDataException">The file is not in this format.</exception>
    public static SavedHistory Read(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
        if (root is not JsonObject document || (string?)document["format"] != Format)
        {
            throw new InvalidDataException($"not a {Format} file");
        }
        if ((int?)document["format_version"] is not { } version || version > Version)
        {
            throw new InvalidDataException($"unsupported {Format} version");
        }
        var account = document["account"] as JsonObject;
        var poolId = (string?)document["pool"] ?? "";
        var rows = (document["records"] as JsonArray ?? []).OfType<JsonObject>().Select(node => new PullRow
        {
            PoolId = poolId,
            Uid = (string?)node["uid"] ?? "",
            Timestamp = (string?)node["time"] ?? "",
            TimestampKey = (string?)node["time_key"] ?? "",
            Ordinal = (int?)node["ordinal"] ?? 0,
            RewardId = (string?)node["reward_id"] ?? "",
            RewardName = (string?)node["reward_name"] ?? "",
            RewardType = (string?)node["reward_type"] ?? "",
            Rank = (string?)node["rank"],
            CategoryId = (string?)node["category"] ?? RewardCategory.NoneId,
            IsMapped = (bool?)node["mapped"] ?? false,
            CountsAsPull = (bool?)node["counts_as_pull"] ?? true,
            EventId = (string?)node["event"],
            SubPool = (string?)node["sub_pool"],
            Quantity = (long?)node["quantity"],
            Unverified = (bool?)node["unverified"] ?? false,
            Extra = (node["extra"] as JsonObject)?.Where(pair => pair.Value is JsonValue)
                .ToDictionary(pair => pair.Key, pair => pair.Value!.ToString()) ?? [],
        }).ToList();
        return new SavedHistory(
            (string?)document["game"] ?? "",
            poolId,
            new AccountInfo((string?)account?["uid"] ?? "", (string?)account?["server"], (string?)account?["source"] ?? "live_capture"),
            rows);
    }

    private static string Safe(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(text.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }
}
