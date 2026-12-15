using DeskKit.UI;
using DeskKit.Updates;

namespace DeskNotifier.App.Updates;

/// <summary>「版本」區塊和主視窗上方的橫條，按鈕按了要做什麼。</summary>
public enum HostAction
{
    /// <summary>沒有按鈕。</summary>
    None,

    /// <summary>「檢查更新」。</summary>
    Check,

    /// <summary>「下載並更新」，或下載失敗後的「再試一次」。</summary>
    Download,

    /// <summary>「重新啟動並更新」，或換版本失敗後的「再試一次」。</summary>
    RestartAndUpdate,

    /// <summary>「打開下載頁」。</summary>
    OpenDownloadPage,
}

/// <summary>
/// 「設定」畫面的「版本」區塊怎麼顯示：第二行的字、按鈕、進度條和這一版的說明。第一行「目前版本」由畫面自己放。
/// 也決定主視窗上方的橫條和常駐圖示選單的那一項。照設計第 12 節的表。
/// </summary>
/// <param name="Line">第二行的字，沒有的話是 null。</param>
/// <param name="Button">按鈕的字，沒有按鈕是 null。</param>
/// <param name="Action">按鈕按了要做什麼。</param>
/// <param name="CanPress">按鈕能按。</param>
/// <param name="ButtonTip">按鈕不能按的原因，能按時是 null。</param>
/// <param name="ShowsProgress">顯示進度條。</param>
/// <param name="Progress">進度，0 到 100。</param>
/// <param name="Notes">新版的說明，一行一件事。</param>
/// <param name="ShowsAutoDownload">顯示「自動下載新版」。</param>
public sealed record HostUpdateLook(
    string? Line, string? Button, HostAction Action, bool CanPress, string? ButtonTip, bool ShowsProgress, double Progress, IReadOnlyList<string> Notes, bool ShowsAutoDownload)
{
    private const string CheckText = "檢查更新";
    private const string DownloadText = "下載並更新";
    private const string AfterDownload = "下載好之後重新啟動就會更新。";
    private const string Retry = "再試一次";
    private const string RestartAndUpdate = "重新啟動並更新";
    private const double Megabyte = 1024 * 1024;

    /// <summary>「版本」區塊。</summary>
    /// <param name="status">主程式更新的狀態。不是安裝版，或帶了 <c>--data-folder</c> 時是 null。</param>
    public static HostUpdateLook ForSection(HostUpdateStatus? status)
    {
        if (status is null) return new("這一份不是安裝版，不會自動更新", null, HostAction.None, false, null, false, 0, [], false);

        var notes = status.Notes;
        var version = status.Latest;

        // 下載工作優先：下載好 0.5.1 之後 0.5.2 下載失敗，區塊寫失敗的那一句
        switch (status.Job)
        {
            case HostJobStage.Waiting:
                return Show($"等待下載 {version}…", null, HostAction.None, notes);
            case HostJobStage.Downloading:
                var progress = status.Total > 0 ? 100.0 * status.Received / status.Total : 0;
                var line = $"下載 {version}… {Math.Floor(status.Received / Megabyte)} / {Math.Ceiling(status.Total / Megabyte)} MB";
                return new(line, null, HostAction.None, false, null, true, progress, notes, true);
            case HostJobStage.Preparing:
                return Show($"準備 {version}…", null, HostAction.None, notes);
            case HostJobStage.Failed:
                return Show($"更新沒有完成：{status.Problem}。之後會自動再試", Retry, HostAction.Download, notes);
            case HostJobStage.StoppedRetrying:
                return Show($"上次更新沒有完成：{status.Problem}", Retry, HostAction.Download, notes);
        }

        // 換版本失敗時新版還在，「再試一次」就是再換一次
        if (status.Ready is { } ready)
        {
            return status.ApplyFailure switch
            {
                { Failures: < HostApplyLog.MaxFailures } failure => Show($"更新沒有完成：{failure.Problem}。之後會自動再試", Retry, HostAction.RestartAndUpdate, notes),
                { } failure => Show($"上次更新沒有完成：{failure.Problem}", Retry, HostAction.RestartAndUpdate, notes),
                null => Show(ReadyLine(ready), RestartAndUpdate, HostAction.RestartAndUpdate, notes),
            };
        }

        if (status.NewerFormat) return Show("這一版沒辦法自動更新，請到 GitHub 下載新版", "打開下載頁", HostAction.OpenDownloadPage, []);
        if (version is not null) return Show($"有新版 {version}", DownloadText, HostAction.Download, notes);
        if (status.Checking) return new("檢查中…", CheckText, HostAction.Check, false, "正在檢查", false, 0, [], true);
        if (status.CheckProblem is { } problem) return Show($"檢查更新失敗：{problem}", CheckText, HostAction.Check, []);
        return Show(status.FoundNothing ? "已經是最新版" : null, CheckText, HostAction.Check, []);
    }

    /// <summary>主視窗上方的橫條，不顯示時是 null。照設計第 12.2 節的表。</summary>
    /// <param name="status">主程式更新的狀態，不是安裝版時是 null。</param>
    /// <param name="autoDownload">「自動下載新版」打開了。</param>
    public static (string Text, string? Button, HostAction Action)? ForBanner(HostUpdateStatus? status, bool autoDownload)
    {
        if (status is null) return null;

        // 下載好之後又有失敗，橫條照樣寫已經下載好的那一版
        if (status.Ready is { } ready) return (ReadyLine(ready), RestartAndUpdate, HostAction.RestartAndUpdate);
        if (autoDownload) return null;

        // 自動下載關著還有下載工作，就是使用者按了「下載並更新」
        if (status.Job != HostJobStage.None)
        {
            var section = ForSection(status);
            return (section.Line!, section.Button, section.Action);
        }

        return status.Latest is { } latest && !status.NewerFormat ? ($"有新版 {latest}", DownloadText, HostAction.Download) : null;
    }

    /// <summary>按「檢查更新」找到新版時，問要不要下載並更新。</summary>
    /// <param name="version">新版的版本。</param>
    /// <param name="notes">新版的說明，一行一件事。</param>
    public static ConfirmViewModel AskToDownload(Version version, IReadOnlyList<string> notes)
    {
        var details = notes.Count == 0 ? AfterDownload : $"{AfterDownload}\n\n{string.Join('\n', notes.Select(note => $"· {note}"))}";
        return new ConfirmViewModel($"有新版 {version}，要下載並更新嗎？", details, DownloadText);
    }

    /// <summary>常駐圖示選單「結束」上面那一項，只有下載好、等重新啟動時才有。</summary>
    /// <param name="status">主程式更新的狀態，不是安裝版時是 null。</param>
    public static string? ForTray(HostUpdateStatus? status) => status?.Ready is { } ready ? $"重新啟動並更新到 {ready}" : null;

    private static string ReadyLine(Version ready) => $"新版 {ready} 已經下載好，重新啟動後更新";

    private static HostUpdateLook Show(string? line, string? button, HostAction action, IReadOnlyList<string> notes) =>
        new(line, button, action, button is not null, null, false, 0, notes, true);
}
