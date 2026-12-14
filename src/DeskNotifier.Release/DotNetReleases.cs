using System.Text.Json;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary>
/// 微軟公布的 .NET 10 版本：最新的是哪一版、哪幾版有安全更新。
/// 安裝檔自己帶著 .NET，使用者更新電腦上的 .NET 也換不到，NuGet 的漏洞檢查也看不到，所以發布時和每天的檢查都拿這份來比。
/// </summary>
internal sealed class DotNetReleases
{
    /// <summary>微軟的版本資料，每次出新版都會更新。</summary>
    public static readonly Uri Address = new("https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json");

    // 2026 年 12 月是 1.3 MB，每個月多一點
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    private readonly IReadOnlyList<Version> _security;

    private DotNetReleases(Version latest, IReadOnlyList<Version> security) => (Latest, _security) = (latest, security);

    /// <summary>最新的正式版。</summary>
    public Version Latest { get; }

    /// <summary>抓目前的版本資料。</summary>
    /// <exception cref="InvalidOperationException">抓不到或讀不懂，訊息可以直接給維護者看。</exception>
    public static async Task<DotNetReleases> GetAsync(Downloader downloader)
    {
        byte[] json;
        try
        {
            json = await downloader.GetBytesAsync(Address, MaxBytes, Timeout);
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"查不到最新的 .NET 是哪一版：{UpdateErrors.Reason(ex)}", ex);
        }

        try
        {
            using var document = JsonDocument.Parse(new MemoryStream(json));
            var latest = Stable(document.RootElement.GetProperty("latest-runtime").GetString())
                ?? throw new JsonException("latest-runtime 不是 10.0 的正式版。");
            var security = document.RootElement.GetProperty("releases").EnumerateArray()
                .Where(release => release.GetProperty("security").GetBoolean())
                .Select(Runtime)
                .OfType<Version>()
                .Order()
                .ToList();
            return new DotNetReleases(latest, security);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException($"微軟的 .NET 版本資料讀不懂（{Address}）：{ex.Message}", ex);
        }
    }

    /// <summary><paramref name="runtime"/> 之後有哪幾版是安全更新，從舊到新。</summary>
    public IReadOnlyList<Version> SecurityUpdatesAfter(Version runtime) => [.. _security.Where(version => version > runtime)];

    /// <summary>從 <c>*.runtimeconfig.json</c> 讀出程式帶著哪一版 .NET。</summary>
    /// <param name="runtimeConfig">檔案內容。</param>
    /// <param name="file">檔名，寫進錯誤訊息。</param>
    /// <exception cref="InvalidOperationException">讀不懂，或程式沒有帶著 .NET。</exception>
    public static Version Included(Stream runtimeConfig, string file)
    {
        try
        {
            using var document = JsonDocument.Parse(runtimeConfig);
            var framework = document.RootElement.GetProperty("runtimeOptions").GetProperty("includedFrameworks").EnumerateArray()
                .Single(framework => framework.GetProperty("name").GetString() == "Microsoft.NETCore.App");
            return Stable(framework.GetProperty("version").GetString()) ?? throw new JsonException("版本不是 10.0 的正式版。");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException($"從 {file} 看不出帶著哪一版 .NET：{ex.Message}", ex);
        }
    }

    // 只更新 SDK 的那幾次沒有 runtime
    private static Version? Runtime(JsonElement release) =>
        release.GetProperty("runtime") is { ValueKind: JsonValueKind.Object } runtime ? Stable(runtime.GetProperty("version").GetString()) : null;

    // 版本號會放進 dotnet publish 的參數，所以和 Version 印出來的一模一樣才收，預覽版也不收
    private static Version? Stable(string? text) =>
        Version.TryParse(text, out var version) && version is { Major: 10, Minor: 0, Build: >= 0, Revision: -1 } && version.ToString() == text ? version : null;
}
