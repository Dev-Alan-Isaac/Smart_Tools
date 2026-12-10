using System.Globalization;

namespace Smart_Tools.WPF.Models
{
    public enum AngleUnit { Degrees, Radians }

    public enum CalcError { None, Empty, Syntax, DivideByZero, Domain, Overflow, NoVariable }

    public readonly record struct CalcResult(double Value, CalcError Error)
    {
        public bool Ok => Error == CalcError.None;
    }

    /// <summary>
    /// The maths of the Scientific Calculator: an expression parser and evaluator. No WPF, no I/O.
    /// Handles + - * / ^ ( ), % (divide by 100), ! (factorial), implicit multiplication (2pi, 3(4+1)),
    /// constants (pi, e, tau, ans), one variable (x) and the functions listed in <see cref="Functions"/>.
    /// Results are rounded to 12 significant digits, so sin(180) in degrees is exactly 0, not 1.2E-16.
    /// </summary>
    public static class ScientificMath
    {
        public static readonly string[] Functions =
        {
            "sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh", "sqrt", "cbrt", "ln", "log", "log2", "exp",
            "abs", "floor", "ceil", "round", "fact", "ncr", "npr", "mod", "pow", "root", "atan2", "min", "max",
        };

        public static CalcResult Evaluate(string? text, AngleUnit unit = AngleUnit.Degrees, double ans = 0, double? x = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return new CalcResult(0, CalcError.Empty);
            try
            {
                var p = new Parser(Normalize(text), unit, ans, x);
                double v = p.ParseAll();
                if (double.IsNaN(v)) return new CalcResult(0, CalcError.Domain);
                if (double.IsInfinity(v)) return new CalcResult(0, CalcError.Overflow);
                return new CalcResult(RoundSignificant(v), CalcError.None);
            }
            catch (CalcException ex) { return new CalcResult(0, ex.Error); }
        }

        /// <summary>The characters the real keyboard may type: numbers, operators and the variable x.
        /// Function names and constants come from the on-screen keys.</summary>
        public static bool IsTypable(char c) => char.IsAsciiDigit(c) || "+-*/^%!().,=xX ×÷−π√".IndexOf(c) >= 0;

        /// <summary>True for "x = ...": <paramref name="value"/> is then the part after the equals sign (may be empty).</summary>
        public static bool TryAssignment(string? text, out string value)
        {
            value = "";
            string s = (text ?? "").TrimStart();
            if (s.Length == 0 || char.ToLowerInvariant(s[0]) != 'x') return false;
            s = s[1..].TrimStart();
            if (s.Length == 0 || s[0] != '=') return false;
            value = s[1..].Trim();
            return true;
        }

        /// <summary>Pasted text is taken only if every word in it is x, a constant or a function the calculator knows.</summary>
        public static bool CanPaste(string text)
        {
            string s = Normalize(text);
            if (TryAssignment(s, out string value)) s = value;
            var r = Evaluate(s, x: 1);
            return r.Error != CalcError.Syntax;
        }

        /// <summary>Plain spellings of the symbols the buttons insert.</summary>
        public static string Normalize(string s) => s.Replace('×', '*').Replace('÷', '/').Replace('−', '-').Replace('–', '-').Replace("π", "pi").Replace("√", "sqrt").Replace(',', ',').Trim();

