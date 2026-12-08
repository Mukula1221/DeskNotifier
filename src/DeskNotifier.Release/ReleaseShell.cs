using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DeskNotifier.Release;

/// <summary>發布指令執行 git、<c>dotnet</c>、<c>vpk</c> 的地方。測試換成假的，不會真的編譯和打包。</summary>
internal interface IReleaseShell
{
    /// <summary>在 <paramref name="folder"/> 執行一個程式，等它結束。</summary>
    /// <param name="file">程式，例如 <c>git</c>。</param>
    /// <param name="arguments">參數，一個一個傳，不用自己加引號。</param>
    /// <param name="folder">工作資料夾。</param>
    /// <returns>結束代碼，和印出來的內容（一般輸出接著錯誤輸出）。</returns>
    /// <exception cref="InvalidOperationException">啟動不了這個程式。</exception>
    (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder);
}

/// <summary>真的執行程式。</summary>
internal sealed class ReleaseShell : IReleaseShell
{
    public (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"啟動不了 {file}，請確認有裝，而且在 PATH 裡。", ex);
        }

        using (process)
        {
            if (process is null) throw new InvalidOperationException($"啟動不了 {file}。");

            // 兩個輸出都要同時讀，不然其中一個塞滿，程式會卡住
            var error = process.StandardError.ReadToEndAsync();
            var printed = process.StandardOutput.ReadToEnd();
            var errorText = error.GetAwaiter().GetResult();
            process.WaitForExit();
            return (process.ExitCode, printed + errorText);
        }
    }
}
