using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Paean;

// HomoKey 3.0 free, Base95, fpe. Adapted from HomoKey (see LICENSE-HomoKey.txt).
// Treat the symbol string only as data. Never evaluate it as an expression.
internal static class HomoKey
{
    const string Prefix = "PAEAN.time=";
    const int Base = 95; // Printable ASCII, including the dot and equals sign.
    const int Limit = 40; // More than enough for the prefix and five digits.
    const string Start = "#";
    static readonly Dictionary<string, SortedDictionary<char, string>> edges = new();
    static readonly Dictionary<string, BigInteger[]> ways = new();
    static readonly BigInteger[] totals = new BigInteger[Limit + 1];

    static HomoKey()
    {
        foreach (string word in new[] { "114514", "350234", "67", "69", "87", "1919810" })
        {
            for (int i = 0; i < word.Length; i++)
            {
                string state = word[..i];
                if (!edges.TryGetValue(state, out var next)) edges[state] = next = new();
                next[word[i]] = i + 1 == word.Length ? "" : word[..(i + 1)];
            }
        }
        // Only a complete digit block accepts. A string of symbols alone does not.
        edges[Start] = new(edges[""]);
        foreach (var (state, next) in edges)
        {
            foreach (char c in "+-*/%~^&|()") next[c] = state;
            ways[state] = new BigInteger[Limit + 1];
        }
        ways[""][0] = 1;
        for (int n = 1; n <= Limit; n++)
        {
            foreach (var (state, next) in edges)
                foreach (var target in next.Values)
                    ways[state][n] += ways[target][n - 1];
            totals[n] = totals[n - 1] + ways[Start][n];
        }
    }

    static bool TryRank(string code, out BigInteger rank)
    {
        rank = totals[code.Length - 1];
        string state = Start;
        for (int i = 0; i < code.Length; i++)
        {
            var transitions = edges[state];
            if (!transitions.TryGetValue(code[i], out var target)) return false;
            foreach (var (symbol, next) in transitions)
            {
                if (symbol == code[i]) break;
                rank += ways[next][code.Length - i - 1];
            }
            state = target;
        }
        return state == "";
    }

    static string DecodeValue(BigInteger value, int length)
    {
        var a = BigInteger.Pow(Base, (length + 1) / 2);
        var d = BigInteger.Pow(Base, length / 2);
        int bytes = a.GetByteCount(isUnsigned: true) + 8;
        var left = BigInteger.DivRem(value, d, out var right);
        for (int i = 9; i >= 0; i--)
        {
            string message = FormattableString.Invariant($"HK1/fpe/{Base}/{length}/{i}/{left}");
            var hash = Shake256.HashData(Encoding.ASCII.GetBytes(message), bytes);
            var delta = new BigInteger(hash, isUnsigned: true, isBigEndian: true);
            (left, right) = (((right - delta) % d + d) % d, left);
            (a, d) = (d, a);
        }
        value = left * d + right;
        Span<char> output = stackalloc char[length];
        for (int i = length - 1; i >= 0; i--)
        {
            value = BigInteger.DivRem(value, Base, out var digit);
            output[i] = (char)(32 + (int)digit);
        }
        return new string(output);
    }

    public static bool TryReadSeconds(string code, out int seconds)
    {
        seconds = 0;
        code = code.Trim();
        if (!Shake256.IsSupported || code.Length is 0 or > Limit || !TryRank(code, out var rank)) return false;
        BigInteger size = 1;
        for (int n = 0; n <= Prefix.Length + 5; n++, size *= Base)
        {
            if (rank >= size) { rank -= size; continue; }
            if (n <= Prefix.Length) return false;
            string command = DecodeValue(rank, n);
            return command.StartsWith(Prefix, StringComparison.Ordinal)
                && int.TryParse(command.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
                && seconds is >= 0 and <= PlaybackCooldown.MaxSeconds;
        }
        return false;
    }
}
