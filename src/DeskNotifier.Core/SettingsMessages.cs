namespace DeskNotifier.Core;

/// <summary>「插件」「設定」畫面和匯入共用的說明，例如設定檔存不進去。用同一句話，使用者才看得出是同一件事。</summary>
public static class SettingsMessages
{
    private const string Hint = "可能有別的程式正開著，請再試一次。";

    /// <summary>設定檔存不進去。</summary>
    public const string NotSaved = "設定檔存不進去，" + Hint;

    /// <summary>匯入時設定檔存不進去，什麼都沒有匯入。</summary>
    public const string NotSavedSoNotImported = "設定檔存不進去，沒有匯入。" + Hint;

    /// <summary>使用者選的檔案讀不到，例如匯入的設定檔或要安裝的插件檔。</summary>
    public const string FileNotRead = "讀不到檔案，請確認檔案還在，再試一次";
}
