using System.Globalization;
using System.Numerics;

namespace Smart_Tools.WPF.Models
{
    public enum BitOp { And, Or, Xor, Not, ShiftLeft, ShiftRight, RotateLeft, RotateRight, Add, Subtract, Multiply, Divide, Modulo }

    /// <summary>
    /// The maths of the programmer calculator, with no WPF. A value is kept as raw bits in a word of 8, 16, 32 or 64 bits; the signed
    /// reading is only how those bits are shown. Every operation wraps inside the word, like the CPU does.
    /// </summary>
    public static class ProgrammerMath
    {
        public static readonly int[] WordSizes = { 8, 16, 32, 64 };

        public static ulong Mask(int bits) => bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;

        public static ulong Wrap(ulong value, int bits) => value & Mask(bits);

        /// <summary>The value as a signed number in a word of this size (two's complement).</summary>
        public static long Signed(ulong value, int bits)
        {
            value = Wrap(value, bits);
            if (bits >= 64) return unchecked((long)value);
            ulong sign = 1UL << (bits - 1);
            return (value & sign) != 0 ? unchecked((long)value) - (1L << bits) : (long)value;
        }

        /// <summary>Reads text in the given base (2, 8, 10, 16); spaces, underscores, 0x / 0b prefixes and a leading minus are accepted. Null when it is not a number or does not fit the word.</summary>
        public static ulong? Parse(string text, int radix, int bits)
        {
            if (radix is not (2 or 8 or 10 or 16)) return null;
            string s = (text ?? "").Trim().Replace("_", "").Replace(" ", "");
            bool negative = s.StartsWith('-');
            if (negative) s = s[1..];
            if (radix == 16 && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            if (radix == 2 && s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            if (s.Length == 0) return null;

            BigInteger value = BigInteger.Zero;
            foreach (char c in s)
            {
                int d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : 99;
                if (d >= radix) return null;
                value = value * radix + d;
                if (value > ulong.MaxValue) return null;
            }

            if (negative)
            {
                if (value > (BigInteger.One << (bits - 1))) return null;   // beyond the most negative number of the word
                return Wrap(unchecked(0UL - (ulong)value), bits);
            }
            if (value > Mask(bits)) return null;
            return (ulong)value;
        }

        /// <summary>Reads a number typed for an operand: 0x.. is hex, 0b.. binary, anything else decimal.</summary>
        public static ulong? ParseAuto(string text, int bits)
        {
            string s = (text ?? "").Trim();
            string body = s.StartsWith('-') ? s[1..] : s;
            if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Parse(s, 16, bits);
            if (body.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) return Parse(s, 2, bits);
            return Parse(s, 10, bits);
        }

        /// <summary>The value written in a base: hex and binary in groups, decimal signed or not.</summary>
        public static string Format(ulong value, int radix, int bits, bool signed)
        {
            value = Wrap(value, bits);
            switch (radix)
            {
                case 10: return signed ? Signed(value, bits).ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
                case 16: return Group(value.ToString("X", CultureInfo.InvariantCulture).PadLeft(bits / 4, '0'), 4);
                case 8: return Convert.ToString(unchecked((long)value), 8);
                default: return Group(Convert.ToString(unchecked((long)value), 2).PadLeft(bits, '0'), 4);
            }
        }

        private static string Group(string digits, int size)
        {
            var parts = new List<string>();
            for (int i = 0; i < digits.Length; i += size) parts.Add(digits.Substring(i, Math.Min(size, digits.Length - i)));
            return string.Join(' ', parts);
        }

        public static bool GetBit(ulong value, int index) => ((value >> index) & 1UL) != 0;

        public static ulong SetBit(ulong value, int index, bool on, int bits) =>
            Wrap(on ? value | (1UL << index) : value & ~(1UL << index), bits);

        public static int PopCount(ulong value, int bits) => BitOperations.PopCount(Wrap(value, bits));

        /// <summary>Applies an operation. For shifts and rotates <paramref name="b"/> is the count. Null for a division by zero.</summary>
        public static ulong? Apply(BitOp op, ulong a, ulong b, int bits, bool signed)
        {
            a = Wrap(a, bits); b = Wrap(b, bits);
            int count = (int)Math.Min(b, 255UL);
            switch (op)
            {
                case BitOp.And: return a & b;
                case BitOp.Or: return a | b;
                case BitOp.Xor: return a ^ b;
                case BitOp.Not: return Wrap(~a, bits);
                case BitOp.ShiftLeft: return count >= bits ? 0 : Wrap(a << count, bits);
                case BitOp.ShiftRight:
                    if (signed)   // arithmetic: the sign bit is copied in
                    {
                        long sv = Signed(a, bits);
                        return Wrap(unchecked((ulong)(count >= 64 ? (sv < 0 ? -1L : 0L) : sv >> count)), bits);
                    }
                    return count >= bits ? 0 : a >> count;
                case BitOp.RotateLeft:
                    count %= bits;
                    return count == 0 ? a : Wrap((a << count) | (a >> (bits - count)), bits);
                case BitOp.RotateRight:
                    count %= bits;
                    return count == 0 ? a : Wrap((a >> count) | (a << (bits - count)), bits);
                case BitOp.Add: return Wrap(unchecked(a + b), bits);
                case BitOp.Subtract: return Wrap(unchecked(a - b), bits);
                case BitOp.Multiply: return Wrap(unchecked(a * b), bits);
                case BitOp.Divide:
                case BitOp.Modulo:
                    if (b == 0) return null;
                    if (signed)
                    {
                        long x = Signed(a, bits), y = Signed(b, bits);
                        if (y == -1) return op == BitOp.Divide ? Wrap(unchecked((ulong)(-x)), bits) : 0;   // avoids long.MinValue / -1
                        return Wrap(unchecked((ulong)(op == BitOp.Divide ? x / y : x % y)), bits);
                    }
                    return op == BitOp.Divide ? a / b : a % b;
                default: return null;
            }
        }
    }
}
