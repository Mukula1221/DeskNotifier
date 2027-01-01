namespace DeskNotifier.Release;

/// <summary>GitHub 的 Releases 網址，和印給維護者自己跑的上傳指令。</summary>
internal static class GitHubReleases
{
    /// <summary>repo 的擁有者和名稱，例如 <c>owner/repo</c>。</summary>
    /// <param name="source">Releases 的網址，<c>https://github.com/{owner}/{repo}/releases</c>。</param>
    public static string OwnerAndName(Uri source) => string.Join('/', source.AbsolutePath.Trim('/').Split('/').Take(2));

    /// <summary><c>gh release create</c> 後面的說明檔和要上傳的檔案。每個檔案都列出來，不用 *：PowerShell 不會幫外部程式展開萬用字元。</summary>
    /// <param name="folder">發布指令做好的資料夾。</param>
    /// <param name="files">要上傳的檔名。</param>
    public static string UploadArguments(string folder, IEnumerable<string> files) =>
        $"--notes-file {Quote(Path.Combine(folder, ReleaseFolder.NotesFileName))} {string.Join(' ', files.Select(file => Quote(Path.Combine(folder, file))))}";

    /// <summary>把草稿設為正式版的指令。</summary>
    public static string GoLiveCommand(string repo, string tag) => $"gh release edit {tag} --repo {repo} --draft=false --latest";

    private static string Quote(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;
}
