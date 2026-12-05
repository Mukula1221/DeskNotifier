namespace DeskNotifier.Core;

/// <summary>設定檔存不進去時給使用者看的說明。「插件」「設定」畫面和匯入都用這裡的，使用者才看得出是同一件事。</summary>
public static class SettingsMessages
{
    private const string Hint = "可能有別的程式正開著，請再試一次。";

    /// <summary>設定檔存不進去。</summary>
    public const string NotSaved = "設定檔存不進去，" + Hint;

    /// <summary>匯入時設定檔存不進去，什麼都沒有匯入。</summary>
    public const string NotSavedSoNotImported = "設定檔存不進去，沒有匯入。" + Hint;
}
