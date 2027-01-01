namespace DeskNotifier.Release;

/// <summary>發布時要維護者回答的事。其他問題由 release.ps1 問。測試換成假的。</summary>
internal interface IMaintainer
{
    /// <summary>問金鑰的密碼。</summary>
    string Password();
}
