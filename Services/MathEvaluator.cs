using System.Globalization;
using System.Text.RegularExpressions;

namespace SearchFlow.Services;

public static class MathEvaluator
{
    private static readonly Regex UnitRegex = new(
        @"^\s*([+-]?\d+(?:[.,]\d+)?)\s*([a-zA-Z°]+)\s+(?:in|to|zu|nach)\s+([a-zA-Z°]+)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ValidMathChars = new(
        @"^[\d\s\+\-\*/\^%\(\)\.,a-zA-Z]+$",
        RegexOptions.Compiled);

    private static readonly CultureInfo DeCulture = CultureInfo.GetCultureInfo("de-DE");

    public static bool TryEvaluate(string input, out string formattedResult, out string label)
    {
        formattedResult = string.Empty;
        label = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
            return false;

        // 1. Offline Unit Converter (e.g. "100 km in mi", "25 c in f", "2048 mb in gb")
        var unitMatch = UnitRegex.Match(input);
        if (unitMatch.Success)
        {
            var rawVal = unitMatch.Groups[1].Value.Replace(',', '.');
            if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                string from = unitMatch.Groups[2].Value.ToLowerInvariant().TrimEnd('°');
                string to = unitMatch.Groups[3].Value.ToLowerInvariant().TrimEnd('°');
                if (TryConvertUnit(val, from, to, out double converted, out string targetUnit))
                {
                    formattedResult = FormatNumber(converted) + " " + targetUnit;
                    label = $"{FormatNumber(val)} {from} → {targetUnit}";
                    return true;
                }
            }
        }

        // 2. Recursive-descent Math Evaluator
        if (!ValidMathChars.IsMatch(input))
            return false;

        // Require at least one operator or known math function/constant so normal words aren't parsed
        bool hasMathSignal = input.Any(c => c is '+' or '-' or '*' or '/' or '^' or '%')
                             || input.Contains("sqrt(", StringComparison.OrdinalIgnoreCase)
                             || input.Contains("abs(", StringComparison.OrdinalIgnoreCase);
        if (!hasMathSignal)
            return false;

        // Avoid treating paths/filenames with hyphens like "my-app" or "file-1" as subtraction
        if (input.Any(char.IsLetter))
        {
            var stripped = Regex.Replace(input, @"\b(sqrt|abs|pi)\b", string.Empty, RegexOptions.IgnoreCase);
            if (stripped.Any(char.IsLetter))
                return false;
        }

