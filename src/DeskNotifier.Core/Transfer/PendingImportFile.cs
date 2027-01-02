using System.Text.Encodings.Web;
using System.Text.Json;
using DeskKit.Core.Storage;

namespace DeskNotifier.Core.Transfer;

/// <summary>裝好缺的插件、重新啟動之後才要匯入的檔案。</summary>
/// <param name="Json">匯入檔的內容，和使用者選的檔案一樣。</param>
/// <param name="SeenAddresses">使用者在預覽看過的網址，key 是連線的識別碼。給 <see cref="ImportPreview.AddressesNotIn"/> 用。</param>
public sealed record PendingImport(string Json, IReadOnlyDictionary<string, IReadOnlyList<string>> SeenAddresses);

/// <summary>
/// 把 <see cref="PendingImport"/> 留到重新啟動之後，存在資料資料夾的 <see cref="DataFiles.PendingImport"/>。
/// 裡面和設定檔一樣有公司的網址和帳號，所以讀到就刪，也不備份。
/// </summary>
/// <param name="dataFolder">資料資料夾。</param>
public sealed class PendingImportFile(string dataFolder)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
    };

    private readonly string _path = Path.Combine(dataFolder, DataFiles.PendingImport);

    /// <summary>存起來，已經有的話換掉。</summary>
    /// <param name="pending">重新啟動之後要匯入的。</param>
    /// <exception cref="IOException">存不進去。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫。</exception>
    public void Save(PendingImport pending) => AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(pending, Options));

    /// <summary>
    /// 讀出來，同時刪掉檔案。刪不掉就不匯入，不然每次啟動都會再匯入一次，蓋掉使用者後來改的設定。
    /// </summary>
    /// <returns>要接著匯入的。沒有檔案，或檔案壞掉時是 null。</returns>
    /// <exception cref="IOException">讀不到或刪不掉。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限。</exception>
    public PendingImport? Take()
    {
        if (!File.Exists(_path)) return null;
        var content = File.ReadAllBytes(_path);
        File.Delete(_path);
        try
        {
            var pending = JsonSerializer.Deserialize<PendingImport>(content, Options);
            return pending?.SeenAddresses.Values.All(addresses => addresses?.Contains(null!) == false) == true ? pending : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
