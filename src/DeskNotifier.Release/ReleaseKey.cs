using System.Security.Cryptography;

namespace DeskNotifier.Release;

/// <summary>
/// 維護者簽插件索引用的私鑰：P-256 金鑰，用密碼加密存成 PKCS#8 PEM 檔，只放在維護者自己的電腦。
/// 放在 git repo 裡的金鑰檔一律不讀也不寫，避免不小心 commit 出去。
/// </summary>
internal static class ReleaseKey
{
    // OWASP 對 PBKDF2-HMAC-SHA256 建議的次數，一次大約半秒，猜密碼的人每猜一次也要這麼久
    private const int Iterations = 600_000;

    private const int PasswordTimes = 3;

    /// <summary>產生新的金鑰，用 <paramref name="password"/> 加密寫到 <paramref name="path"/>。</summary>
    /// <returns>公鑰（SubjectPublicKeyInfo 的 DER），要放進主程式的公鑰清單。</returns>
    /// <exception cref="InvalidOperationException">檔案已經存在，或路徑在 git repo 裡。</exception>
    /// <exception cref="IOException">寫不進去。</exception>
    public static byte[] Create(string path, string password)
    {
        RefuseInsideRepository(path);
        if (File.Exists(path) || Directory.Exists(path)) throw new InvalidOperationException($"{path} 已經有東西了，沒有蓋掉。");

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, Iterations));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // CreateNew：檢查完到寫檔之間有人放了同名的檔案，也不會蓋掉
        using (var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write))) writer.Write(pem);
        return key.ExportSubjectPublicKeyInfo();
    }

    /// <summary>用 <paramref name="password"/> 讀 <see cref="Create"/> 產生的金鑰檔。</summary>
    /// <exception cref="InvalidOperationException">找不到檔案、密碼不對、檔案壞了，或路徑在 git repo 裡。</exception>
    public static ECDsa Load(string path, string password)
    {
        RefuseInsideRepository(path);
        string pem;
        try
        {
            pem = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException($"找不到金鑰檔：{path}", ex);
        }

        var key = ECDsa.Create();
        try
        {
            key.ImportFromEncryptedPem(pem, password);
            return key;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            key.Dispose();
            throw new InvalidOperationException("讀不了金鑰檔：密碼不對，或檔案不是 keygen 產生的。", ex);
        }
    }

    /// <summary>和 <see cref="Load"/> 一樣，並確認主程式信任這把金鑰，不然簽出去主程式不會接受。</summary>
    /// <param name="path">金鑰檔。</param>
    /// <param name="password">金鑰檔的密碼。</param>
    /// <param name="trustedKeys">主程式內建的公鑰清單。</param>
    /// <exception cref="InvalidOperationException">讀不了金鑰檔，或公鑰不在清單裡。</exception>
    public static ECDsa LoadTrusted(string path, string password, IReadOnlyList<ReadOnlyMemory<byte>> trustedKeys)
    {
        var key = Load(path, password);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        if (trustedKeys.Any(trusted => trusted.Span.SequenceEqual(publicKey))) return key;

        key.Dispose();
        throw new InvalidOperationException("這把金鑰的公鑰不在主程式的公鑰清單裡，簽出去主程式不會接受");
    }

    /// <summary>問密碼，然後和 <see cref="LoadTrusted"/> 一樣。打錯了可以再打，最多 3 次。</summary>
    /// <param name="path">金鑰檔。</param>
    /// <param name="maintainer">問密碼。</param>
    /// <param name="output">告訴維護者打錯了。</param>
    /// <param name="trustedKeys">主程式內建的公鑰清單。</param>
    /// <exception cref="InvalidOperationException">密碼打錯 3 次、讀不了金鑰檔，或公鑰不在清單裡。</exception>
    public static ECDsa Ask(string path, IMaintainer maintainer, TextWriter output, IReadOnlyList<ReadOnlyMemory<byte>> trustedKeys)
    {
        for (var time = 1; ; time++)
        {
            try
            {
                return LoadTrusted(path, maintainer.Password(), trustedKeys);
            }
            catch (InvalidOperationException ex) when (ex.InnerException is CryptographicException && time < PasswordTimes)
            {
                output.WriteLine($"{ex.Message}再打一次。");
            }
        }
    }

    /// <summary><paramref name="path"/> 往上找得到 <c>.git</c>（資料夾，或 worktree 和 submodule 用的檔案）。</summary>
    public static bool IsInsideRepository(string path)
    {
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(path)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var git = Path.Combine(folder, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return true;
        }

        return false;
    }

    private static void RefuseInsideRepository(string path)
    {
        if (IsInsideRepository(path))
            throw new InvalidOperationException($"金鑰檔在 git repo 裡面，不小心 commit 就外流了。請放到 repo 外面，例如另一顆磁碟：{path}");
    }
}
