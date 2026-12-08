using System.Diagnostics;
using Velopack;

namespace DeskNotifier.InstallerSpike;

// 安裝檔實驗用的小程式，步驟在 docs/stage4-installer-probe.md
public static class Program
{
    private static readonly string[] RestartArgs = ["--background", "--x", "a b"];

    public static int Main(string[] args)
    {
        var watch = Stopwatch.StartNew();
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => SpikeRegistry.CleanUp())
            .Run();
        var afterRun = watch.Elapsed.TotalMilliseconds;
        var command = args.Length > 0 ? args[0] : "";
        var source = Source(command, args);
        var manager = new UpdateManager(source, new UpdateOptions { AllowVersionDowngrade = command == "goto" });
        var afterManager = watch.Elapsed.TotalMilliseconds;
        var pending = manager.UpdatePendingRestart;
        watch.Stop();
        SpikeLog.Write("started", $"ms={watch.Elapsed.TotalMilliseconds:F1} run={afterRun:F1} manager={afterManager - afterRun:F1} installed={manager.IsInstalled} portable={manager.IsPortable} pending={pending?.Version} path={Environment.ProcessPath} args={string.Concat(args.Select(a => $"[{a}]"))}");

        try
        {
            return command switch
            {
                "update" => Update(manager, apply: args.Length > 3 && args[3] == "apply").GetAwaiter().GetResult(),
                "goto" => GoTo(manager).GetAwaiter().GetResult(),
                "interrupt" => Interrupt(manager, (FolderSource)source).GetAwaiter().GetResult(),
                "stay" => Stay(int.Parse(args[1])),
                "register" => Register(),
                _ => 0,
            };
        }
        catch (Exception e)
        {
            SpikeLog.Write("result", $"fail {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}");
            return 1;
        }
    }

    // update <feed> <hash mode> [apply]
    // goto <feed> <version>
    // interrupt <feed> download|rebuild <ms>
    private static FolderSource Source(string command, string[] args) => command switch
    {
        "update" => new FolderSource(args[1], args[2]),
        "goto" => new FolderSource(args[1], "upper", onlyFull: args[2]),
        "interrupt" => new FolderSource(args[1], args[2] == "download" ? "nodelta" : "upper", slow: args[2] == "download")
        {
            ExitAfterDownloadMs = args[2] == "rebuild" ? int.Parse(args[3]) : null,
        },
        _ => new FolderSource(AppContext.BaseDirectory, "upper"),
    };

    private static async Task<int> Update(UpdateManager manager, bool apply)
    {
        var info = await manager.CheckForUpdatesAsync();
        if (info is null)
        {
            SpikeLog.Write("result", "fail 沒有找到新版");
            return 1;
        }
        await manager.DownloadUpdatesAsync(info);
        SpikeLog.Write("result", $"ok target={info.TargetFullRelease.Version} deltas={info.DeltasToTarget.Length} pending={manager.UpdatePendingRestart?.Version}");
        if (!apply)
            return 0;
        SpikeLog.Write("apply-exit", $"restartArgs={string.Concat(RestartArgs.Select(a => $"[{a}]"))}");
        manager.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: true, restart: true, restartArgs: RestartArgs);
        return 0;
    }

    private static async Task<int> GoTo(UpdateManager manager)
    {
        var info = await manager.CheckForUpdatesAsync();
        if (info is null)
        {
            SpikeLog.Write("result", "fail 沒有找到要換的版本");
            return 1;
        }
        await manager.DownloadUpdatesAsync(info);
        SpikeLog.Write("result", $"ok target={info.TargetFullRelease.Version}");
        manager.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: true, restart: false);
        return 0;
    }

    private static async Task<int> Interrupt(UpdateManager manager, FolderSource source)
    {
        var info = await manager.CheckForUpdatesAsync() ?? throw new InvalidOperationException("沒有找到新版");
        source.ExitAt = () =>
        {
            SpikeLog.Write("result", "ok 中途結束");
            Environment.Exit(3);
        };
        await manager.DownloadUpdatesAsync(info);
        SpikeLog.Write("result", "fail 下載完了才結束，沒有中斷到");
        return 1;
    }

    private static int Stay(int seconds)
    {
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        SpikeLog.Write("result", "ok 等完了，沒有被結束");
        return 0;
    }

    private static int Register()
    {
        SpikeRegistry.Register();
        SpikeLog.Write("result", "ok 登記好了");
        return 0;
    }
}
