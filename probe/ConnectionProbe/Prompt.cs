using System.Text;

namespace DeskNotifier.Probe;

public interface IPrompt
{
    string Ask(string label);
    string AskSecret(string label);
    void Say(string message);
}

public sealed class ConsolePrompt : IPrompt
{
    private const string NeedsTerminal = "請在終端機視窗執行";

    public string Ask(string label)
    {
        DiscardTypedKeys();
        Console.Write($"{label}：");

        // 讀不到輸入時要停下來，不然重複詢問的地方會無限迴圈
        var answer = Console.ReadLine() ?? throw new InvalidOperationException(NeedsTerminal);
        return answer.Trim();
    }

    public string AskSecret(string label)
    {
        if (Console.IsInputRedirected)
        {
            throw new InvalidOperationException(NeedsTerminal);
        }

        DiscardTypedKeys();
        Console.Write($"{label}（輸入時不會顯示）：");
        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return secret.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                secret.Length = Math.Max(0, secret.Length - 1);
            }
            else if (!char.IsControl(key.KeyChar))
            {
                secret.Append(key.KeyChar);
            }
        }
    }

    public void Say(string message) => Console.WriteLine(message);

    public void WaitForEnter(string label)
    {
        if (Console.IsInputRedirected)
        {
            return;
        }

        DiscardTypedKeys();
        Console.Write(label);
        while (Console.ReadKey(intercept: true).Key != ConsoleKey.Enter)
        {
        }
    }

    // 等待期間按的鍵會留著，不清掉的話會變成下一題的答案
    private static void DiscardTypedKeys()
    {
        while (!Console.IsInputRedirected && Console.KeyAvailable)
        {
            Console.ReadKey(intercept: true);
        }
    }
}
