using System.Collections.ObjectModel;
using Avalonia.Collections;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.Core;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>清單裡的一段，例如「今天」或「示範插件」。</summary>
public sealed class NotificationGroup : ObservableObject
{
    private string _title;

    internal NotificationGroup(string key, string title)
    {
        Key = key;
        _title = title;
    }

    /// <summary>段落的名稱。</summary>
    public string Title
    {
        get => _title;
        internal set => SetProperty(ref _title, value);
    }

    /// <summary>這一段的通知，新的在前。</summary>
    public ObservableCollection<NotificationItemViewModel> Items { get; } = [];

    internal string Key { get; }
}