        public static double RoundSignificant(double v, int digits = 12)
        {
            if (v == 0 || double.IsNaN(v) || double.IsInfinity(v)) return v;
            return double.Parse(v.ToString("G" + digits, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        /// <summary>Text for the display: up to 12 significant digits, no trailing zeros, E notation only for very big or small numbers.</summary>
        public static string Format(double v)
        {
            if (v == 0) return "0";
            double a = Math.Abs(v);
            if (a >= 1e15 || a < 1e-9) return v.ToString("0.###########E+0", CultureInfo.InvariantCulture);
            return v.ToString("0.############", CultureInfo.InvariantCulture);
        }

        private sealed class CalcException : Exception
        {
            public CalcError Error { get; }
            public CalcException(CalcError e) : base(e.ToString()) => Error = e;
        }

        private sealed class Parser
        {
            private readonly string _s;
            private readonly AngleUnit _unit;
            private readonly double _ans;
            private readonly double? _x;
            private int _i;

            public Parser(string s, AngleUnit unit, double ans, double? x) { _s = s; _unit = unit; _ans = ans; _x = x; }

            public double ParseAll()
            {
                double v = Expr();
                Skip();
                if (_i < _s.Length) throw new CalcException(CalcError.Syntax);
                return v;
            }

            private void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
            private bool Peek(char c) { Skip(); return _i < _s.Length && _s[_i] == c; }
            private bool Eat(char c) { if (Peek(c)) { _i++; return true; } return false; }

            private double Expr()
            {
                double v = Term();
                while (true)
                {
                    if (Eat('+')) v += Term();
                    else if (Eat('-')) v -= Term();
                    else return v;
                }
            }

            private bool StartsOperand()
            {
                Skip();
                if (_i >= _s.Length) return false;
                char c = _s[_i];
                return char.IsLetter(c) || c == '(' || c == '.' || char.IsDigit(c);
            }

            private double Term()
            {
                double v = Unary();
                while (true)
                {
                    if (Eat('*')) v *= Unary();
                    else if (Eat('/'))
                    {
                        double d = Unary();
                        if (d == 0) throw new CalcException(CalcError.DivideByZero);
                        v /= d;
                    }
                    else if (StartsOperand()) v *= Unary();   // 2pi, 3(4+1), (1)(2)
                    else return v;
                }
            }

            private double Unary()
            {
                if (Eat('-')) return -Unary();
                if (Eat('+')) return Unary();
                return Power();
            }

            private double Power()
            {
                double b = Postfix();
                if (Eat('^'))
                {
                    double e = Unary();   // right-associative, and 2^-3 works
                    return Pow(b, e);
                }
                return b;
            }

            private static double Pow(double b, double e)
            {
                if (b == 0 && e < 0) throw new CalcException(CalcError.DivideByZero);
                double r = Math.Pow(b, e);
                if (double.IsNaN(r)) throw new CalcException(CalcError.Domain);
                return r;
            }

            private double Postfix()
            {
                double v = Primary();
                while (true)
                {
                    if (Eat('!')) v = Factorial(v);
                    else if (Eat('%')) v /= 100;
                    else return v;
                }
            }

            private static double Factorial(double v)
            {
                if (v < 0 || Math.Abs(v - Math.Round(v)) > 1e-9) throw new CalcException(CalcError.Domain);
                int n = (int)Math.Round(v);
                if (n > 170) throw new CalcException(CalcError.Overflow);
                double r = 1;
                for (int k = 2; k <= n; k++) r *= k;
                return r;
            }

            private double Primary()
            {
                Skip();
                if (_i >= _s.Length) throw new CalcException(CalcError.Syntax);
                char c = _s[_i];
                if (c == '(')
                {
                    _i++;
                    double v = Expr();
                    if (!Eat(')')) throw new CalcException(CalcError.Syntax);
                    return v;
                }
                if (char.IsDigit(c) || c == '.') return Number();
                // x is taken alone, so "xpi" and "xx" multiply
                if (c is 'x' or 'X') { _i++; return _x ?? throw new CalcException(CalcError.NoVariable); }
                if (char.IsLetter(c)) return Name();
                throw new CalcException(CalcError.Syntax);
            }

            private double Number()
            {
                int start = _i;
                while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                // an exponent, but only when digits follow (so "2e" stays 2 times e)
                if (_i < _s.Length && (_s[_i] == 'E' || _s[_i] == 'e'))
                {
                    int j = _i + 1;
                    if (j < _s.Length && (_s[j] == '+' || _s[j] == '-')) j++;
                    if (j < _s.Length && char.IsDigit(_s[j]))
                    {
                        while (j < _s.Length && char.IsDigit(_s[j])) j++;
                        _i = j;
                    }
                }
                if (!double.TryParse(_s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    throw new CalcException(CalcError.Syntax);
                return v;
            }

            private double Name()
            {
                int start = _i;
                while (_i < _s.Length && (char.IsLetter(_s[_i]) || (char.IsDigit(_s[_i]) && _i > start))) _i++;
                string name = _s[start.._i].ToLowerInvariant();
                // "pix" is pi times x: give the x back
                if (name.Length > 1 && name[^1] == 'x' && name[..^1] is "pi" or "e" or "tau" or "ans") { _i--; name = name[..^1]; }
                switch (name)
                {
                    case "pi": return Math.PI;
                    case "e": return Math.E;
                    case "tau": return Math.Tau;
                    case "ans": return _ans;
                }
                if (Array.IndexOf(Functions, name) < 0) throw new CalcException(CalcError.Syntax);
                if (!Eat('(')) throw new CalcException(CalcError.Syntax);
                var args = new List<double> { Expr() };
                while (Eat(',') || Eat(';')) args.Add(Expr());
                if (!Eat(')')) throw new CalcException(CalcError.Syntax);
                return Call(name, args);
            }

            /// <summary>sin(pi) is 1.2E-16 in floating point; anything that small from a trig function is a zero.</summary>
            private static double Dust(double v) => Math.Abs(v) < 1e-14 ? 0 : v;

            private double ToRad(double v) => _unit == AngleUnit.Degrees ? v * Math.PI / 180 : v;
            private double FromRad(double v) => _unit == AngleUnit.Degrees ? v * 180 / Math.PI : v;

            private double Call(string name, List<double> a)
            {
                int need = name switch { "ncr" or "npr" or "mod" or "pow" or "root" or "atan2" => 2, "min" or "max" => -1, _ => 1 };
                if (need > 0 && a.Count != need) throw new CalcException(CalcError.Syntax);
                double x = a[0];
                switch (name)
                {
                    case "sin": return Dust(Math.Sin(ToRad(x)));
                    case "cos": return Dust(Math.Cos(ToRad(x)));
                    case "tan":
                        {
                            double r = ToRad(x);
                            if (Math.Abs(Math.Cos(r)) < 1e-12) throw new CalcException(CalcError.Domain);
                            return Dust(Math.Tan(r));
                        }
                    case "asin": if (x < -1 || x > 1) throw new CalcException(CalcError.Domain); return FromRad(Math.Asin(x));
                    case "acos": if (x < -1 || x > 1) throw new CalcException(CalcError.Domain); return FromRad(Math.Acos(x));
                    case "atan": return FromRad(Math.Atan(x));
                    case "atan2": return FromRad(Math.Atan2(x, a[1]));
                    case "sinh": return Math.Sinh(x);
                    case "cosh": return Math.Cosh(x);
                    case "tanh": return Math.Tanh(x);
                    case "sqrt": if (x < 0) throw new CalcException(CalcError.Domain); return Math.Sqrt(x);
                    case "cbrt": return Math.Cbrt(x);
                    case "ln": if (x <= 0) throw new CalcException(CalcError.Domain); return Math.Log(x);
                    case "log": if (x <= 0) throw new CalcException(CalcError.Domain); return Math.Log10(x);
                    case "log2": if (x <= 0) throw new CalcException(CalcError.Domain); return Math.Log2(x);
                    case "exp": return Math.Exp(x);
                    case "abs": return Math.Abs(x);
                    case "floor": return Math.Floor(x);
                    case "ceil": return Math.Ceiling(x);
                    case "round": return Math.Round(x, MidpointRounding.AwayFromZero);
                    case "fact": return Factorial(x);
                    case "pow": return Pow(x, a[1]);
                    case "root":   // root(x, n) = the n-th root of x
                        if (a[1] == 0) throw new CalcException(CalcError.DivideByZero);
                        if (x < 0 && Math.Abs(a[1] % 2) != 1) throw new CalcException(CalcError.Domain);
                        return x < 0 ? -Math.Pow(-x, 1 / a[1]) : Math.Pow(x, 1 / a[1]);
                    case "mod":
                        if (a[1] == 0) throw new CalcException(CalcError.DivideByZero);
                        return x - a[1] * Math.Floor(x / a[1]);
                    case "ncr":
                    case "npr":
                        {
                            double n = x, k = a[1];
                            if (n < 0 || k < 0 || k > n || n != Math.Floor(n) || k != Math.Floor(k)) throw new CalcException(CalcError.Domain);
                            if (n > 170) throw new CalcException(CalcError.Overflow);
                            double perm = 1;
                            for (double t = 0; t < k; t++) perm *= n - t;
                            return name == "npr" ? perm : perm / Factorial(k);
                        }
                    case "min": return a.Min();
                    case "max": return a.Max();
                }
                throw new CalcException(CalcError.Syntax);
            }
        }
    }
}
