namespace DeskNotifier.Release;

/// <summary>執行的指令和印出來的內容都寫進紀錄檔，畫面上只留一步一行。</summary>
internal sealed class LoggedShell(IReleaseShell shell, TextWriter log) : IReleaseShell
{
    public (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder)
    {
        log.WriteLine($"> {file} {string.Join(' ', arguments)}");
        var (exitCode, printed) = shell.Run(file, arguments, folder);
        if (printed.Trim() is { Length: > 0 } text) log.WriteLine(text);
        if (exitCode != 0) log.WriteLine($"結束代碼 {exitCode}");
        return (exitCode, printed);
    }
}
