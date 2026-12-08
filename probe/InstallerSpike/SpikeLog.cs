namespace DeskNotifier.InstallerSpike;

// 每行：時間、版本、PID、事件、內容，用 tab 分開，sandbox/run-experiments.ps1 照這個格式讀
internal static class SpikeLog
{
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskNotifierSpikeData");

    private static readonly string Version = typeof(SpikeLog).Assembly.GetName().Version!.ToString(3);

    internal static void Write(string what, string detail)
    {
        Directory.CreateDirectory(Folder);
        var line = $"{DateTimeOffset.Now:O}\t{Version}\t{Environment.ProcessId}\t{what}\t{detail}{Environment.NewLine}";
        // 換版本時新舊兩版可能同時寫
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.AppendAllText(Path.Combine(Folder, "spike.log"), line);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(20);
            }
        }
    }
}
