using System.Text;

namespace DeskNotifier.Probe;

public sealed class Questions(IPrompt prompt)
{
    public bool YesNo(string question)
    {
        while (true)
        {
            // 中文輸入法可能打出全形的 ｙ，先轉成半形
            var answer = prompt.Ask($"{question} (y/n)").Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            switch (answer)
            {
                case "y" or "yes" or "是":
                    return true;
                case "n" or "no" or "否":
                    return false;
                default:
                    prompt.Say("請輸入 y 或 n。");
                    break;
            }
        }
    }

    public (string Account, string Password) SignIn() =>
        (Required(() => prompt.Ask("帳號")), Required(() => prompt.AskSecret("密碼")));

    public T UntilValid<T>(string label, Func<string, T?> parse) where T : class
    {
        while (true)
        {
            if (parse(prompt.Ask(label)) is { } value)
            {
                return value;
            }

            prompt.Say("看不懂這個網址，請再輸入一次。");
        }
    }

    // 空白的帳號密碼送出去也算一次登入失敗，可能讓帳號被鎖住
    private string Required(Func<string> ask)
    {
        while (true)
        {
            var answer = ask();
            if (answer.Length > 0)
            {
                return answer;
            }

            prompt.Say("不能空白，請再輸入一次。");
        }
    }
}
