using System.Globalization;

namespace SimpleNetAgent.Agents;

/// <summary>Evaluates + - * / ^ and parentheses. Models are unreliable at arithmetic, so they call this.</summary>
public static class Calculator
{
    private const int MaxDepth = 100;

    public static double Evaluate(string expression)
    {
        var parser = new Parser(expression);
        var value = parser.Sum(0);
        parser.ExpectEnd();
        return value;
    }

    private sealed class Parser(string text)
    {
        private int _at;

        public double Sum(int depth)
        {
            var value = Product(depth);
            while (true)
            {
                if (Take('+')) value += Product(depth);
                else if (Take('-')) value -= Product(depth);
                else return value;
            }
        }

        private double Product(int depth)
        {
            var value = Signed(depth);
            while (true)
            {
                if (Take('*')) value *= Signed(depth);
                else if (Take('/')) value /= Signed(depth);
                else return value;
            }
        }

        // The sign binds looser than ^, so -2^2 is -4.
        private double Signed(int depth)
        {
            if (depth > MaxDepth) throw new FormatException("Expression is nested too deeply.");
            if (Take('-')) return -Signed(depth + 1);
            if (Take('+')) return Signed(depth + 1);
            var value = Atom(depth);
            return Take('^') ? Math.Pow(value, Signed(depth + 1)) : value;
        }

        private double Atom(int depth)
        {
            if (Take('('))
            {
                var value = Sum(depth + 1);
                return Take(')') ? value : throw Unexpected();
            }
            var start = _at;
            while (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] == '.')) _at++;
            return double.TryParse(text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw Unexpected();
        }

        private bool Take(char c)
        {
            SkipSpaces();
            if (_at >= text.Length || text[_at] != c) return false;
            _at++;
            SkipSpaces();
            return true;
        }

        private void SkipSpaces()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++;
        }

        public void ExpectEnd()
        {
            SkipSpaces();
            if (_at < text.Length) throw Unexpected();
        }

        private FormatException Unexpected() => new($"Cannot read the expression at position {_at + 1}.");
    }
}
