using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text.RegularExpressions;
using DeskKit.Core.Storage;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>插件檔沒有安裝。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。</summary>
/// <param name="message">給使用者看的原因。插件的文字要先經過 <c>DisplayText.Clean</c>，原本的文字可能藏了改變文字方向的字元。</param>
public sealed class PluginPackageException(string message) : Exception(message);

/// <summary>
/// 維護者給的插件檔（<c>.dnplugin</c>）。內容是 zip，根目錄有說明檔 <see cref="PluginManifest.FileName"/> 和主檔 <c>{主檔名稱}.dll</c>。
/// </summary>
/// <remarks>
/// 插件檔可能是別人改過的，想把檔案寫到插件資料夾外面，或大到塞滿硬碟。所以 <see cref="Read"/> 先檢查整份插件檔，
/// 有一個項目不對就整份不裝。檢查只讀 zip 的目錄、每個項目的標頭和說明檔，不解壓、不寫檔，也不執行插件的程式。
/// 可以從多個執行緒呼叫。
/// </remarks>
public sealed partial class PluginPackage
{
    /// <summary>不是插件檔，或插件檔壞掉時給使用者看的原因。</summary>
    public const string NotAPlugin = "這不是 Desk Notifier 的插件檔";

    /// <summary>插件檔或解開後超過上限時給使用者看的原因。</summary>
    public const string TooLarge = "插件檔太大，沒有安裝";

    /// <summary>插件需要比較新的主程式時給使用者看的原因。從檔案安裝和從 GitHub 安裝用同一句。</summary>
    public const string NeedsNewerHost = "需要更新主程式才能安裝這個插件";

    internal const string NewerFormat = "這個插件檔來自比較新的版本，請先更新程式";
    private const string UnsafePath = "插件檔裡有不安全的路徑，沒有安裝";

    /// <summary>插件檔最大幾個 byte。</summary>
    public const int MaxFileBytes = 100 * 1024 * 1024;

    private const long MaxUnpackedBytes = 300L * 1024 * 1024;
    private const int MaxEntries = 5000;
    private const int MaxPathLength = 260;

    // zip 結尾的目錄資訊（End Of Central Directory），以及 zip64 的版本和找它用的 locator
    private const uint EndSignature = 0x06054b50;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const uint Zip64EndSignature = 0x06064b50;
    private const int EndLength = 22;
    private const int Zip64LocatorLength = 20;
    private const int Zip64EndLength = 56;

    // Unix 的檔案模式放在 ExternalAttributes 的高 16 位元
    private const int UnixFileType = 0xF000;
    private const int UnixSymbolicLink = 0xA000;

    // Windows 檔名不能有的字元。macOS 也用同一份，同一個插件檔在兩邊的結果才會一樣
    private static readonly SearchValues<char> ForbiddenCharacters =
        SearchValues.Create([.. Enumerable.Range(0, 32).Select(c => (char)c), '"', '<', '>', '|', ':', '*', '?', '\\']);

    // Read 還不知道要解到哪裡，用一個假的資料夾檢查路徑。只算字串，不會碰到這個資料夾
    private static readonly string CheckRoot = Path.Combine(Path.GetTempPath(), "desk-notifier-package-check");

    private readonly byte[] _bytes;

    private PluginPackage(byte[] bytes, PluginManifest manifest)
    {
        _bytes = bytes;
        Manifest = manifest;
    }

    /// <summary>說明檔的內容。名稱整理過，最長 50 個字，整理完沒有字的話是識別碼。</summary>
    public PluginManifest Manifest { get; }

    /// <summary>檢查插件檔，讀出說明檔。只讀說明檔、檔案清單和每個項目的標頭，不解壓、不寫檔。</summary>
    /// <param name="bytes">插件檔的內容。會複製一份，之後改了陣列也不影響解出來的檔案。</param>
    /// <param name="hostVersion">現在的主程式版本。</param>
    /// <returns>檢查過的插件檔。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="PluginPackageException">
    /// 插件檔不能裝，例如不是 zip、沒有說明檔或主檔、有加密或解不開的項目、路徑不安全、有連結、太大、
    /// 說明檔來自比較新的版本、需要比較新的主程式。
    /// </exception>
    public static PluginPackage Read(byte[] bytes, Version hostVersion)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(hostVersion);

        if (bytes.Length > MaxFileBytes) throw new PluginPackageException(TooLarge);

        // ZipArchive 讀檔案清單時會替每一筆建物件，一份不到 100 MB 的插件檔可以寫上百萬筆，所以先看結尾寫的項目數
        if (DeclaredEntryCount(bytes) > MaxEntries) throw new PluginPackageException(TooLarge);

        // 呼叫的人之後改了陣列，解壓的還是檢查過的那一份
        var copy = bytes.ToArray();
        using var zip = Open(copy);
        var files = CheckEntries(zip.Entries);
        var manifest = ReadManifest(zip.Entries);

