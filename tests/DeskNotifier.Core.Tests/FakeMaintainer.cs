using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

/// <summary>假的維護者：照排好的回答，記下被問了什麼。</summary>
/// <param name="password">平常打的密碼。</param>
/// <param name="log">每次被問就記一行。傳假 shell 的指令清單進來，就看得出和其他指令的先後。</param>
internal sealed class FakeMaintainer(string password, List<string>? log = null) : IMaintainer
{
    public const string Prefix = "maintainer: ";

    public List<string> Calls { get; } = log ?? [];

    /// <summary>先打這些，用完才打平常的密碼。</summary>
    public Queue<string> Typed { get; } = [];

    public int PasswordsAsked { get; private set; }

    public string Password()
    {
        Calls.Add($"{Prefix}Password");
        PasswordsAsked++;
        return Typed.TryDequeue(out var typed) ? typed : password;
    }
}
