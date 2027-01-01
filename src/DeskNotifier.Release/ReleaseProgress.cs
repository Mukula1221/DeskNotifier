using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskNotifier.Release;

/// <summary>從哪裡開始發布。</summary>
internal enum ReleaseStart
{
    /// <summary>從第一步開始。</summary>
    New,

    /// <summary>接著上次停下來的地方。</summary>
    Resume,

    /// <summary>剛剛那一步失敗，再試一次。和 <see cref="Resume"/> 一樣，只是前面做好的不用再列一次。</summary>
    Again,

    /// <summary>刪掉上次留下的草稿、標籤和檔案，從第一步開始。</summary>
    Restart,
}

/// <summary>
/// 一次發布做到哪裡，存在輸出資料夾的 <see cref="FileName"/>。關掉視窗之後靠它接著做，release.ps1 也讀這個檔案。
/// 不存密碼和金鑰檔的內容。發布完成就刪掉。
/// </summary>
internal sealed class ReleaseProgress
{
    public const string FileName = "progress.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>畫面上怎麼稱呼這次發布，例如「主程式 1.13.0」。</summary>
    public string Title { get; set; } = "";

    public bool Mac { get; set; }

    public bool GoLive { get; set; }

    public bool AutoRetry { get; set; }

    public bool First { get; set; }

    /// <summary>主程式發布完，release.ps1 接著發布插件。</summary>
    public bool WithPlugins { get; set; }

    public List<string> Drop { get; set; } = [];

    /// <summary>正在做、或停下來的那一步的名稱。</summary>
    public string Step { get; set; } = "";

    /// <summary>做完的步驟，<see cref="ReleaseStep.Id"/>。</summary>
    public List<string> Done { get; set; } = [];

    /// <summary>標籤。主程式在第一步就知道，插件在簽章時才決定。</summary>
    public string? Tag { get; set; }

    public string? Commit { get; set; }

    public string? DeskKitCommit { get; set; }

    /// <summary>重新開始時，上次留在 GitHub 和磁碟上、還沒刪掉的標籤。</summary>
    public string? Leftover { get; set; }

    /// <summary>安裝檔裡帶的 .NET 版本。</summary>
    public string? Runtime { get; set; }

    /// <summary>索引的流水號，簽好之後才有。</summary>
    public long Serial { get; set; }

    /// <summary>要上傳的檔名。</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>推標籤之前就有的 Release check，不能拿來當這次的結果。</summary>
    public List<long>? OldChecks { get; set; }

    /// <summary>這次的 Release check。</summary>
    public long? CheckId { get; set; }

    /// <summary>失敗過的測試。重跑之後才通過的，發布完成時要列出來。</summary>
    public List<string> FailedTests { get; set; } = [];

    public StepFailure? Failure { get; set; }

    /// <summary>紀錄檔。</summary>
    public string? Log { get; set; }

    /// <summary>做過第一步之後才值得接著做。release.ps1 也照這個決定要不要問。</summary>
    [JsonIgnore]
    public bool IsUnfinished => Done.Count > 0 || Leftover is not null;

    /// <summary>照 <paramref name="start"/> 拿上次的進度，或開始新的一次。</summary>
    /// <param name="folder">進度紀錄的資料夾。</param>
    /// <param name="isSaved">要上傳的才有進度紀錄，只打包的每次都是新的。</param>
    /// <param name="start">從哪裡開始。</param>
    /// <param name="what">主程式或插件。</param>
    /// <param name="create">開始新的一次。</param>
    /// <exception cref="ReleaseProblem">沒有上次的進度可以接著做，或上次的還沒做完就要開始新的。</exception>
    public static ReleaseProgress Open(string folder, bool isSaved, ReleaseStart start, string what, Func<ReleaseProgress> create)
    {
        if (!isSaved) return create();

        var last = Read(folder);
        switch (start)
        {
            case ReleaseStart.Resume or ReleaseStart.Again:
                return last ?? throw new ReleaseProblem($"沒有未完成的{what}發布", $"重新執行 release.bat，選擇「{what}」。");
            case ReleaseStart.New when last is { IsUnfinished: true }:
                throw new ReleaseProblem($"上次發布未完成：{last.Title}，停在「{last.Step}」", "加 --resume 接著做，或加 --restart 重新開始。");
            case ReleaseStart.Restart:
                var fresh = create();
                fresh.Leftover = last?.Tag ?? last?.Leftover;
                return fresh;
            default:
                return create();
        }
    }

    /// <returns>沒有發布到一半的話是 null。</returns>
    /// <exception cref="ReleaseProblem">檔案讀不懂。</exception>
    public static ReleaseProgress? Read(string folder)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<ReleaseProgress>(File.ReadAllText(path), Options);
        }
        catch (JsonException ex)
        {
            throw new ReleaseProblem($"進度紀錄無法讀取：{path}", "刪除這個檔案後重新執行。", inner: ex);
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);

        // 先寫在旁邊再換掉，寫到一半關掉視窗才不會留下讀不懂的檔案
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public static void Delete(string folder) => File.Delete(Path.Combine(folder, FileName));

    public bool Has(string step) => Done.Contains(step);

    /// <summary>從第一步重來。一開始的回答和失敗過的測試留著。</summary>
    public void Reset()
    {
        (Done, Files, OldChecks, CheckId) = ([], [], null, null);
        (Tag, Commit, DeskKitCommit, Runtime, Serial, Failure) = (null, null, null, null, 0, null);
    }
}

/// <summary>停下來的那一步，照發布未完成時畫面上的順序。</summary>
/// <param name="Id">步驟的 <see cref="ReleaseStep.Id"/>。</param>
/// <param name="Number">第幾步。</param>
/// <param name="Of">總共幾步。</param>
/// <param name="Name">步驟的名稱。</param>
/// <param name="Reason">原因。</param>
/// <param name="Retries">重試過幾次。</param>
/// <param name="State">GitHub 上現在有什麼。</param>
/// <param name="Help">處理方式。</param>
internal sealed record StepFailure(string Id, int Number, int Of, string Name, string Reason, int Retries, string State, string Help);
