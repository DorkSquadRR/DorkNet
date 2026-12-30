// Numbers as words.
using System;

namespace DorkNet.ClientMod;

internal static class OldPhotosText
{
    public static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{Short(n)} {many}";
    public static string Short(int n) => n < 1000 ? n.ToString() : n < 100_000 ? $"{Math.Floor(n / 100.0) / 10:0.#}k" : n < 1_000_000 ? $"{n / 1000}k" : $"{Math.Floor(n / 100_000.0) / 10:0.#}M";
}
