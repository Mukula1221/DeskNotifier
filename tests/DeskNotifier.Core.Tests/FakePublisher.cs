using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

/// <summary>假的上傳：記下被叫了什麼、收到什麼，不碰 git 和 gh。</summary>
/// <param name="log">每次被叫就記一行。傳假 shell 的指令清單進來，就看得出和其他指令的先後。</param>
internal sealed class FakePublisher(List<string>? log = null) : IReleasePublisher
{
    public const string Prefix = "publisher: ";

    public List<string> Calls { get; } = log ?? [];

    /// <summary>只有這個假的上傳收到的，沒有其他指令。</summary>
    public IEnumerable<string> OwnCalls => Calls.Where(call => call.StartsWith(Prefix, StringComparison.Ordinal)).Select(call => call[Prefix.Length..]);

    public string Commit { get; set; } = "2222222222222222222222222222222222222222";

    /// <summary>哪一件事要失敗，照順序用完就不再失敗。</summary>
    public Dictionary<string, Queue<Exception>> Failures { get; } = [];

    public ReleaseUpload? Uploaded { get; private set; }

    public MacDownload? Mac { get; private set; }

    /// <summary>最後一次等 Release check 時，收到上次找到的是哪一次。</summary>
    public long? KnownCheck { get; private set; }

    /// <summary>下載時放進資料夾的檔案。</summary>
    public Dictionary<string, byte[]> MacFiles { get; } = [];

    /// <summary>確認下載時真的去抓一次。</summary>
    public bool ConfirmsForReal { get; set; }

    /// <summary>GitHub 上的已經是正式版，刪不掉。</summary>
    public bool IsPublic { get; set; }

    public void Fail(string what, params Exception[] errors) => Failures[what] = new(errors);

    public void CheckSignedIn() => Call("CheckSignedIn");

    public string PushedCommit(string repo)
    {
        Call("PushedCommit", repo);
        return Commit;
    }

    public Task DownloadMacAsync(MacDownload download)
    {
        Call("DownloadMac");
        Mac = download;
        Directory.CreateDirectory(download.Folder);
        foreach (var (file, content) in MacFiles) File.WriteAllBytes(Path.Combine(download.Folder, file), content);
        return Task.CompletedTask;
    }

    public IReadOnlyList<long> Checks(ReleaseUpload upload)
    {
        Call("Checks");
        return [5];
    }

    public Task TagAsync(ReleaseUpload upload)
    {
        Call("Tag", upload.Tag);
        return Task.CompletedTask;
    }

    public void Upload(ReleaseUpload upload)
    {
        Uploaded = upload;
        Call("Upload", upload.Tag);
    }

    public Task CheckAsync(ReleaseUpload upload, IReadOnlyList<long> oldChecks, long? known, Action<long> found)
    {
        KnownCheck = known;
        if (known is null) found(7);
        Call("Check", string.Join(',', oldChecks));
        return Task.CompletedTask;
    }

    public void GoLive(ReleaseUpload upload) => Call("GoLive", upload.Tag);

    public Task ConfirmAsync(string tag, Func<Task> checkPublished)
    {
        Call("Confirm", tag);
        return ConfirmsForReal ? checkPublished() : Task.CompletedTask;
    }

    public bool Discard(string gitHubRepo, string repo, string tag)
    {
        Call("Discard", tag);
        return !IsPublic;
    }

    private void Call(string what, string? detail = null)
    {
        Calls.Add($"{Prefix}{what}{(detail is null ? "" : $" {detail}")}");
        if (Failures.TryGetValue(what, out var errors) && errors.TryDequeue(out var error)) throw error;
    }
}