        try
        {
            var expr = input.Replace(',', '.').Replace(" ", string.Empty);
            // Convert trailing percent e.g. 200*15% -> 200*(15/100)
            expr = Regex.Replace(expr, @"(\d+(?:\.\d+)?)%", "($1/100)");

            var parser = new Parser(expr);
            double result = parser.ParseExpression();
            if (!parser.IsAtEnd || double.IsNaN(result) || double.IsInfinity(result))
                return false;

            formattedResult = FormatNumber(result);
            label = $"{input.Trim()} =";
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatNumber(double d)
    {
        if (Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15)
            return ((long)Math.Round(d)).ToString("N0", DeCulture);

        return d.ToString("0.####", DeCulture);
    }

    private static bool TryConvertUnit(double val, string from, string to, out double result, out string displayUnit)
    {
        result = 0;
        displayUnit = to;

        // Temperature
        if (from == "c" && to == "f") { result = val * 9.0 / 5.0 + 32.0; displayUnit = "°F"; return true; }
        if (from == "f" && to == "c") { result = (val - 32.0) * 5.0 / 9.0; displayUnit = "°C"; return true; }
        if (from == "c" && to == "k") { result = val + 273.15; displayUnit = "K"; return true; }
        if (from == "k" && to == "c") { result = val - 273.15; displayUnit = "°C"; return true; }

        // Length (to meters)
        var lengthFactors = new Dictionary<string, double>
        {
            ["mm"] = 0.001, ["cm"] = 0.01, ["m"] = 1.0, ["km"] = 1000.0,
            ["in"] = 0.0254, ["inch"] = 0.0254, ["zoll"] = 0.0254,
            ["ft"] = 0.3048, ["yd"] = 0.9144, ["mi"] = 1609.344
        };
        if (lengthFactors.TryGetValue(from, out double lf) && lengthFactors.TryGetValue(to, out double lt))
        {
            result = val * lf / lt;
            displayUnit = to;
            return true;
        }

        // Weight (to grams)
        var weightFactors = new Dictionary<string, double>
        {
            ["mg"] = 0.001, ["g"] = 1.0, ["kg"] = 1000.0, ["t"] = 1_000_000.0,
            ["oz"] = 28.349523125, ["lb"] = 453.59237, ["lbs"] = 453.59237
        };
        if (weightFactors.TryGetValue(from, out double wf) && weightFactors.TryGetValue(to, out double wt))
        {
            result = val * wf / wt;
            displayUnit = to;
            return true;
        }

        // Data size (binary 1024-based, to bytes)
        var dataFactors = new Dictionary<string, double>
        {
            ["b"] = 1.0,
            ["kb"] = 1024.0,
            ["mb"] = 1024.0 * 1024.0,
            ["gb"] = 1024.0 * 1024.0 * 1024.0,
            ["tb"] = 1024.0 * 1024.0 * 1024.0 * 1024.0
        };
        if (dataFactors.TryGetValue(from, out double df) && dataFactors.TryGetValue(to, out double dt))
        {
            result = val * df / dt;
            displayUnit = to.ToUpperInvariant();
            return true;
        }

        return false;
    }

    private sealed class Parser(string text)
    {
        private int _pos;

        public bool IsAtEnd => _pos >= text.Length;

        public double ParseExpression()
        {
            double left = ParseTerm();
            while (_pos < text.Length)
            {
                char op = text[_pos];
                if (op is '+' or '-')
                {
                    _pos++;
                    double right = ParseTerm();
                    left = op == '+' ? left + right : left - right;
                }
                else break;
            }
            return left;
        }

        private double ParseTerm()
        {
            double left = ParsePower();
            while (_pos < text.Length)
            {
                char op = text[_pos];
                if (op is '*' or '/')
                {
                    _pos++;
                    double right = ParsePower();
                    left = op == '*' ? left * right : left / right;
                }
                else break;
            }
            return left;
        }

        private double ParsePower()
        {
            double left = ParseUnary();
            if (_pos < text.Length && text[_pos] == '^')
            {
                _pos++;
                double right = ParsePower();
                return Math.Pow(left, right);
            }
            return left;
        }

        private double ParseUnary()
        {
            if (_pos < text.Length && text[_pos] == '+') { _pos++; return ParseUnary(); }
            if (_pos < text.Length && text[_pos] == '-') { _pos++; return -ParseUnary(); }
            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            if (_pos < text.Length && text[_pos] == '(')
            {
                _pos++;
                double inner = ParseExpression();
                if (_pos >= text.Length || text[_pos] != ')')
                    throw new FormatException("Missing ')'");
                _pos++;
                return inner;
            }

            if (_pos < text.Length && char.IsLetter(text[_pos]))
            {
                int start = _pos;
                while (_pos < text.Length && char.IsLetter(text[_pos])) _pos++;
                string ident = text[start.._pos].ToLowerInvariant();
                if (ident == "pi") return Math.PI;
                if (ident is "sqrt" or "abs" && _pos < text.Length && text[_pos] == '(')
                {
                    _pos++;
                    double arg = ParseExpression();
                    if (_pos >= text.Length || text[_pos] != ')')
                        throw new FormatException("Missing ')'");
                    _pos++;
                    return ident == "sqrt" ? Math.Sqrt(arg) : Math.Abs(arg);
                }
                throw new FormatException($"Unknown identifier: {ident}");
            }

            int numStart = _pos;
            while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.')) _pos++;
            if (_pos == numStart)
                throw new FormatException("Expected number");

            return double.Parse(text[numStart.._pos], NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
