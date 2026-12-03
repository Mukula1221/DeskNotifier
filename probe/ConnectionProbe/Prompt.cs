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
    public string Ask(string label)
    {
        Console.Write($"{label}：");
        return Console.ReadLine()?.Trim() ?? "";
    }

    public string AskSecret(string label)
    {
        if (Console.IsInputRedirected)
        {
            throw new InvalidOperationException("請在終端機視窗執行");
        }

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
}
