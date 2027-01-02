using System.Text;

namespace DeskNotifier.App.Removal;

/// <summary>手動移除的一步。</summary>
/// <param name="Text">做什麼。</param>
/// <param name="Command">要執行的指令，一行。</param>
internal sealed record ManualStep(string Text, string Command);

/// <summary>「移除並保留設定」之後，想把留下來的東西也刪掉時要做的事。和 README 的「手動移除」一樣，改的時候兩邊都要改。</summary>
internal static class ManualSteps
{
    /// <summary>存步驟的檔名，放在留下來的資料資料夾裡。</summary>
    internal const string FileName = "手動移除的步驟.txt";

    /// <summary>手冊的「手動移除」。</summary>
    internal static Uri Manual { get; } = new("https://github.com/Mukula1221/DeskNotifier#手動移除");

    /// <summary>這個系統的步驟。</summary>
    /// <param name="folders">那一份程式的資料夾。</param>
    /// <param name="toastSettingsKey">看 <see cref="RemovalTargets.ToastSettingsKey"/>。</param>
    internal static IReadOnlyList<ManualStep> For(AppFolders folders, string toastSettingsKey)
    {
        // 名稱只會是 DeskNotifier，或後面多 8 個十六進位字，不用跳脫
        var name = folders.InstanceName;
        var data = folders.IsDefaultData ? "刪掉設定、通知和插件" : "刪掉設定、通知和插件。整個資料夾都會刪掉，裡面有你自己的檔案的話先移走";
        if (!OperatingSystem.IsWindows())
        {
            return
            [
                new(data, $"rm -rf '{folders.Data.Replace("'", @"'\''", StringComparison.Ordinal)}'"),
                new("刪掉鑰匙圈裡的密碼", $"while security delete-generic-password -s {name} > /dev/null 2>&1; do :; done"),
            ];
        }

        return
        [
            new(data, $"Remove-Item -LiteralPath '{folders.Data.Replace("'", "''", StringComparison.Ordinal)}' -Recurse -Force"),
            new("刪掉認證管理員裡的密碼", $$"""cmdkey /list | Select-String 'target=({{name}}/.*)$' | ForEach-Object { cmdkey "/delete:$($_.Matches[0].Groups[1].Value)" }"""),
            new("刪掉系統「通知」設定裡的開關", $@"Remove-Item -Path 'HKCU:\{toastSettingsKey}\{name}' -Recurse -ErrorAction SilentlyContinue"),
        ];
    }

    /// <summary>給使用者看的說明，接著是步驟。</summary>
    internal static string Intro => OperatingSystem.IsWindows() ? "在 PowerShell 執行：" : "在「終端機」執行：";

    /// <summary>寫成文字檔的內容。</summary>
    /// <param name="steps"><see cref="For"/> 給的步驟。</param>
    internal static string ToText(IReadOnlyList<ManualStep> steps)
    {
        var text = new StringBuilder();
        text.AppendLine("Desk Notifier 已經移除，設定和密碼還留在這台電腦。重新安裝後可以直接用。").AppendLine();
        text.AppendLine($"想全部刪掉的話，{Intro}").AppendLine();
        foreach (var step in steps) text.AppendLine(step.Text).AppendLine().AppendLine($"    {step.Command}").AppendLine();
        text.AppendLine($"完整的說明：{Manual.AbsoluteUri}");
        return text.ToString();
    }
}
