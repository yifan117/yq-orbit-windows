using System.Globalization;

namespace Orbit.Core.Usage;

public enum UsageProvider { Combined, ChatGPT, Claude }

public enum UsagePeriod { Today, Week, Month }

public readonly record struct UsageReading(double Tokens, double Usd);

public static class UsagePeriods
{
    public static string Label(this UsagePeriod period) => period switch
    {
        UsagePeriod.Today => "Today",
        UsagePeriod.Week => "This week",
        _ => "This month",
    };

    /// <summary>First day of the period containing <paramref name="today"/>. Weeks start on Monday (ISO 8601).</summary>
    public static DateOnly Start(this UsagePeriod period, DateOnly today) => period switch
    {
        UsagePeriod.Today => today,
        UsagePeriod.Week => today.AddDays(-(((int)today.DayOfWeek + 6) % 7)),
        _ => new DateOnly(today.Year, today.Month, 1),
    };

    /// <summary>
    /// Prices each provider separately before adding them. A provider with no
    /// recorded days in the period stays absent instead of reading as zero.
    /// </summary>
    public static UsageReading? Reading(this UsagePeriod period, DateOnly today, TokenHistory history,
        TokenRate openAI, TokenRate anthropic, UsageProvider provider = UsageProvider.Combined)
    {
        var first = period.Start(today);
        TokenMix? Sum(Dictionary<DateOnly, TokenMix> days)
        {
            TokenMix total = default;
            var found = false;
            foreach (var (day, mix) in days)
            {
                if (day < first || day > today) continue;
                total.Add(mix);
                found = true;
            }
            return found ? total : null;
        }

        UsageReading? chatGPT = Sum(history.CodexDays) is { } c ? new(c.Total, openAI.Cost(c)) : null;
        UsageReading? claude = Sum(history.ClaudeDays) is { } a ? new(a.Total, anthropic.Cost(a)) : null;
        return provider switch
        {
            UsageProvider.ChatGPT => chatGPT,
            UsageProvider.Claude => claude,
            _ when chatGPT is { } x && claude is { } y => new UsageReading(x.Tokens + y.Tokens, x.Usd + y.Usd),
            _ => chatGPT ?? claude,
        };
    }

    /// <summary>Daily totals for the last <paramref name="days"/> days, oldest first, for the chart.</summary>
    public static List<(DateOnly Day, double Codex, double Claude)> Daily(TokenHistory history, DateOnly today, int days = 14)
    {
        var rows = new List<(DateOnly, double, double)>(days);
        for (var i = days - 1; i >= 0; i--)
        {
            var day = today.AddDays(-i);
            rows.Add((day, history.CodexDays.GetValueOrDefault(day).Total, history.ClaudeDays.GetValueOrDefault(day).Total));
        }
        return rows;
    }

    public static string Tokens(double count) => count switch
    {
        >= 1e9 => (count / 1e9).ToString("0.##", CultureInfo.InvariantCulture) + "B",
        >= 1e6 => (count / 1e6).ToString("0.##", CultureInfo.InvariantCulture) + "M",
        >= 1e3 => (count / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => count.ToString("0", CultureInfo.InvariantCulture),
    };

    public static string Usd(double value) =>
        "US$" + value.ToString(value < 10 ? "0.00" : "#,0", CultureInfo.InvariantCulture);
}
