using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

// packaging/macos/try-update.sh 用的假 GitHub Releases，讓同一台電腦上的 macOS 版照平常的流程更新自己。
// key <資料夾>：產生簽主程式索引的金鑰和網站的憑證，印出金鑰的公鑰，和憑證的 SHA-256。
// serve <資料夾> <安裝檔的資料夾> <版本>：簽好主程式索引，開網站，直到被關掉。
const string Source = "https://localhost:8443/releases";
const string Index = "host-index-macos.json";

switch (args)
{
    case ["key", var folder]:
        CreateKeys(folder);
        return 0;
    case ["serve", var folder, var packages, var version]:
        await ServeAsync(folder, Release(folder, packages, version));
        return 0;
    default:
        Console.Error.WriteLine("用法：key <資料夾>，或 serve <資料夾> <安裝檔的資料夾> <版本>");
        return 1;
}

static void CreateKeys(string folder)
{
    Directory.CreateDirectory(folder);
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllText(Path.Combine(folder, "key.pem"), key.ExportPkcs8PrivateKeyPem());
    Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));

    using var site = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest("CN=localhost", site, HashAlgorithmName.SHA256);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName("localhost");
    request.CertificateExtensions.Add(names.Build());
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: true));
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
    File.WriteAllBytes(Path.Combine(folder, "site.pfx"), certificate.Export(X509ContentType.Pkcs12));
    Console.WriteLine(certificate.GetCertHashString(HashAlgorithmName.SHA256));
}

// 網址的路徑對到內容。格式和 DeskNotifier.Release 產生的一樣，不一樣的話主程式不會採用
static Dictionary<string, byte[]> Release(string folder, string packages, string version)
{
    var index = new JsonObject
    {
        ["format"] = 1,
        ["source"] = Source,
        ["serial"] = Version.Parse(version).Major,
        ["tag"] = $"v{version}",
        ["published"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        ["version"] = version,
        ["notes"] = new JsonArray("自動試用的新版。"),
        ["packages"] = new JsonArray(Listed(packages, $"DeskNotifierApp-{version}-osx-full.nupkg", "full")),
        ["setup"] = Listed(packages, "DeskNotifierApp-macOS-Setup.pkg"),
        ["portable"] = Listed(packages, "DeskNotifierApp-macOS-Portable.zip"),
        ["system"] = "macos",
    };
    var json = Encoding.UTF8.GetBytes(index.ToJsonString());

    using var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(Path.Combine(folder, "key.pem")));
    var signature = Convert.ToBase64String(key.SignData(json, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    var files = Directory.GetFiles(packages).ToDictionary(path => $"/releases/download/v{version}/{Path.GetFileName(path)}", File.ReadAllBytes);
    files[$"/releases/latest/download/{Index}"] = json;
    files[$"/releases/download/v{version}/{Index}.sig"] = Encoding.ASCII.GetBytes(signature);
    return files;
}

static JsonObject Listed(string folder, string file, string? kind = null)
{
    var content = File.ReadAllBytes(Path.Combine(folder, file));
    var listed = new JsonObject();
    if (kind is not null) listed["kind"] = kind;
    listed["file"] = file;
    listed["size"] = content.Length;
    listed["sha256"] = Convert.ToHexStringLower(SHA256.HashData(content));
    return listed;
}

static async Task ServeAsync(string folder, Dictionary<string, byte[]> files)
{
    using var certificate = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(folder, "site.pfx"), password: null);
    using var listener = new TcpListener(IPAddress.Loopback, new Uri(Source).Port);
    listener.Start();
    Console.WriteLine($"{Source} 開好了");
    while (true) _ = AnswerAsync(await listener.AcceptTcpClientAsync(), certificate, files);
}

static async Task AnswerAsync(TcpClient client, X509Certificate2 certificate, Dictionary<string, byte[]> files)
{
    try
    {
        using var connection = client;
        await using var stream = new SslStream(connection.GetStream());
        await stream.AuthenticateAsServerAsync(certificate);
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var path = (await reader.ReadLineAsync())?.Split(' ') is [_, var asked, ..] ? asked : "";
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
        {
        }

        var found = files.TryGetValue(path, out var content);
        Console.WriteLine($"{(found ? "給了" : "沒有")} {path}");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {(found ? "200 OK" : "404 Not Found")}\r\nContent-Length: {content?.Length ?? 0}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(content ?? []);
    }
    catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
    {
        // 程式中途取消下載，或不接受憑證。印出來才知道為什麼更新不了
        Console.WriteLine($"連線中斷：{ex.Message}");
    }
}
