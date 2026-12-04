using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DeskKit.Forms;

namespace DeskNotifier.Core;

/// <summary>決定密碼在 <c>ISecretStore</c> 裡的名稱。可以從多個執行緒呼叫。</summary>
public static class SecretNames
{
    /// <summary>
    /// 某一組連線的某個密碼欄位，在這些設定下的名稱，格式是 <c>connection/{connectionId}/{fieldKey}@{綁定}</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 綁定是從伺服器和帳號算出來的，其中一個變了就找不到舊的密碼。所以有人改掉設定檔裡的網址，騙使用者匯入，舊密碼也不會送過去。
    /// 找不到的時候請使用者重新輸入，不要改用別的名稱找。
    /// </para>
    /// <para>
    /// 綁定包含看得到的 <see cref="FieldKind.Url"/> 欄位（主機和 port），以及看得到的 <see cref="SettingField.IsIdentity"/> 欄位（前後的空白不算）。
    /// 沒有值的欄位用 <see cref="SettingField.Default"/>，空的不算在內。密碼欄位一律不算。
    /// </para>
    /// <para><b>算法不能改，改了的話，所有人存過的密碼都找不到。</b></para>
    /// </remarks>
    /// <param name="connectionId">連線的識別碼。</param>
    /// <param name="fieldKey">密碼欄位的 <see cref="SettingField.Key"/>。</param>
    /// <param name="fields">插件的所有欄位，<see cref="SettingField.Key"/> 不能重複。</param>
    /// <param name="values">存好的設定，或畫面上還沒存的內容。</param>
    /// <returns>名稱。看得到的網址欄位有一個不能用時是 null，代表不知道是哪一台伺服器，沒有密碼可以用。不是必填的可以空著。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionId"/> 或 <paramref name="fieldKey"/> 是空字串，或有兩個欄位的 key 一樣。</exception>
    public static string? ForConnection(
        string connectionId, string fieldKey, IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentException.ThrowIfNullOrEmpty(fieldKey);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(values);

        // 看不看得到也要照預設值判斷。不然檔案裡少了「登入方式」，帳號就算看不到，換了帳號還是拿得到舊密碼
        var complete = fields.ToDictionary(f => f.Key, f => values.GetValueOrDefault(f.Key) ?? f.Default);

        var bound = new List<string>();
        foreach (var field in fields.Where(f => f.Kind != FieldKind.Secret && f.IsVisible(complete)))
        {
            var value = complete[field.Key].Trim();
            var isUrl = field.Kind == FieldKind.Url;
            if (value.Length == 0 && !(isUrl && field.IsRequired)) continue;

            if (isUrl)
            {
                if (!TryReadServer(complete, field.Key, out var host, out var port, out var address)) return null;
                bound.AddRange([field.Key, host, port]);

                // 網址也是身分的話，帳號在路徑裡。用整理過的網址，主機的大小寫和結尾的斜線才不算改變
                value = address.TrimEnd('/');
            }

            if (field.IsIdentity) bound.AddRange([field.Key, value]);
        }

        // 每一段前面寫長度，不然「x」「yz」和「xy」「z」接起來一樣
        var text = string.Concat(bound.Select(part => $"{part.Length}:{part}"));
        var hash = Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
        return $"connection/{connectionId}/{fieldKey}@{hash[..16]}";
    }

    private static bool TryReadServer(IReadOnlyDictionary<string, string> values, string key, out string host, out string port, out string address)
    {
        try
        {
            var uri = new FieldValues(values, readSecret: _ => null).Url(key);

            // IdnHost 一定是小寫的 ASCII，也是真正拿去連線的。有些主機名稱到這一步才會丟 UriFormatException
            (host, port, address) = (uri.IdnHost, uri.Port.ToString(CultureInfo.InvariantCulture), uri.AbsoluteUri);
            return true;
        }
        catch (FormatException)
        {
            host = port = address = "";
            return false;
        }
    }
}
