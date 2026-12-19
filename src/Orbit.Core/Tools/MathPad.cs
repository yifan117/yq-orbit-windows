using System.Globalization;

namespace Orbit.Core.Tools;

/// <summary>
/// A line-by-line calculator with variables, percentages and unit conversion.
/// A deliberately small grammar: nothing typed reaches an evaluator or script engine.
/// </summary>
public static class MathPad
{
    public sealed record Answer(int Line, string Text, bool Error);

    private sealed class Problem(string message) : Exception(message);

    public const int MaxBytes = 8192;
    public const int MaxLines = 100;

    public static readonly IReadOnlyDictionary<string, (string Family, decimal Scale)> Units =
        new Dictionary<string, (string, decimal)>
        {
            ["mm"] = ("length", 0.001m), ["cm"] = ("length", 0.01m), ["m"] = ("length", 1m),
            ["km"] = ("length", 1000m), ["mi"] = ("length", 1609.344m), ["ft"] = ("length", 0.3048m),
            ["in"] = ("length", 0.0254m), ["yd"] = ("length", 0.9144m),
            ["g"] = ("mass", 1m), ["kg"] = ("mass", 1000m), ["lb"] = ("mass", 453.59237m),
            ["oz"] = ("mass", 28.349523125m), ["ms"] = ("time", 0.001m), ["s"] = ("time", 1m),
            ["min"] = ("time", 60m), ["h"] = ("time", 3600m), ["day"] = ("time", 86400m),
            ["ml"] = ("volume", 1m), ["l"] = ("volume", 1000m),
        };

    public static string Format(decimal value)
    {
        var rounded = Math.Round(value, 10, MidpointRounding.AwayFromZero);
        if (rounded == 0) rounded = value;
        return rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    public static List<Answer> Evaluate(string text)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes) return [new Answer(1, "Limit 8 KiB", true)];
        var rows = text.Replace("\r\n", "\n").Split('\n');
        if (rows.Length > MaxLines) return [new Answer(1, $"Limit {MaxLines} lines", true)];

        var values = new Dictionary<string, decimal>();
        var output = new List<Answer>();
        for (var i = 0; i < rows.Length; i++)
        {
            var line = i + 1;
            var hash = rows[i].IndexOf('#');
            var source = (hash >= 0 ? rows[i][..hash] : rows[i]).Trim().ToLowerInvariant();
            if (source.Length == 0) continue;
            try
            {
                if (source.Length > 512) throw new Problem("Line too long");
                var pieces = source.Split('=');
                if (pieces.Length > 2) throw new Problem("Use one =");
                string? name = null;
                if (pieces.Length == 2)
                {
                    var key = pieces[0].Trim();
                    if (key.Length == 0 || !char.IsLetter(key[0]) || !key.All(c => char.IsLetterOrDigit(c) || c == '_') ||
                        key.StartsWith("line", StringComparison.Ordinal) || key is "ans" or "of" or "to" or "in")
                        throw new Problem("Invalid name");
                    name = key;
                    values.Remove(key);
                }
                var parser = new Parser(pieces[^1], values);
                var value = parser.Sum(0);
                var suffix = "";
                if (!parser.AtEnd)
                {
                    var from = parser.Word();
                    var operation = parser.Word();
                    var to = parser.Word();
                    if (operation is not ("in" or "to") || !parser.AtEnd ||
                        !Units.TryGetValue(from, out var a) || !Units.TryGetValue(to, out var b) || a.Family != b.Family)
                        throw new Problem("Check expression");
                    value = value * a.Scale / b.Scale;
                    suffix = " " + to;
                }
                values[$"line{line}"] = value;
                values["ans"] = value;
                if (name is not null) values[name] = value;
                output.Add(new Answer(line, Format(value) + suffix, false));
            }
            catch (Exception e) when (e is Problem or OverflowException or DivideByZeroException)
            {
                values.Remove("ans");
                output.Add(new Answer(line, e is Problem ? e.Message : e is OverflowException ? "Out of range" : "Division by zero", true));
            }
        }
        return output;
    }

    private sealed class Parser(string text, IReadOnlyDictionary<string, decimal> values)
    {
        private int _i;
        private char? Current => _i < text.Length ? text[_i] : null;

        public bool AtEnd { get { Skip(); return Current is null; } }

        private void Skip() { while (Current is { } c && char.IsWhiteSpace(c)) _i++; }

        private bool Eat(char token)
        {
            Skip();
            if (Current != token) return false;
            _i++;
            return true;
        }

        public string Word()
        {
            Skip();
            var start = _i;
            while (Current is { } c && (char.IsLetterOrDigit(c) || c == '_')) _i++;
            return text[start.._i];
        }

        public decimal Sum(int depth)
        {
            if (depth >= 32) throw new Problem("Too many brackets");
            var value = Product(depth).Number;
            while (true)
            {
                var plus = Eat('+');
                if (!plus && !Eat('-') && !Eat('−')) return value;
                var rhs = Product(depth);
                // "120 + 15%" adds 15% of 120.
                var amount = rhs.Percent ? value * rhs.Number : rhs.Number;
                value = plus ? value + amount : value - amount;
            }
        }

        private (decimal Number, bool Percent) Product(int depth)
        {
            var (number, percent) = Atom(depth);
            while (true)
            {
                var divide = Eat('/') || Eat('÷');
                if (!divide && !Eat('*') && !Eat('×'))
                {
                    var before = _i;
                    if (!percent || Word() != "of") { _i = before; break; }
                }
                var rhs = Atom(depth).Number;
                if (divide && rhs == 0) throw new Problem("Division by zero");
                number = divide ? number / rhs : number * rhs;
                percent = false;
            }
            return (number, percent);
        }

        private (decimal Number, bool Percent) Atom(int depth)
        {
            var negative = Eat('-') || Eat('−');
            if (!negative) Eat('+');
            decimal result;
            if (Eat('('))
            {
                result = Sum(depth + 1);
                if (!Eat(')')) throw new Problem("Missing )");
            }
            else if (Current is { } c && char.IsLetter(c))
            {
                if (!values.TryGetValue(Word(), out result)) throw new Problem("Unknown name");
            }
            else
            {
                Skip();
                var start = _i;
                var dots = 0;
                while (Current is { } d && (d is >= '0' and <= '9' || d == '.'))
                {
                    if (d == '.') dots++;
                    _i++;
                }
                var digits = _i - start - dots;
                if (dots > 1 || digits == 0 || digits > 28 ||
                    !decimal.TryParse(text[start.._i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result))
                    throw new Problem("Check number");
                if (Current == 'k' && (_i + 1 == text.Length || !char.IsLetter(text[_i + 1]))) { result *= 1000; _i++; }
            }
            if (negative) result = -result;
            var percent = Eat('%');
            return (percent ? result / 100 : result, percent);
        }
    }
}
