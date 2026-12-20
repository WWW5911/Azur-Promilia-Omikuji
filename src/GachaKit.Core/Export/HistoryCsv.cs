using System.Globalization;
using GachaKit.Csv;
using GachaKit.Localization;
using GachaKit.Model;

namespace GachaKit.Export;

/// <summary>
/// Writes history for spreadsheets, without the account's UID. Headers stay fixed in every interface
/// language so formulas keep working.
/// </summary>
public static class HistoryCsv
{
    private const char FormulaGuard = '\'';

    public static readonly string[] Headers = ["pool", "event", "event_id", "time", "reward", "reward_id", "rank", "type", "quantity", "category", "counts_as_pull"];

    /// <param name="nameOf">How to show a reward.</param>
    /// <param name="eventName">How to show an event, when it has a name.</param>
    public static string ToText(IEnumerable<PoolHistory> histories, Func<PullRow, string> nameOf, Func<string, string?> eventName)
    {
        var L = UiText.Current;
        var table = new CsvTable(Headers);
        foreach (var history in histories)
        {
            foreach (var row in history.Rows)
            {
                var fields = new[]
                {
                    L[history.Pool.LabelKey],
                    row.EventId is { } id ? eventName(id) ?? "" : "",
                    row.EventId ?? "",
                    row.Timestamp,
                    nameOf(row),
                    row.RewardId,
                    row.Rank ?? "",
                    row.RewardType,
                    row.Quantity?.ToString(CultureInfo.InvariantCulture) ?? "",
                    L[$"category.{row.CategoryId}"],
                    row.CountsAsPull ? "1" : "0",
                };
                table.Rows.Add(new CsvRow(0, Headers.Zip(fields, (header, field) => (header, Guard(field))).ToDictionary(pair => pair.header, pair => pair.Item2)));
            }
        }
        return table.ToText();
    }

    /// <summary>Reward text can be anything, and Excel runs a cell that starts like a formula when the file opens.</summary>
    internal static string Guard(string field) =>
        field.Length > 0 && field[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? FormulaGuard + field : field;
}
