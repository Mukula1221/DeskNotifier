using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「可安裝插件」小視窗：左邊是插件索引裡的每個插件，右邊是選到的插件的介紹和「安裝」。
/// 「插件」畫面更新時一起更新，下載和安裝的狀態才會兩邊一樣。只能在畫面執行緒上使用。
/// </summary>
public sealed partial class PluginStoreViewModel : ObservableObject
{
    private readonly PluginUpdates _updates;
    private AvailablePluginViewModel? _selected;
    private string? _message;
    private bool _canRetry;

    /// <summary>手上沒有插件索引的話馬上抓，不管上次什麼時候抓過，不然小視窗是空的。</summary>
    internal PluginStoreViewModel(PluginsViewModel page, PluginUpdates updates)
    {
        Page = page;
        _updates = updates;
        if (updates.Index is null) _ = updates.CheckAsync(byUser: false);
        Refresh(updates.Offers());
    }

    /// <summary>「插件」畫面。下面那一條和它上方的一樣。</summary>
    public PluginsViewModel Page { get; }

    /// <summary>
    /// 打開時還沒裝的在前面，已經裝的在後面，各自照名稱排。之後順序不變，剛裝好的才不會跑掉。這時候才發布的插件加在最後面。
    /// </summary>
    public ObservableCollection<AvailablePluginViewModel> Items { get; } = [];

    /// <summary>右邊顯示的插件。一個都沒有時是 null。</summary>
    public AvailablePluginViewModel? Selected
    {
        get => _selected;
        private set => SetProperty(ref _selected, value);
    }

    /// <summary>沒有插件可以列時中間的字，例如「讀取中…」。有插件時是 null。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>抓不到插件索引，顯示「再試一次」。</summary>
    public bool CanRetry
    {
        get => _canRetry;
        private set => SetProperty(ref _canRetry, value);
    }

    /// <summary>要關掉小視窗，例如使用者點了系統通知。</summary>
    internal event Action? CloseRequested;

    /// <summary>內容換好了，按鈕可能反灰或不見。</summary>
    internal event Action? Refreshed;

    /// <summary>觸發 <see cref="CloseRequested"/>。</summary>
    internal void RequestClose() => CloseRequested?.Invoke();

    internal void Select(AvailablePluginViewModel? plugin)
    {
        if (ReferenceEquals(plugin, _selected)) return;
        Selected = plugin;
        foreach (var item in Items) item.ShowSelection();
    }

    /// <summary>插件索引、下載或安裝的狀態變了。</summary>
    /// <param name="offers">可以安裝和更新的插件。</param>
    internal void Refresh(IReadOnlyList<PluginOffer> offers)
    {
        var plugins = _updates.Index?.Plugins ?? [];
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (plugins.FirstOrDefault(p => p.Id == Items[i].Id) is { } latest) Items[i].Show(latest, Page.RowsOf(latest.Id), OfferOf(latest));
            else Items.RemoveAt(i);
        }

        var added = plugins.Where(p => Items.All(i => i.Id != p.Id)).Select(p => new AvailablePluginViewModel(this, p, Page.RowsOf(p.Id), OfferOf(p)))
            .OrderBy(p => p.StatusLabel is not null).ThenBy(p => p.Name, StringComparer.CurrentCulture).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
        foreach (var plugin in added) Items.Add(plugin);

        if (_selected is null || !Items.Contains(_selected)) Select(Items.FirstOrDefault());

        var problem = Items.Count > 0 || _updates.IsChecking ? null : _updates.CheckProblem;
        Message = Items.Count > 0 ? null
            : _updates.IsChecking ? "讀取中…"
            : problem is not null ? $"讀不到可安裝的插件：{problem}"
            : "目前沒有可安裝的插件";
        CanRetry = problem is not null;
        Refreshed?.Invoke();

        PluginOffer? OfferOf(IndexedPlugin plugin) => offers.FirstOrDefault(o => o.Latest.Id == plugin.Id);
    }

    /// <summary>換了外觀，圖示的顏色跟著換。</summary>
    internal void ShowTint()
    {
        foreach (var item in Items) item.ShowTint();
    }

    /// <summary>「再試一次」：馬上再抓一次插件索引。</summary>
    [RelayCommand]
    private Task RetryAsync() => _updates.CheckAsync(byUser: false);
}
