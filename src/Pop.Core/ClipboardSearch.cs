using System.Numerics;
using System.Text;

namespace Pop.Core;

/// 在 SQLite 当前行的 UTF-8 上查找，保留零字符，大小写与内置 lower 一样只处理英文字母。
internal sealed class ClipboardSearch
{
    private const int BlockBytes = 4096;
    // 让每次查找至少向前移动四分之三个分块。
    private const int MaxBytes = BlockBytes / 4;
    private readonly byte[] keyword;
    private readonly bool fold;

    public static ClipboardSearch? Create(string text) =>
        text.Length is > 0 and <= MaxBytes && Encoding.UTF8.GetByteCount(text) <= MaxBytes ? new(text) : null;

    private ClipboardSearch(string text)
    {
        keyword = Encoding.UTF8.GetBytes(text);
        fold = text.Any(char.IsAsciiLetter);
        if (fold) Lower(keyword, keyword);
    }

    public bool Matches(ReadOnlySpan<byte> value)
    {
        if (value.Length < keyword.Length) return false;
        if (!fold) return value.IndexOf(keyword) >= 0;

        // 只保留一个固定大小的分块，相邻块重叠，避免漏掉跨边界的词。
        Span<byte> block = stackalloc byte[Math.Min(value.Length, BlockBytes)];
        while (value.Length >= keyword.Length)
        {
            int length = Math.Min(value.Length, block.Length);
            Lower(value[..length], block);
            if (block[..length].IndexOf(keyword) >= 0) return true;
            value = value[(length - keyword.Length + 1)..];
        }
        return false;
    }

    private static void Lower(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= input.Length - Vector<byte>.Count; i += Vector<byte>.Count)
            {
                var bytes = new Vector<byte>(input[i..]);
                // 无符号减法将 A–Z 映射到 0–25，其他字节（包括多字节 UTF-8）保持不变。
                var capitals = Vector.LessThanOrEqual(bytes - new Vector<byte>((byte)'A'), new Vector<byte>('Z' - 'A'));
                (bytes | (capitals & new Vector<byte>('a' - 'A'))).CopyTo(output[i..]);
            }
        }
        for (; i < input.Length; i++)
        {
            var b = input[i];
            output[i] = b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
        }
    }
}
