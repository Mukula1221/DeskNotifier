using CommunityToolkit.Mvvm.Input;
using DeskKit.UI;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.App.ViewModels;

public sealed partial class PluginsViewModel
{
    /// <summary>
    /// 「查看可安裝插件」：用 <paramref name="show"/> 打開小視窗，關掉才回來。裝插件不會動到右欄正在改的設定。
    /// </summary>
    /// <param name="show">顯示小視窗，使用者按「重新啟動」時回傳 true。</param>
    public async Task BrowseAsync(Func<PluginStoreViewModel, Task<bool>> show)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (_store is not null || _isBlocked) return;

        _store = new PluginStoreViewModel(this, _updates);
        bool restarts;
        try
        {
            restarts = await show(_store);
        }
        finally
        {
            _store = null;
        }

        if (restarts) Restart();
    }

    /// <summary>關掉「可安裝插件」小視窗，沒有打開的話什麼都不做。正在下載的繼續做完。</summary>
    internal void CloseStore() => _store?.RequestClose();

    /// <summary>
    /// 「從檔案安裝…」：請使用者選插件檔，檢查過再用 <paramref name="confirm"/> 問，按了「安裝」才排進去，重新啟動後裝好。
    /// 不能裝的原因放在 <see cref="InstallProblem"/>。和匯入設定一樣，先等存檔做完，讀檔、檢查和排隊的時候再整頁擋住，
    /// 這段時間也算在 <see cref="IsBusy"/> 裡，匯入設定會等它裝好。
    /// 沒打開開發者選項（<see cref="CanInstallFromFile"/> 是 false）時什麼都不做。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「安裝」時回傳 true。</param>
    public async Task InstallAsync(Func<InstallViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (_isInstalling || _isBlocked || !CanInstallFromFile) return;

        _isInstalling = true;
        InstallProblem = null;
        try
        {
            // 存檔做完前就擋住的話，解開時表單會換成存好的設定，存檔的結果訊息就不見了
            await WaitUntilIdleAsync();

            // 匯入不算在 IsBusy 裡，等的時候匯入可能已經擋住整頁，這次就不做
            if (_isBlocked) return;

            WorkStarted();
            IsBlocked = true;
            try
            {
                InstallProblem = await InstallFileAsync(confirm);
            }
            finally
            {
                IsBlocked = false;
                WorkEnded();
            }

            ShowInstalls();
        }
        finally
        {
            _isInstalling = false;
        }
    }

    /// <summary>
    /// 「移除整個插件…」：用 <paramref name="confirm"/> 問過，按了「移除」才移除左欄選到的插件和它的每一組連線。設定、密碼和通知馬上刪掉，插件的檔案重新啟動後才刪。
    /// 剛從檔案安裝、還沒重新啟動的，等於取消安裝，那一列從左欄消失，改選左欄第一個。
    /// 有還沒存的修改時不問要不要放棄，直接丟掉，因為設定本來就要刪。和「從檔案安裝…」一樣，先等存檔做完，移除時整頁擋住，
    /// 這段時間也算在 <see cref="IsBusy"/> 裡。結果的訊息顯示在右欄標題下面。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「移除」時回傳 true。</param>
    public async Task RemoveAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (_isRemoving || _isBlocked || _selected is not { RemoveTarget: { } target } item) return;
        if (Shown is not PluginMenuViewModel { RemoveState.IsEnabled: true }) return;

        _isRemoving = true;
        try
        {
            if (!await confirm(AskBeforeRemoving(item))) return;

            await WaitUntilIdleAsync();

            // 等的時候匯入可能已經擋住整頁，或使用者換到了別的插件
            if (_isBlocked || !ReferenceEquals(_selected, item)) return;

            ShowRemoveProblem(null);
            WorkStarted();
            IsBlocked = true;
            (bool IsMarked, string? Problem) result;
            try
            {
                result = await RemoveFolderAsync(target.Folder, target.Id);
            }
            finally
            {
                IsBlocked = false;
                WorkEnded();
            }

            // 再按一次移除會找不到這個資料夾。排定移除後又裝了同一個插件時，plugins.json 不再記成排定移除，靠這份才知道這一列已經移除了
            if (result.IsMarked) _removedFolders.Add(target.Folder);
            ShowInstalls();

            // 取消安裝的話，那一列已經不見了，改選了別的插件
            if (!ReferenceEquals(_selected, item)) return;
            if (result.IsMarked) Detail?.Reload();
            ShowRemoveProblem(result.Problem);
        }
        finally
        {
            _isRemoving = false;
        }
    }

    /// <summary>
    /// 「新增一組連線」：替左欄選到的插件多加一組停用的連線，再換到新的那一列，和在左欄點它一樣，有還沒存的修改時先問要不要放棄。
    /// 先等存檔做完。不整頁擋住：解開時表單會換成存好的設定，正在改的這一組還沒存的修改就不見了。存不進去的原因顯示在右欄標題下面。
    /// </summary>
    public async Task AddConnectionAsync()
    {
        if (_isAddingConnection || _isBlocked || _selected is not { Entry: { } entry } item) return;
        if (Shown is not PluginMenuViewModel { AddConnectionState.IsEnabled: true }) return;

        _isAddingConnection = true;
        try
        {
            await WaitUntilIdleAsync();

            // 等的時候匯入可能已經擋住整頁，或使用者換到了別的插件
            if (_isBlocked || !item.IsSameAs(_selected)) return;

            ShowRemoveProblem(null);
            string connectionId;
            WorkStarted();
            try
            {
                using (await _services.ChangeLock.EnterAsync())
                    connectionId = await _plugins.AddConnectionAsync(entry.Info.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, ex);
                ShowRemoveProblem(SettingsMessages.NotSaved);
                return;
            }
            finally
            {
                WorkEnded();
            }

            // 不等 Changed 事件排進畫面執行緒，換過去的時候左欄已經有新的那一列
            Refresh();
            if (item.IsSameAs(_selected)) SelectConnection(connectionId);
        }
        finally
        {
            _isAddingConnection = false;
        }
    }

    // 有好幾組連線時，左欄選到的只是其中一組。只寫那一組的名稱的話，使用者會以為其他的還在
    private ConfirmViewModel AskBeforeRemoving(PluginItemViewModel item)
    {
        List<PluginEntry> connections = [.. _plugins.Plugins.Where(e => item.Entry is { } entry && e.Info.Id == entry.Info.Id)];
        if (connections.Count < 2) return ConfirmViewModel.ForRemovingPlugin(item.Name, item.Install is not null);

        return new ConfirmViewModel(
            $"要移除整個「{connections[0].Info.Name}」插件嗎？",
            $"下面 {connections.Count} 組連線的設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。", "移除")
        {
            Points = [.. connections.Select(c => c.DisplayName)],
        };
    }

    /// <summary>
    /// 「移除這組連線…」：用 <paramref name="confirm"/> 問過，按了「移除」才移除左欄選到的這組連線。設定、密碼、通知和「上次看到哪裡」馬上刪掉，
    /// 左欄那一列消失，改選同一個插件剩下的第一組。和「移除整個插件…」一樣，先等存檔做完，移除時整頁擋住。結果的訊息顯示在右欄標題下面。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「移除」時回傳 true。</param>
    public async Task RemoveConnectionAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (_isRemoving || _isBlocked || _selected is not { Entry: { } entry } item) return;
        if (Shown is not PluginMenuViewModel { ShowsRemoveConnection: true, RemoveConnectionState.IsEnabled: true }) return;

        _isRemoving = true;
        try
        {
            var question = new ConfirmViewModel(
                $"要移除「{item.Name}」這組連線嗎？", "這組連線的設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件和其他連線不受影響。", "移除");
            if (!await confirm(question)) return;

            await WaitUntilIdleAsync();
            if (_isBlocked || !item.IsSameAs(_selected)) return;

            ShowRemoveProblem(null);
            WorkStarted();
            IsBlocked = true;
            string? problem;
            try
            {
                using (await _services.ChangeLock.EnterAsync())
                    problem = await _plugins.ForgetConnectionAsync(entry.ConnectionId) ? null : "這組連線已經移除，但有些密碼刪不掉，詳細內容在 log";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, ex);
                problem = SettingsMessages.NotSaved;
            }
            finally
            {
                IsBlocked = false;
                WorkEnded();
            }

            // 那一列不見的話，Refresh 改選的是左欄第一個，要換回同一個插件剩下的第一組
            Refresh();
            if (!_plugins.Plugins.Contains(entry) && Items.FirstOrDefault(i => i.Entry?.Info.Id == entry.Info.Id) is { } sibling && !sibling.IsSameAs(_selected))
                Show(sibling);
            ShowRemoveProblem(problem);
        }
        finally
        {
            _isRemoving = false;
        }
    }

    /// <summary>「重新啟動」：排隊中的安裝要重新啟動才會裝好。目前的插件有還沒存的修改時，先問要不要放棄。</summary>
    public void Restart()
    {
        if (_isBlocked) return;
        if (Detail?.HasChanges == true)
        {
            SetPending(null, asksBeforeRestart: true);
            return;
        }

        _services.RequestRestart();
    }

    /// <summary>「更新」「安裝」或「再試一次」：排進下載，在背景一次做一個。匯入設定或安裝時整頁擋住，這時候不做。</summary>
    internal void Download(string id)
    {
        if (!_isBlocked) _updates.Download(id);
    }

    /// <summary>主程式會自己更新，「需要更新主程式」旁邊放「更新主程式」。不是安裝版時是 false。</summary>
    internal bool CanUpdateHost => _services.HostUpdates is not null;

    /// <summary>按了「更新主程式」，要換到「設定」畫面的「版本」區塊。</summary>
    internal event Action? HostUpdateRequested;

    /// <summary>觸發 <see cref="HostUpdateRequested"/>。這一頁還沒存的修改留著，換回來時還在。</summary>
    internal void ShowHostUpdate()
    {
        if (_isBlocked) return;
        CloseStore();
        HostUpdateRequested?.Invoke();
    }

    /// <summary>「檢查更新」：馬上抓一次插件索引，不管上次什麼時候抓過。</summary>
    [RelayCommand]
    private Task CheckAsync() => _updates.CheckAsync(byUser: true);

    /// <returns>沒有裝的原因，可以直接顯示。裝好、取消了都是 null。</returns>
    private async Task<string?> InstallFileAsync(Func<InstallViewModel, Task<bool>> confirm)
    {
        byte[]? bytes;
        try
        {
            bytes = await _files.ReadBytesAsync();
        }
        catch (InvalidDataException)
        {
            // 選擇器只在檔案超過 100 MB 時丟這個。和插件檔解開太大用同一句話，使用者才看得出是同一件事
            return PluginPackage.TooLarge;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return SettingsMessages.FileNotRead;
        }

        if (bytes is null) return null;

        InstallViewModel question;
        try
        {
            var package = PluginPackage.Read(bytes, PluginManager.HostVersion);
            question = new InstallViewModel(package, _services.Installer.Check(package, _plugins.Plugins, _plugins.Broken));
        }
        catch (PluginPackageException ex)
        {
            return ex.Message;
        }

        if (!await confirm(question)) return null;

        try
        {
            // 插件檔最大 100 MB，解壓不能卡住畫面
            using (await _services.ChangeLock.EnterAsync())
                await Task.Run(() => _services.Installer.Stage(question.Package));
            return null;
        }
        catch (PluginPackageException ex)
        {
            return ex.Message;
        }
        catch (InvalidDataException ex)
        {
            // 壓縮的資料壞了，檢查時只讀目錄看不出來
            _log.Write(LogSource, ex);
            return PluginPackage.NotAPlugin;
        }
        catch (PluginInstallException ex)
        {
            // Stage 已經記到 log 了
            return ex.Message;
        }
    }

    /// <returns>排定移除了是 true，沒有變或取消安裝是 false。另外回傳要顯示的訊息，沒有的話是 null。</returns>
    private async Task<(bool IsMarked, string? Problem)> RemoveFolderAsync(string folder, string? pluginId)
    {
        try
        {
            // 取消安裝時要刪掉排隊的資料夾，插件檔解開最大 100 MB，不能卡住畫面
            var result = await Task.Run(() => _services.Remover.RemoveAsync(folder, pluginId));
            return result switch
            {
                RemoveResult.SecretsLeft => (true, "插件已經排定移除，但有些密碼刪不掉，詳細內容在 log"),
                RemoveResult.InstallCancelled => (false, null),
                _ => (true, null),
            };
        }
        catch (PluginInstallException ex)
        {
            // PluginInstaller 已經記到 log 了
            return (false, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // PluginRemover 已經記到 log 了。這時候插件已經排定移除，密碼和通知也刪了，只是設定檔裡還留著它的連線
            return (true, "插件已經排定移除，但設定存不進去，詳細內容在 log");
        }
    }

    private void ShowRemoveProblem(string? problem)
    {
        if (Detail is { } detail) detail.ShowProblem(problem);
        else if (_selected is { } item) item.RemoveProblem = problem;
    }
}
