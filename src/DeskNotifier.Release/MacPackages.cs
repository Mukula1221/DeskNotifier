using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary>
/// macOS 版的安裝檔。Velopack 只能在 Mac 上打包，所以由 GitHub Actions 的 <see cref="Workflow"/> 打包，發布時抓回來檢查、簽主程式索引。
/// 檔名和 packaging/macos/pack.sh 產生的一樣。
/// </summary>
internal static class MacPackages
{
    /// <summary>打包 macOS 版的 workflow，合併到 main 就會跑。</summary>
    public const string Workflow = "package-macos.yml";

    /// <summary>打包結果在那次執行的 Artifacts 裡的名稱。</summary>
    public const string Artifact = "macos-packages";

    /// <summary>安裝檔。</summary>
    public const string Setup = DeskNotifierReleases.PackageId + "-macOS-Setup.pkg";

    /// <summary>zip，解開就是程式。</summary>
    public const string Portable = DeskNotifierReleases.PackageId + "-macOS-Portable.zip";

    /// <summary>更新用的套件，檔名是 Velopack 取的。</summary>
    public static string Full(Version version) => $"{DeskNotifierReleases.PackageId}-{version}-osx-full.nupkg";
}
