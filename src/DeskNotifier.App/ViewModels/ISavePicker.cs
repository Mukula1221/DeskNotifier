namespace DeskNotifier.App.ViewModels;

/// <summary>請使用者選檔案要存在哪裡。</summary>
internal interface ISavePicker
{
    /// <param name="suggestedName">建議的檔名，有副檔名。</param>
    /// <returns>完整路徑。已經有同名的檔案時，使用者同意蓋掉了。取消是 null。</returns>
    Task<string?> PickAsync(string suggestedName);
}
