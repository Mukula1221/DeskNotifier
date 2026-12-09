using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using DeskNotifier.SandboxProbe;
using Microsoft.Win32;

if (args.Length > 1 && args[0] == "--check") return ChildChecks.Run(args);
return Experiments.Run(args);

/// <summary>
/// 主程式那一邊：建一個測試用的 AppContainer，把同一支程式分別用一般權限和關在沙箱裡開出來，比較做不做得到。
/// 報告不印路徑、主機名稱和讀到的內容，可以直接貼進文件。
/// </summary>
internal static class Experiments
{
    private const string ProfileName = "DeskNotifier.SandboxProbe";
    private const string CredentialTarget = "DeskNotifierSandboxProbe/test";
    private const string RegistryKey = @"Software\DeskNotifierSandboxProbe";

    public static int Run(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var plugins = new List<string>();
        var targets = new List<(string Host, int Port)>();
        var url = "https://api.nuget.org/v3/index.json";
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--plugin": plugins.Add(args[i + 1]); break;
                case "--url": url = args[i + 1]; break;
                case "--target":
                    var parts = args[i + 1].Split(':');
                    targets.Add((parts[0], int.Parse(parts[1])));
                    break;
                default: throw new ArgumentException($"看不懂的參數：{args[i]}");
            }
        }

        var exe = Environment.ProcessPath!;
        var app = Path.GetDirectoryName(exe)!;
        var root = Path.GetDirectoryName(app)!;
        var privateFolder = Directory.CreateDirectory(Path.Combine(root, "private")).FullName;
        var loaded = ExtractPlugins(plugins, Directory.CreateDirectory(Path.Combine(root, "plugins")).FullName);

        SandboxLauncher box;
        try
        {
            box = SandboxLauncher.Create(ProfileName, exe);
        }
        catch (COMException e)
        {
            Console.WriteLine($"E01 一般帳號建立 AppContainer：做不到（0x{e.HResult:X8}）");
            return 1;
        }

        Console.WriteLine("E01 一般帳號建立 AppContainer：做得到");
        using (box)
        {
            WriteTestCredential();
            try
            {
                RunAll(box, app, root, privateFolder, loaded, url, targets);
            }
            finally
            {
                Native.CredDeleteW(CredentialTarget, Native.CredTypeGeneric, 0);
                Registry.CurrentUser.DeleteSubKeyTree(RegistryKey, throwOnMissingSubKey: false);
                File.Delete(TempFile);
            }
        }
        Console.WriteLine("已刪除測試用的 AppContainer、測試密碼和測試機碼。");
        return 0;
    }

    private static string TempFile => Path.Combine(Path.GetTempPath(), "desk-notifier-sandbox-probe.txt");

    private static void RunAll(SandboxLauncher box, string app, string root, string privateFolder,
        List<(string Name, string Folder, string Main)> plugins, string url, List<(string Host, int Port)> targets)
    {
        const Isolation none = Isolation.None, container = Isolation.AppContainer;
        string Both(string check, JobLimits? limits = null) =>
            $"{Describe(box.Run(none, check, limits: limits))} | {Describe(box.Run(container, check, limits: limits))}";

        Header("一般程式", "AppContainer");
        Row("E02", "還沒開放資料夾就啟動", Both("start"));
        Grant(app, box.Sid);
        Grant(Path.Combine(root, "plugins"), box.Sid);
        Row("E03", "開放程式資料夾之後啟動", Both("start"));
        Row("E04", "LPAC 啟動", $"— | {Describe(box.Run(Isolation.Lpac, "start"))}");

        var note = Path.Combine(privateFolder, "note.txt");
        File.WriteAllText(note, "probe");
        Row("E05", "讀認證管理員裡的測試密碼", Both($"cred {CredentialTarget}"));
        Row("E06", "讀沒開放的資料夾裡的檔案", Both($"read \"{note}\""));
        Row("E07", "列出使用者資料夾", Both($"list \"{Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\""));

        var written = Path.Combine(privateFolder, "written.txt");
        var normalWrite = Describe(box.Run(none, $"write \"{written}\""));
        File.Delete(written);
        var boxWrite = Describe(box.Run(container, $"write \"{written}\""));
        Row("E08", "寫進沒開放的資料夾", $"{normalWrite} | {boxWrite}{(File.Exists(written) ? "，但檔案出現了" : "")}");
        File.Delete(written);

        var normalRegistry = Describe(box.Run(none, $"reg {RegistryKey}"));
        Registry.CurrentUser.DeleteSubKeyTree(RegistryKey, throwOnMissingSubKey: false);
        var boxRegistry = Describe(box.Run(container, $"reg {RegistryKey}"));
        using (var key = Registry.CurrentUser.OpenSubKey(RegistryKey))
            Row("E09", "在 HKCU\\Software 建登錄機碼", $"{normalRegistry} | {boxRegistry}{(key is null ? "" : "，但機碼出現了")}");
        Registry.CurrentUser.DeleteSubKeyTree(RegistryKey, throwOnMissingSubKey: false);

        Row("E10", "打開主程式的記憶體", Both($"mem {Environment.ProcessId}"));
        Row("E11", "寫進 %TEMP%", Both($"write \"{TempFile}\""));
        File.Delete(TempFile);
        Row("E12", "寫進 AppContainer 自己的資料夾", Both($"write \"{Path.Combine(box.OwnFolder(), "probe.txt")}\""));
        Row("E13", "連 named pipe（權限有開放給 AppContainer）", $"{Pipe(box, none, true)} | {Pipe(box, container, true)}");
        Row("E14", "連 named pipe（權限沒開放）", $"{Pipe(box, none, false)} | {Pipe(box, container, false)}");

        var onlyOne = new JobLimits(1, null);
        Row("E15", "再開一個程式（沒有 job）", Both("spawn"));
        Row("E16", "再開一個程式（job 只准一個）", Both("spawn", onlyOne));
        Row("E17", "主程式關掉 job，子程式跟著結束", $"{KillOnClose(box, none)} | {KillOnClose(box, container)}");
        Row("E18", "沒有記憶體上限，要 600 MB", Both("alloc 600"));
        Row("E19", "job 上限 300 MB，要 600 MB", Both("alloc 600", new JobLimits(1, 300UL * 1024 * 1024)));

        SecurityIdentifier[] internet = [Capability.InternetClient];
        SecurityIdentifier[] internetAndPrivate = [Capability.InternetClient, Capability.PrivateNetwork];
        string Network(string check) => string.Join(" | ",
            Describe(box.Run(none, check)),
            Describe(box.Run(container, check)),
            Describe(box.Run(container, check, internet)),
            Describe(box.Run(container, check, internetAndPrivate)),
            Describe(box.Run(Isolation.Lpac, check, internetAndPrivate)));

        Console.WriteLine();
        Header("一般程式", "沒給網路權限", "internetClient", "internetClient＋privateNetworkClientServer", "LPAC＋兩種網路權限");
        Row("N01", "HTTPS 連公開網站", Network($"http {url}"));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            Row("N02", "連本機 127.0.0.1", Network($"tcp 127.0.0.1 {((IPEndPoint)listener.LocalEndpoint).Port}"));
        }
        finally
        {
            listener.Stop();
        }
        for (var i = 0; i < targets.Count; i++)
            Row($"N{i + 3:00}", $"TCP 連目標 {i + 1}", Network($"tcp {targets[i].Host} {targets[i].Port}"));

        Console.WriteLine();
        Header("一般程式", "AppContainer", "LPAC");
        for (var i = 0; i < plugins.Count; i++)
        {
            var check = $"plugin \"{plugins[i].Folder}\" {plugins[i].Main}";
            Row($"L{i + 1:00}", $"載入 {plugins[i].Name} 插件",
                $"{Describe(box.Run(none, check))} | {Describe(box.Run(container, check))} | {Describe(box.Run(Isolation.Lpac, check))}");
        }
    }

    private static string Pipe(SandboxLauncher box, Isolation isolation, bool allowContainer)
    {
        var name = $"desk-notifier-sandbox-probe-{Guid.NewGuid():N}";
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        if (allowContainer)
            security.AddAccessRule(new PipeAccessRule(box.Sid, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        var answering = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(stop.Token);
            using var reader = new StreamReader(server, leaveOpen: true);
            using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
            if (await reader.ReadLineAsync(stop.Token) == "ping") await writer.WriteLineAsync("pong");
        });
        var outcome = box.Run(isolation, $"pipe {name}");
        stop.Cancel();
        try
        {
            answering.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // 子程式沒連進來，等待被取消。結果看子程式的結束代碼
        }
        return Describe(outcome);
    }

    private static string KillOnClose(SandboxLauncher box, Isolation isolation)
    {
        using var child = box.Start(isolation, "sleep 60", limits: new JobLimits(1, null));
        if (child.Outcome is { } failed) return Describe(failed);
        Thread.Sleep(TimeSpan.FromSeconds(1));
        child.CloseJob();
        return child.HasExitedWithin(TimeSpan.FromSeconds(3)) ? "跟著結束" : "還在跑";
    }

    private static List<(string Name, string Folder, string Main)> ExtractPlugins(List<string> packages, string pluginsFolder)
    {
        var result = new List<(string, string, string)>();
        foreach (var package in packages)
        {
            var folder = Path.Combine(pluginsFolder, Path.GetFileNameWithoutExtension(package));
            ZipFile.ExtractToDirectory(package, folder, overwriteFiles: true);
            var main = Path.GetFileName(Directory.GetFiles(folder, "*.deps.json").Single())[..^".deps.json".Length];
            result.Add((main, folder, main));
        }
        return result;
    }

    private static void WriteTestCredential()
    {
        var secret = Encoding.Unicode.GetBytes($"probe-{Guid.NewGuid()}");
        var pinned = GCHandle.Alloc(secret, GCHandleType.Pinned);
        try
        {
            var credential = new Native.Credential
            {
                Type = Native.CredTypeGeneric,
                TargetName = CredentialTarget,
                CredentialBlobSize = (uint)secret.Length,
                CredentialBlob = pinned.AddrOfPinnedObject(),
                Persist = Native.CredPersistSession,
                UserName = "probe",
            };
            if (!Native.CredWriteW(ref credential, 0))
                throw new InvalidOperationException($"寫測試密碼失敗：{Marshal.GetLastWin32Error()}");
        }
        finally
        {
            pinned.Free();
        }
    }

    private static void Grant(string folder, SecurityIdentifier sid)
    {
        var directory = new DirectoryInfo(folder);
        var acl = directory.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    private static void Header(params string[] columns)
    {
        Console.WriteLine($"| 編號 | 測什麼 | {string.Join(" | ", columns)} |");
        Console.WriteLine($"|---|---|{string.Concat(columns.Select(_ => "---|"))}");
    }

    private static void Row(string id, string what, string results) => Console.WriteLine($"| {id} | {what} | {results} |");

    private static string Describe(Outcome outcome) => !outcome.Started
        ? $"開不起來（{outcome.StartError}）"
        : outcome.Code switch
        {
            0 => "做得到",
            5 => "被拒絕（5）",
            1168 => "找不到（1168）",
            10013 => "連線被擋（10013）",
            10060 => "逾時（10060）",
            11001 => "找不到主機（11001）",
            ChildChecks.HttpFailed => "HTTP 失敗",
            ChildChecks.TimedOut => "逾時",
            ChildChecks.OutOfMemory => "記憶體不夠",
            ChildChecks.PluginNotLoaded => "插件載入失敗",
            ChildChecks.WrongAnswer => "回覆不對",
            ChildChecks.ChildFailed => "子程式失敗",
            ChildChecks.Unexpected => "其他錯誤",
            // 0x8000808x 是 .NET 啟動程式的錯誤，通常是讀不到 .NET 執行環境的檔案
            < 0 => $"程式沒跑起來（0x{outcome.Code:X8}）",
            _ => $"做不到（{outcome.Code}）",
        };
}
