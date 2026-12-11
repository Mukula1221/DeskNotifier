using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskNotifier.Core.Tests;

/// <summary>像檔案總管或防毒軟體開著一個資料夾。.NET 的 API 開不了資料夾，要直接呼叫 Windows。</summary>
internal static class HeldFolder
{
    /// <summary>拿著資料夾本身，關掉回傳的 handle 才放開。</summary>
    /// <param name="folder">要拿著的資料夾。</param>
    /// <param name="share">
    /// 別人還能做的事。沒有 <see cref="FileShare.Delete"/>，資料夾本身就不能刪除或改名。
    /// 再拿掉 <see cref="FileShare.Write"/> 的話，裡面還是可以建資料夾和寫檔案，但是裡面的項目改不了名。
    /// </param>
    public static SafeFileHandle Open(string folder, FileShare share = FileShare.ReadWrite)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        const uint genericRead = 0x80000000;
        const uint backupSemantics = 0x02000000;
        var handle = CreateFileW(folder, genericRead, share, 0, FileMode.Open, backupSemantics, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);
}
