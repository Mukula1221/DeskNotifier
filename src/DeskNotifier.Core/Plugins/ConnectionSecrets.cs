using System.ComponentModel;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Forms;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 讀、寫、刪一組連線的密碼。密碼庫的錯誤轉成給使用者看的原因，詳細內容寫進 log。
/// 回傳的原因和 log 裡都沒有密碼。
/// </summary>
internal sealed class ConnectionSecrets(ISecretStore secrets, FileLog log)
{
    // 密碼：這次輸入的優先，沒有的話用存過的。看不到的欄位不給
    public Dictionary<string, string> Read(PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> typed)
    {
        var result = new Dictionary<string, string>();
        foreach (var field in entry.PluginFields.Where(f => f.Kind == FieldKind.Secret && f.IsVisible(values)))
        {
            if ((typed.GetValueOrDefault(field.Key) ?? entry.ReadSecret(field.Key, values)) is { } secret) result[field.Key] = secret;
        }

        return result;
    }

    /// <summary>存使用者這次輸入的密碼。</summary>
    /// <param name="entry">哪一組連線。</param>
    /// <param name="typed">欄位的 key 和輸入的密碼。</param>
    /// <param name="names">欄位的 key 和密碼庫裡的名稱。</param>
    /// <returns>存好了是 null。存不進去的話是接在「沒有全部存好。」後面的原因。</returns>
    public string? Write(PluginEntry entry, IReadOnlyDictionary<string, string> typed, IReadOnlyDictionary<string, string> names)
    {
        try
        {
            foreach (var (key, secret) in typed) secrets.Write(names[key], secret);
            return null;
        }
        catch (ArgumentException)
        {
            // 訊息可能有密碼，不顯示也不記
            return "密碼太長，或有不能存的字元。";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            log.Write(entry.LogSource, ex);
            return "密碼存不進去，詳細內容在 log。";
        }
    }

    /// <summary>刪掉換了伺服器或帳號之後用不到的舊密碼。刪不掉的記到 log。</summary>
    public void DeleteOld(PluginEntry entry, IReadOnlyDictionary<string, string> oldValues, IReadOnlyDictionary<string, string> newValues)
    {
        foreach (var field in entry.PluginFields.Where(f => f.Kind == FieldKind.Secret))
        {
            var oldName = entry.SecretName(field.Key, oldValues);
            if (oldName is null || oldName == entry.SecretName(field.Key, newValues)) continue;

            try
            {
                secrets.Delete(oldName);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
            {
                // 設定已經存好了。舊密碼留在密碼庫，但不會再被拿出來
                log.Write(entry.LogSource, ex);
            }
        }
    }

    /// <summary>刪掉這些連線的全部密碼。有刪不掉的記到 log，其他照樣刪完。</summary>
    /// <param name="pluginId">插件的識別碼，寫進 log。</param>
    /// <param name="connectionIds">要刪的連線。</param>
    /// <returns>全部刪掉是 true。</returns>
    public bool DeleteAll(string pluginId, IEnumerable<string> connectionIds)
    {
        var allDeleted = true;
        foreach (var connectionId in connectionIds)
        {
            try
            {
                secrets.DeleteStartingWith(Prefix(connectionId));
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
            {
                // ArgumentException：設定檔被改過的話，識別碼可能有 * 這種密碼庫不收的字元
                log.Write(PluginEntry.LogSourceOf(pluginId), ex);
                allDeleted = false;
            }
        }

        return allDeleted;
    }

    // 和 SecretNames.ForConnection 的格式一樣。結尾的「/」不能少，不然 demo 會刪到 demo2 的密碼
    private static string Prefix(string connectionId) => $"{SecretNames.ConnectionPrefix}{connectionId}/";
}
