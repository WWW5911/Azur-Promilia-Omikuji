namespace AzurPromilia;

/// <summary>
/// The traditional names of banners, characters and anima a client shows in simplified Chinese, as the Japanese
/// client does under a simplified fan translation, which traditional Chinese players use. Records keep the
/// traditional name, so the history joins the same mapping tables and saved records and reads as the
/// traditional client would show it. Names written the same in both scripts, such as 源千代 or 花之舞, are not
/// listed.
/// </summary>
/// <remarks>
/// From the simplified 蓝色星原：旅谣 wiki on biligame (December 2026), paired with the traditional client's
/// names where a capture shows them and by character otherwise. A name missing here is kept as the game shows
/// it, so a new reward still counts before anyone lists it.
/// </remarks>
internal static class SimplifiedNames
{
    private static readonly Dictionary<string, string> Traditional = Load();

    /// <summary>The traditional name for a simplified one, or the name itself when it is not listed.</summary>
    public static string ToTraditional(string name) => Traditional.GetValueOrDefault(name, name);

    public static int Count => Traditional.Count;

    private static Dictionary<string, string> Load()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = typeof(SimplifiedNames).Assembly.GetManifestResourceStream("names.zh-hans.csv");
        if (stream is null)
        {
            return names;
        }
        using var reader = new StreamReader(stream);
        // kind,zh-hant,zh-hans; no name holds a comma, so a plain split reads it.
        foreach (var line in reader.ReadToEnd().Split('\n').Skip(1))
        {
            var cells = line.TrimEnd('\r').Split(',');
            if (cells.Length >= 3 && cells[1].Length > 0 && cells[2].Length > 0)
            {
                names[cells[2]] = cells[1];
            }
        }
        return names;
    }
}
