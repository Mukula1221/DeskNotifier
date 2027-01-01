using System.Globalization;
using System.Text;
using DeskKit.Core.Secrets;

namespace DeskNotifier.Core;

/// <summary>
/// 存得下很長的密碼。Windows 認證管理員一筆最多 2,560 bytes，有的服務給的登入資料更長，超過就分成好幾筆。
/// 短的原樣存，和以前存的一樣。可以從多個執行緒呼叫。
/// </summary>
/// <remarks>
/// 分段時，原本的名稱存記號，每一段的名稱是 <c>{name}#{代}{第幾段}</c>。新的用另一代的名稱，全部寫完才換記號，寫到一半出錯時舊的還讀得到。
/// </remarks>
public sealed class LongSecretStore(ISecretStore inner) : ISecretStore
{
    private const int MaxBytes = 2400;
    private const string Mark = "desk-notifier:parts:";

    private readonly object _gate = new();

    /// <inheritdoc />
    public string? Read(string name)
    {
        lock (_gate)
        {
            var value = inner.Read(name);
            if (ReadMark(value) is not { } parts) return value;

            var whole = new StringBuilder();
            for (var i = 0; i < parts.Count; i++)
            {
                if (inner.Read(PartName(name, parts.Generation, i)) is not { } part) return null;
                whole.Append(part);
            }

            return whole.ToString();
        }
    }

    /// <inheritdoc />
    public void Write(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            var old = ReadMark(inner.Read(name));
            if (Encoding.UTF8.GetByteCount(value) <= MaxBytes && !value.StartsWith(Mark, StringComparison.Ordinal))
            {
                inner.Write(name, value);
            }
            else
            {
                var generation = old?.Generation == 'a' ? 'b' : 'a';
                var parts = Split(value);
                for (var i = 0; i < parts.Count; i++) inner.Write(PartName(name, generation, i), parts[i]);
                inner.Write(name, string.Create(CultureInfo.InvariantCulture, $"{Mark}{generation}{parts.Count}"));
            }

            if (old is { } replaced) inner.DeleteStartingWith($"{name}#{replaced.Generation}");
        }
    }

    /// <inheritdoc />
    public void Delete(string name)
    {
        lock (_gate)
        {
            var isSplit = ReadMark(inner.Read(name)) is not null;
            inner.Delete(name);
            if (isSplit) inner.DeleteStartingWith(name + "#");
        }
    }

    /// <inheritdoc />
    public void DeleteStartingWith(string prefix)
    {
        lock (_gate) inner.DeleteStartingWith(prefix);
    }

    private static string PartName(string name, char generation, int index) => string.Create(CultureInfo.InvariantCulture, $"{name}#{generation}{index}");

    private static (char Generation, int Count)? ReadMark(string? value) =>
        value is not null && value.StartsWith(Mark, StringComparison.Ordinal) && value.Length > Mark.Length + 1
            && int.TryParse(value.AsSpan(Mark.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? (value[Mark.Length], count)
            : null;

    private static List<string> Split(string value)
    {
        var parts = new List<string>();
        var (start, at, bytes) = (0, 0, 0);
        foreach (var rune in value.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > MaxBytes)
            {
                parts.Add(value[start..at]);
                (start, bytes) = (at, 0);
            }

            at += rune.Utf16SequenceLength;
            bytes += rune.Utf8SequenceLength;
        }

        parts.Add(value[start..]);
        return parts;
    }
}
