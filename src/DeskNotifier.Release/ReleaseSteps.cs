using DeskKit.Core.Updates;

namespace DeskNotifier.Release;

/// <summary>失敗時要不要自己再試一次。</summary>
internal enum StepRetry
{
    /// <summary>不管什麼原因都再試。</summary>
    Always,

    /// <summary>網路斷線這類原因才再試。其他的要先處理，馬上重跑一定還是失敗。</summary>
    OnlyTemporary,

    /// <summary>重跑的結果一定一樣。</summary>
    Never,
}

/// <summary>發布的一步。</summary>
/// <param name="Id">存進進度紀錄的名稱，不能改。</param>
/// <param name="Name">畫面上的名稱。</param>
/// <param name="Help">失敗而且原因沒有寫怎麼處理時，用這一句。</param>
/// <param name="RunAsync">做這一步。</param>
internal sealed record ReleaseStep(string Id, string Name, string Help, Func<Task> RunAsync)
{
    public StepRetry Retry { get; init; } = StepRetry.Always;

    /// <summary>開始之前清掉上次做到一半的東西。做到一半可能是失敗，也可能是關掉視窗。</summary>
    public Action? CleanUp { get; init; }

    /// <summary>接著做的時候也要再做一次，例如檢查環境。</summary>
    public bool AlwaysRuns { get; init; }
}

/// <summary>照順序做每一步，把做到哪裡存下來。失敗時照一開始的回答自動重試一次。</summary>
/// <param name="board">畫面。</param>
/// <param name="log">紀錄檔。</param>
/// <param name="progress">做到哪裡。</param>
/// <param name="folder">進度紀錄存在這裡。null 是不存，只打包不上傳時用。</param>
internal sealed class StepRunner(StepBoard board, TextWriter log, ReleaseProgress progress, string? folder)
{
    /// <param name="steps">全部的步驟。</param>
    /// <param name="start">從哪裡開始。</param>
    /// <param name="state">GitHub 上現在有什麼，失敗時寫給維護者看。</param>
    /// <exception cref="InvalidOperationException">有一步失敗，已經寫在畫面和進度紀錄裡。</exception>
    public async Task RunAsync(IReadOnlyList<ReleaseStep> steps, ReleaseStart start, Func<string> state)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (progress.Has(step.Id) && !step.AlwaysRuns)
            {
                if (start != ReleaseStart.Again) board.AlreadyDone(i + 1, steps.Count, step.Name);
                continue;
            }

            await RunAsync(step, i + 1, steps.Count, start, state);
        }
    }

    private async Task RunAsync(ReleaseStep step, int number, int of, ReleaseStart start, Func<string> state)
    {
        var failed = progress.Failure is { } last && last.Id == step.Id ? last : null;
        var isAgain = start == ReleaseStart.Again && failed is not null;
        var retries = isAgain ? failed!.Retries + 1 : 0;
        var hasRetried = isAgain;

        // 前面的檢查再做一次是為了確認程式沒有變，沒問題的話不用列出來
        var isQuiet = start == ReleaseStart.Again && !isAgain && progress.Has(step.Id);
        (progress.Step, progress.Failure) = (isQuiet ? progress.Step : step.Name, isQuiet ? progress.Failure : null);
        Save();

        for (var name = isAgain ? "重試" : null; ; name = "自動重試")
        {
            log.WriteLine($"== {number}/{of} {step.Name}{(name is null ? "" : $"（{name}）")}");
            var row = isQuiet ? null : board.Start(name is null ? number : null, of, name ?? step.Name);
            try
            {
                step.CleanUp?.Invoke();
                await step.RunAsync();
                row?.Done();
                if (!progress.Has(step.Id)) progress.Done.Add(step.Id);
                Save();
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                (row ?? board.Start(number, of, step.Name)).Failed();
                var problem = ex as ReleaseProblem;
                log.WriteLine(ex.Message);
                if (problem?.Details is { } details) log.WriteLine(details);
                foreach (var test in problem?.FailedTests ?? []) if (!progress.FailedTests.Contains(test)) progress.FailedTests.Add(test);

                if (progress.AutoRetry && !hasRetried && CanRetry(step, ex))
                {
                    (hasRetried, isQuiet) = (true, false);
                    retries++;
                    continue;
                }

                var reason = problem?.Reason ?? (ex is InvalidOperationException ? ex.Message : $"讀寫檔案失敗：{ex.Message}");
                progress.Failure = new StepFailure(step.Id, number, of, step.Name, reason, retries, state(), problem?.Help ?? step.Help);
                progress.Step = step.Name;
                Save();
                board.Note("原因", reason);
                foreach (var test in problem?.FailedTests ?? []) board.Note("", test);
                board.Note("處理方式", progress.Failure.Help);
                throw;
            }
        }
    }

    private static bool CanRetry(ReleaseStep step, Exception ex) => step.Retry switch
    {
        StepRetry.Always => true,
        StepRetry.OnlyTemporary => ex is ReleaseProblem { IsTemporary: true } || ex.InnerException is DownloadException { Failure: DownloadFailure.Network },
        _ => false,
    };

    private void Save()
    {
        if (folder is not null) progress.Save(folder);
    }

    /// <summary>不再重試之後，列出停在哪裡和怎麼處理。</summary>
    public static void Summarize(ReleaseProgress progress, TextWriter output)
    {
        output.WriteLine();
        output.WriteLine("發布未完成");
        output.WriteLine();
        if (progress.Failure is not { } failure)
        {
            Write("停在", progress.Step);
            return;
        }

        Write("失敗步驟", $"{failure.Number}/{failure.Of} {failure.Name}");
        Write("原因", failure.Retries == 0 ? failure.Reason : $"{failure.Reason}（已重試 {failure.Retries} 次）");
        Write("目前狀態", failure.State);
        Write("處理方式", $"{failure.Help}{Environment.NewLine}重新執行 release.bat{(progress.IsUnfinished ? "，選擇「接著做」" : "")}。");
        if (progress.Log is { } log) Write("紀錄檔", log);

        void Write(string label, string text) => output.WriteLine($"{StepBoard.Pad(label, 10)}{text.ReplaceLineEndings(Environment.NewLine + new string(' ', 10))}");
    }
}
