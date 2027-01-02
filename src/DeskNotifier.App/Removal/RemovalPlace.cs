using DeskNotifier.App.Updates;

namespace DeskNotifier.App.Removal;

/// <summary>哪一種版本。</summary>
internal enum RemovalKind
{
    /// <summary>Windows 安裝版，由安裝工具自己的 <c>Update.exe</c> 刪。</summary>
    Installed,

    /// <summary>Windows 免安裝版。</summary>
    Portable,

    /// <summary>macOS 的 <c>.app</c>。</summary>
    Mac,
}

/// <summary>要移除的那一份程式。</summary>
/// <param name="Root">安裝資料夾、免安裝版的資料夾，或整個 <c>.app</c>，完整路徑。</param>
/// <param name="Kind">哪一種版本。</param>
internal sealed record RemovalPlace(string Root, RemovalKind Kind)
{
    private const string MacProgram = "Contents/MacOS/DeskNotifier";

    /// <summary>移除程式的檔名。</summary>
    internal const string UninstallerName = "Uninstall.exe";

    /// <summary>Windows 版放在最外層的程式。其他的都在 <c>current</c> 裡。</summary>
    internal static IReadOnlyList<string> OutsidePrograms { get; } = ["Desk Notifier.exe", "Update.exe", UninstallerName];

    /// <summary>程式現在這一份。從開發的 <c>bin</c> 執行，或資料夾的樣子不對時是 null，那時候不能移除。</summary>
    /// <param name="programFolder">程式現在的資料夾，平常是 <see cref="AppContext.BaseDirectory"/>。</param>
    internal static RemovalPlace? Find(string programFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(programFolder);
        var folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(programFolder));
        if (OperatingSystem.IsWindows()) return folder is { Name: "current", Parent: { } root } ? At(root.FullName) : null;

        for (var app = folder; app is not null; app = app.Parent)
        {
            if (app.Extension == ".app") return At(app.FullName);
        }

        return null;
    }

    /// <summary>這支執行檔是這一份的，移除前要關掉。免安裝版可能和別的工具放在同一個資料夾，那些不能關。</summary>
    /// <param name="program">執行檔的完整路徑。</param>
    internal bool Owns(string program) =>
        InstallPlace.IsInsideOrSame(program, Kind == RemovalKind.Mac ? Root : Path.Combine(Root, "current"))
        || (Kind != RemovalKind.Mac && OutsidePrograms.Any(name => InstallPlace.IsInsideOrSame(program, Path.Combine(Root, name))));

    /// <summary>檢查這個資料夾真的是這個程式的，才能刪。</summary>
    /// <param name="root">安裝資料夾、免安裝版的資料夾，或整個 <c>.app</c>。</param>
    /// <returns>不是的話是 null。</returns>
    internal static RemovalPlace? At(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (!OperatingSystem.IsWindows()) return root.EndsWith(".app", StringComparison.Ordinal) && File.Exists(Path.Combine(root, MacProgram)) ? new(root, RemovalKind.Mac) : null;
        if (!File.Exists(Path.Combine(root, "current", "DeskNotifier.exe")) || !File.Exists(Path.Combine(root, "Update.exe"))) return null;
        return new(root, File.Exists(Path.Combine(root, ".portable")) ? RemovalKind.Portable : RemovalKind.Installed);
    }
}
