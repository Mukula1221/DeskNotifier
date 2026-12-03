using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DeskNotifier.Probe.Tests;

// 只在本機執行的假信箱主機，收件匣裡只有一封編號 99 的舊信
internal sealed class FakeImapServer : IDisposable
{
    private const string Password = "right";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public FakeImapServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = ServeAsync();
    }

    public int Port { get; }
    public ConcurrentQueue<string> Commands { get; } = new();

    // 模擬 VPN 斷掉：連線還在，但主機不再回應
    public bool IsSilent { get; set; }

    public int SignInAttempts => Commands.Count(c => c.StartsWith("LOGIN ") || c.StartsWith("AUTHENTICATE "));

    public void Dispose() => _listener.Stop();

    private async Task ServeAsync()
    {
        using var tcp = await _listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(tcp.GetStream());
        await tls.AuthenticateAsServerAsync(CreateCertificate());
        using var reader = new StreamReader(tls, Encoding.ASCII);
        await using var writer = new StreamWriter(tls, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };

        await writer.WriteLineAsync("* OK [CAPABILITY IMAP4rev1 AUTH=LOGIN LITERAL+ ID NAMESPACE] ready");
        while (await reader.ReadLineAsync() is { } line)
        {
            var (tag, command) = (line.Split(' ')[0], line[(line.IndexOf(' ') + 1)..]);
            Commands.Enqueue(command);
            if (IsSilent)
            {
                continue;
            }

            foreach (var reply in await ReplyAsync(tag, command, reader, writer))
            {
                await writer.WriteLineAsync(reply);
            }
        }
    }

    private static async Task<string[]> ReplyAsync(string tag, string command, StreamReader reader, StreamWriter writer)
    {
        if (command.StartsWith("AUTHENTICATE "))
        {
            await writer.WriteLineAsync("+ VXNlcm5hbWU6");
            await reader.ReadLineAsync();
            await writer.WriteLineAsync("+ UGFzc3dvcmQ6");
            var password = Encoding.ASCII.GetString(Convert.FromBase64String(await reader.ReadLineAsync() ?? ""));
            return [password == Password ? $"{tag} OK done" : $"{tag} NO refused"];
        }

        return command.Split(' ')[0] switch
        {
            "LOGIN" => [command.Contains(Password) ? $"{tag} OK done" : $"{tag} NO refused"],
            "CAPABILITY" => ["* CAPABILITY IMAP4rev1 AUTH=LOGIN LITERAL+ ID NAMESPACE", $"{tag} OK done"],
            "NAMESPACE" => ["* NAMESPACE ((\"\" \"/\")) NIL NIL", $"{tag} OK done"],
            "LIST" => ["""* LIST (\HasNoChildren) "/" INBOX""", $"{tag} OK done"],
            "EXAMINE" or "SELECT" =>
            [
                """* FLAGS (\Seen)""", "* 1 EXISTS", "* OK [UIDVALIDITY 1] ok", "* OK [UIDNEXT 100] ok",
                $"{tag} OK [{(command.StartsWith("EXAMINE") ? "READ-ONLY" : "READ-WRITE")}] done",
            ],
            "UID" when command.StartsWith("UID SEARCH") => ["* SEARCH 99", $"{tag} OK done"],
            "UID" when command.StartsWith("UID FETCH") => ["* 1 FETCH (UID 99)", $"{tag} OK done"],
            "LOGOUT" => ["* BYE closing", $"{tag} OK done"],
            _ => [$"{tag} OK done"],
        };
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));

        // Windows 的 TLS 不能直接用記憶體裡的私鑰，要匯出再匯入一次
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
