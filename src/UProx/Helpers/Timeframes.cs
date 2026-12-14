using UProx.Core.Models;

namespace UProx.Helpers;

public sealed record TimeframeOption(RrdTimeframe Value, string Text)
{
    public override string ToString() => Text;

    public static IReadOnlyList<TimeframeOption> All => new[]
    {
        new TimeframeOption(RrdTimeframe.Hour, L.T("Час", "Hour")),
        new TimeframeOption(RrdTimeframe.Day, L.T("Сутки", "Day")),
        new TimeframeOption(RrdTimeframe.Week, L.T("Неделя", "Week")),
        new TimeframeOption(RrdTimeframe.Month, L.T("Месяц", "Month")),
        new TimeframeOption(RrdTimeframe.Year, L.T("Год", "Year")),
    };
}

public static class ChartFormat
{
    public static string Percent(double v) => $"{v:0.#} %";
    public static string Bytes(double v) => Fmt.Bytes(v);
    public static string Rate(double v) => Fmt.Rate(v);
    public static string Number(double v) => v.ToString("0.##");
}
