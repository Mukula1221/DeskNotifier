# 留言裡的圖片、影片和附件 實作計畫

> 用 superpowers:executing-plans 在主對話一個一個 Task 執行。不派子 agent，不推送，不發布。

**目標：** 閱讀畫面顯示圖片、播影片、列附件，打開時才下載，不存在電腦上。

**設計：** `docs/superpowers/specs/2026-12-31-comment-images-design.md`

**分支：** 三個 repo 的 `feature/comment-images`。

## 共同規則

- 主程式不解圖檔、不解影片。圖檔在 `DeskNotifier.PluginHost` 解，影片交給 `Avalonia.Controls.WebView` 12.1.2。
- 代號（`Reference`）不放密碼和 token。log 不寫代號、網址、檔名。
- 介面只加有預設實作的成員，record 只加有預設值的 init 屬性。
- 畫面文字不寫 Windows。

## 名稱和簽章

| 專案 | 名稱 |
|---|---|
| DeskKit.Core | `RichImage { string? Key }`、`RichVideo(string Text) { string? Key }` |
| DeskKit.UI | `RichTextView.VideoInvoked`，`RichVideoEventArgs.Video` |
| PluginSdk | `ContentMedia(string Address, string Reference, string Name, ContentMediaKind Kind)`、`ContentMediaKind { Image, Video }`、`MessageContent.Media`、`ContentAttachment.Reference`、`ContentAttachment.Checksum`、`ContentChecksum(string Algorithm, string Value)`、`Task<bool> INotifierPlugin.LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)` |
| PluginProtocol | `ImageRequest`、`FileRequest`、`ImageLoaded(long RequestId, ImagePixels Image, string Extension)`、`FileChunk(long RequestId, byte[] Bytes)`、`Done.IsMissing`、`MediaLimits` |
| Core | `PluginManager.LoadImageAsync`、`PluginManager.LoadFileAsync`、`MediaLoader`、`StoredContent.Media` |
| App | `MediaViewerViewModel`、`MediaView`、`AttachmentViewModel`、`IFileSaver`、`VideoPlayer` |

## Task

1. **DeskKit**：`RichVideo` 和 `Key`。
2. **約定和插件執行程式**：新的訊息、下載、解圖、收得慢就停下來等。拿掉收到通知就抓圖的那一套。
3. **Core**：內文檔存代號，拿掉存圖片的檔案，`PluginManager` 和 `MediaLoader`。
4. **放大的畫面**：左右切換、動畫、下載。
5. **影片**：`VideoPlayer`。
6. **附件**：一行一個、下載進度、雜湊碼。
7. **插件**：GitLab、GitHub、Jira、Mattermost、Mail2000 的 `LoadFileAsync`。
8. **收尾**：文件、三個 repo 全部測試、發布出來的資料夾在真的沙箱裡下載和解圖、試用版、重看分支。
