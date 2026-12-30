namespace DeskNotifier.Release;

/// <summary>發布時要維護者回答的事。都在最前面問完，後面就不用守著。測試換成假的。</summary>
internal interface IMaintainer
{
    /// <summary>問一個是非題，預設是不要。</summary>
    /// <returns>回答要。</returns>
    bool Confirm(string question);

    /// <summary>問金鑰的密碼。</summary>
    string Password();
}
