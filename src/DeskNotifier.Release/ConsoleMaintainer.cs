using System.Text;

namespace DeskNotifier.Release;

/// <summary>在主控台問維護者。</summary>
internal sealed class ConsoleMaintainer : IMaintainer
{
    // release.ps1 一律用 UTF-8 交過來。主控台預設的編碼在中文 Windows 是 Big5。
    // StreamReader 會先多讀一段，產生金鑰要讀兩行，所以共用同一個
    private static readonly Lazy<StreamReader> Typed = new(() => new StreamReader(Console.OpenStandardInput(), Encoding.UTF8));

    public string Password() => ReadPassword("金鑰密碼：");

    /// <summary>問密碼，不顯示打了什麼。不收參數和環境變數，密碼才不會留在畫面上或指令的歷史紀錄裡。</summary>
    public static string ReadPassword(string prompt)
    {
        if (Console.IsInputRedirected) return Typed.Value.ReadLine() ?? "";

        Console.Write(prompt);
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
