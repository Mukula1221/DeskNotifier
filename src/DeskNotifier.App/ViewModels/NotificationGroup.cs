using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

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
