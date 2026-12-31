namespace DeskNotifier.PluginProtocol;

/// <summary>內文的圖片、影片和附件的上限，主程式和插件執行程式用同一份。</summary>
public static class MediaLimits
{
    /// <summary>一則內文最多顯示幾個圖片和影片，後面的維持連結。</summary>
    public const int MaxPerItem = 10;

    /// <summary>要顯示的圖檔最大幾個 byte。</summary>
    public const int MaxImageBytes = 20 * 1024 * 1024;

    /// <summary>圖檔解開前最多幾個像素。5,000 萬像素要 200 MB 記憶體，插件執行程式的上限是 512 MB。</summary>
    public const long MaxSourcePixels = 50_000_000;

    /// <summary>畫出來最寬幾個像素，更寬的照比例縮小。</summary>
    public const int MaxWidth = 1920;

    /// <summary>畫出來最高幾個像素，更高的照比例縮小。</summary>
    public const int MaxHeight = 4000;

    /// <summary>壓縮後最大幾個 byte。轉成 JSON 會變成三分之四倍，要放得進 <see cref="Protocol.MaxMessageBytes"/>。</summary>
    public const int MaxPackedBytes = 2_500_000;

    /// <summary>要在畫面上播的影片最大幾個 byte，整部放在記憶體。</summary>
    public const int MaxVideoBytes = 200 * 1024 * 1024;

    /// <summary>檔案切成一段一段送給主程式，一段幾個 byte。</summary>
    public const int ChunkBytes = 256 * 1024;

    /// <summary>已經切好、主程式還沒收走的最多幾段，再多的話插件要等。</summary>
    public const int MaxWaitingChunks = 8;

    /// <summary>代號最多幾個字，更長的當成沒有代號。</summary>
    public const int MaxReferenceLength = 4096;

    /// <summary>下載檔案時，多久沒有新的資料就當成失敗。</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
}
