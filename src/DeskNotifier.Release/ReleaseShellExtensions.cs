namespace DeskNotifier.Release;

/// <summary>發布指令用 git 做的事。</summary>
internal static class ReleaseShellExtensions
{
    /// <summary>在 <paramref name="folder"/> 執行 git。</summary>
    /// <returns>印出來的內容，前後的空白拿掉。</returns>
    /// <exception cref="InvalidOperationException">git 失敗。</exception>
    public static string Git(this IReleaseShell shell, string folder, params string[] arguments)
    {
        var (exitCode, printed) = shell.Run("git", arguments, folder);
        if (exitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} 失敗（{folder}）：{printed.Trim()}");
        return printed.Trim();
    }

    /// <summary>確認 <paramref name="folder"/> 在 main、沒有沒 commit 的改動、和 origin/main 一樣。</summary>
    /// <param name="shell">執行 git。</param>
    /// <param name="folder">repo 的資料夾。</param>
    /// <param name="name">錯誤訊息裡怎麼稱呼這個 repo。</param>
    /// <returns>目前的 commit。</returns>
    /// <exception cref="InvalidOperationException">有一項不對。</exception>
    public static string PushedMain(this IReleaseShell shell, string folder, string name)
    {
        var branch = shell.Git(folder, "rev-parse", "--abbrev-ref", "HEAD");
        if (branch != "main") throw new InvalidOperationException($"{name} 目前在 {branch}，要在 main 上發布。");
        if (shell.Git(folder, "status", "--porcelain").Length > 0) throw new InvalidOperationException($"{name} 有沒 commit 的改動，先 commit 或收起來。");
        shell.Git(folder, "fetch", "origin", "main");
        var head = shell.Git(folder, "rev-parse", "HEAD");
        if (head != shell.Git(folder, "rev-parse", "origin/main")) throw new InvalidOperationException($"{name} 的 main 和 origin/main 不一樣，先推上去或拉下來。");
        return head;
    }
}
