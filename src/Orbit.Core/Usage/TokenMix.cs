namespace Orbit.Core.Usage;

/// <summary>Token counts split by how each kind is billed.</summary>
public record struct TokenMix(double Input, double Cached, double Write, double Output)
{
    public readonly double Total => Input + Cached + Write + Output;

    public void Add(TokenMix other)
    {
        Input += other.Input;
        Cached += other.Cached;
        Write += other.Write;
        Output += other.Output;
    }

    public static TokenMix operator +(TokenMix a, TokenMix b) =>
        new(a.Input + b.Input, a.Cached + b.Cached, a.Write + b.Write, a.Output + b.Output);
}

/// <summary>
/// Reference API prices in USD per million tokens, standard tier, as of 18 Dec 2026.
/// These are comparison scenarios for local history, not what a subscription costs.
/// </summary>
public enum TokenRate { Astra, Sol, Sonnet, Opus }

public static class TokenRates
{
    public static string Name(this TokenRate rate) => rate switch
    {
        TokenRate.Astra => "GPT-6.3 Astra",
        TokenRate.Sol => "GPT-6.2 Sol",
        TokenRate.Sonnet => "Sonnet 5.5",
        _ => "Opus 5.5",
    };

    public static (double Input, double Cached, double Write, double Output) Prices(this TokenRate rate) => rate switch
    {
        TokenRate.Astra => (8, 0.40, 10, 40),
        TokenRate.Sol => (2, 0.10, 2.50, 10),
        TokenRate.Sonnet => (2, 0.10, 2.50, 10),
        _ => (4, 0.20, 5, 20),
    };

    public static double Cost(this TokenRate rate, TokenMix mix)
    {
        var p = rate.Prices();
        return (mix.Input * p.Input + mix.Cached * p.Cached + mix.Write * p.Write + mix.Output * p.Output) / 1_000_000;
    }

    public static bool IsOpenAI(this TokenRate rate) => rate is TokenRate.Astra or TokenRate.Sol;
}
