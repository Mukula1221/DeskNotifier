using System.Text;

namespace DeskNotifier.Release;

/// <summary>在主控台問維護者。</summary>
internal sealed class ConsoleMaintainer : IMaintainer
{
    // 預設是不要，打 y 才算
    public bool Confirm(string question)
    {
        Console.Write($"{question}(y/N) ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }

    public string Password() => ReadPassword("金鑰的密碼：");

    /// <summary>問密碼，不顯示打了什麼。不收參數和環境變數，密碼才不會留在畫面上或指令的歷史紀錄裡。</summary>
    public static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.In.ReadLine() ?? "";

        var text = new StringBuilder();
        for (var key = Console.ReadKey(intercept: true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(intercept: true))
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0) text.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
            }
        }

        Console.WriteLine();
        return text.ToString();
    }
}
