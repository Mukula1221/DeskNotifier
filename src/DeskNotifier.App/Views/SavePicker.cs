using Avalonia.Controls;
using Avalonia.Platform.Storage;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>作業系統的「另存新檔」視窗。</summary>
internal sealed class SavePicker(TopLevel owner) : ISavePicker
{
    public async Task<string?> PickAsync(string suggestedName)
    {
        var picked = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "另存新檔", SuggestedFileName = suggestedName, ShowOverwritePrompt = true,
        });
        return picked?.TryGetLocalPath();
    }
}