        if (PluginInspection.Full(manifest.MinimumHostVersion) > PluginInspection.Full(hostVersion))
            throw new PluginPackageException(NeedsNewerHost);
        if (!files.Contains($"{manifest.MainName}.dll")) throw new PluginPackageException(NotAPlugin);

        return new(copy, manifest);
    }

    /// <summary>
    /// 把插件檔解到 <paramref name="folder"/>。先解到同一層的暫時資料夾，全部寫好才改名成 <paramref name="folder"/>。
    /// 失敗的話只刪掉暫時資料夾，不留下解到一半的檔案，也不會動到不是自己建立的資料夾。
    /// </summary>
    /// <param name="folder">要解到哪裡，必須還不存在。上層的資料夾不存在的話會建立。</param>
    /// <exception cref="ArgumentNullException"><paramref name="folder"/> 是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="folder"/> 是磁碟機的根目錄。</exception>
    /// <exception cref="IOException">
    /// <paramref name="folder"/> 已經存在，包含解壓的時候才被別人建立，這時候不會動它。或是寫不進硬碟。
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫進上層的資料夾。</exception>
    /// <exception cref="PluginPackageException">解開的檔案比 zip 目錄寫的大，插件檔被改過。</exception>
    /// <exception cref="InvalidDataException">插件檔的壓縮資料壞掉。</exception>
    /// <exception cref="AggregateException">解壓失敗，暫時資料夾也刪不掉。第一個是解壓的錯誤，第二個是刪除的錯誤。</exception>
    internal void ExtractTo(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("不能解到磁碟機的根目錄。", nameof(folder));

        ExtractTo(target, Path.Combine(parent, $".{Path.GetFileName(target)}-{Guid.NewGuid():N}"), FolderMove.Move);
    }

    /// <summary>和 <see cref="ExtractTo(string)"/> 一樣，暫時資料夾的位置和改名的方式由呼叫的人決定。</summary>
    /// <param name="folder">要解到哪裡，必須還不存在。</param>
    /// <param name="staging">暫時資料夾，要和 <paramref name="folder"/> 在同一個資料夾裡。</param>
    /// <param name="move">把 <paramref name="staging"/> 改名成 <paramref name="folder"/>。</param>
    internal void ExtractTo(string folder, string staging, Action<string, string> move)
    {
        // 先看一次，不用解完才發現。真正擋住的是後面的改名，目的地已經存在的話會失敗
        if (Path.Exists(folder)) throw new IOException($"要解壓的資料夾已經存在：{folder}");

        Directory.CreateDirectory(staging);
        try
        {
            using (var zip = new ZipArchive(new MemoryStream(_bytes, writable: false), ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries) Extract(entry, staging);
            }

            move(staging, folder);
        }
        catch (Exception error)
        {
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("插件檔解壓失敗，暫時資料夾也刪不掉。", error, cleanup);
            }

            throw;
        }
    }

    // zip 結尾的目錄資訊寫的項目數，有 zip64 的版本就一起看，取最大的。找不到的話是 0，交給 ZipArchive 判斷是不是 zip。
    // ZipArchive 認的如果是另一份，後面 CheckEntries 數 Entries 的時候還是會擋
    private static ulong DeclaredEntryCount(ReadOnlySpan<byte> zip)
    {
        // 結尾的目錄資訊後面可以接最長 65535 bytes 的註解，所以從後面往前找
        var last = zip.Length - EndLength;
        for (var at = last; at >= 0 && at >= last - ushort.MaxValue; at--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip[at..]) != EndSignature) continue;

            ulong count = Math.Max(BinaryPrimitives.ReadUInt16LittleEndian(zip[(at + 8)..]), BinaryPrimitives.ReadUInt16LittleEndian(zip[(at + 10)..]));
            var locator = at - Zip64LocatorLength;
            if (locator >= 0 && BinaryPrimitives.ReadUInt32LittleEndian(zip[locator..]) == Zip64LocatorSignature)
            {
                var record = BinaryPrimitives.ReadUInt64LittleEndian(zip[(locator + 8)..]);
                if (zip.Length >= Zip64EndLength && record <= (ulong)(zip.Length - Zip64EndLength)
                    && BinaryPrimitives.ReadUInt32LittleEndian(zip[(int)record..]) == Zip64EndSignature)
                {
                    var onThisDisk = BinaryPrimitives.ReadUInt64LittleEndian(zip[((int)record + 24)..]);
                    var total = BinaryPrimitives.ReadUInt64LittleEndian(zip[((int)record + 32)..]);
                    count = Math.Max(count, Math.Max(onThisDisk, total));
                }
            }

            return count;
        }

        return 0;
    }

    private static ZipArchive Open(byte[] bytes)
    {
        ZipArchive? zip = null;
        try
        {
            zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);

            // 讀 Entries 時丟的例外，和建構式丟的一樣當成不是插件檔
            _ = zip.Entries;
            return zip;
        }
        catch (Exception ex)
        {
            zip?.Dispose();
            if (ex is InvalidDataException) throw new PluginPackageException(NotAPlugin);
            throw;
        }
    }

    // 回傳不是資料夾的項目的路徑，用 / 分開
    private static HashSet<string> CheckEntries(IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        if (entries.Count > MaxEntries) throw new PluginPackageException(TooLarge);

        // 名稱不分大小寫：Windows 上 a.dll 和 A.DLL 是同一個檔案，後一個會蓋掉前一個
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in entries)
        {
            var name = Normalize(entry.FullName);
            if (name.Length > MaxPathLength || !IsSafe(name) || IsLink(entry) || !names.Add(name.TrimEnd('/')))
                throw new PluginPackageException(UnsafePath);

            // 用減的比，目錄寫的大小再大都不會溢位
            if (entry.Length < 0 || entry.Length > MaxUnpackedBytes - total) throw new PluginPackageException(TooLarge);
            total += entry.Length;

            // 加密和 .NET 不支援的壓縮方式要在使用者按「安裝」之前發現。Open 只讀標頭，還沒有解壓
            if (entry.IsEncrypted || !CanOpen(entry)) throw new PluginPackageException(NotAPlugin);

            if (!name.EndsWith('/')) files.Add(name);
            for (var slash = name.IndexOf('/'); slash > 0; slash = name.IndexOf('/', slash + 1))
                folders.Add(name[..slash]);
        }

        // 同時有 sub 檔案和 sub/a.txt 的話，解壓時檔案和資料夾會搶同一個位置
        if (files.Overlaps(folders)) throw new PluginPackageException(UnsafePath);

        return files;
    }

    private static bool CanOpen(ZipArchiveEntry entry)
    {
        try
        {
            entry.Open().Dispose();
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static PluginManifest ReadManifest(IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        var entry = entries.FirstOrDefault(e => string.Equals(Normalize(e.FullName), PluginManifest.FileName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Length > PluginManifest.MaxBytes) throw new PluginPackageException(NotAPlugin);

        // 目錄寫的大小可能是假的，所以實際讀的時候也限制長度
        var buffer = new byte[PluginManifest.MaxBytes + 1];
        int count;
        try
        {
            using var data = entry.Open();
            count = data.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (InvalidDataException)
        {
            throw new PluginPackageException(NotAPlugin);
        }

        if (count > PluginManifest.MaxBytes) throw new PluginPackageException(NotAPlugin);
        return PluginManifest.Parse(buffer.AsSpan(0, count));
    }

    private static void Extract(ZipArchiveEntry entry, string root)
    {
        var name = Normalize(entry.FullName);

        // Read 檢查過了。寫檔之前再算一次實際的位置，前面的規則漏掉什麼也不會寫到外面
        var path = PathInside(root, name) ?? throw new PluginPackageException(UnsafePath);
        if (name.EndsWith('/'))
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var source = entry.Open();
        using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);

        // 目錄寫的大小可能是假的。每個項目最多寫到它說的大小，加起來就不會超過 Read 檢查過的上限
        var buffer = new byte[81920];
        var checksum = new Crc32();
        long written = 0;
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            written += read;
            if (written > entry.Length) throw new PluginPackageException(NotAPlugin);
            checksum.Append(buffer.AsSpan(0, read));
            target.Write(buffer, 0, read);
        }

        // .NET 10.0.16 起，讀到目錄寫的大小就停，比寫的大的項目只能靠檢查碼發現
        if (written != entry.Length || checksum.GetCurrentHashAsUInt32() != entry.Crc32) throw new PluginPackageException(NotAPlugin);
    }

    // zip 規定用 /，但是 Windows 做的 zip 可能用 \，Windows 解壓時兩個都當成資料夾的分隔
    private static string Normalize(string name) => name.Replace('\\', '/');

    private static bool IsSafe(string name)
    {
        if (name.Length == 0 || name[0] == '/') return false;

        var segments = (name.EndsWith('/') ? name[..^1] : name).Split('/');
        return segments.All(IsSafeSegment) && PathInside(CheckRoot, name) is not null;
    }

    // Windows 會拿掉結尾的 . 和空白，a.dll. 和 a.dll 會寫到同一個檔案，躲過重複名稱的檢查
    // : 在 Windows 是磁碟機代號或 alternate data stream
    private static bool IsSafeSegment(string segment) =>
        segment.Length > 0
        && segment is not ("." or "..")
        && !segment.EndsWith('.') && !segment.EndsWith(' ')
        && !segment.AsSpan().ContainsAny(ForbiddenCharacters)
        && !FileNames.IsDeviceName(segment);

    private static bool IsLink(ZipArchiveEntry entry) => ((entry.ExternalAttributes >> 16) & UnixFileType) == UnixSymbolicLink;

    // 回傳 name 在 root 裡面的完整路徑，跑到 root 外面或就是 root 的話回傳 null
    private static string? PathInside(string root, string name)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(prefix, name));
        return full.Length > prefix.Length && full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
