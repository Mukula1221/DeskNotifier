using System.Security.Cryptography;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 下載一個檔案，存到使用者選的地方，有附上雜湊碼的話順便比對。離開那則通知再回來是同一個物件，還看得到進度和結果。只能在畫面執行緒上使用。
/// </summary>
public sealed class FileDownload : ObservableObject
{
    private const string Starting = "下載中…";
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    private readonly Func<Stream, CancellationToken, Task<string?>> _load;
    private readonly long? _size;
    private readonly ContentChecksum? _given;
    private CancellationTokenSource? _stop;
    private string? _status;
    private bool _isProblem;

    /// <param name="size">檔案多大，算進度用。不知道是 null。</param>
    /// <param name="given">服務或寄件人附上的雜湊碼，沒有是 null。</param>
    /// <param name="load">真正去下載，寫到給的資料流。成功是 null，失敗是給使用者看的原因。</param>
    public FileDownload(long? size, ContentChecksum? given, Func<Stream, CancellationToken, Task<string?>> load)
    {
        ArgumentNullException.ThrowIfNull(load);
        (_size, _given, _load) = (size, given, load);
    }

    /// <summary>正在下載。</summary>
    public bool IsRunning => _stop is not null;

    /// <summary>「下載中 42%」「已下載」「下載失敗：…」，或存好了但是雜湊碼對不上。還沒下載過，或取消了是 null。</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary><see cref="Status"/> 是失敗的原因，或要使用者注意的事。</summary>
    public bool IsProblem
    {
        get => _isProblem;
        private set => SetProperty(ref _isProblem, value);
    }

    /// <summary>不下載了，留一半的檔案會刪掉。沒有在下載就什麼都不做。</summary>
    public void Cancel() => _stop?.Cancel();

    /// <summary>下載到 <paramref name="path"/>。寫完才換上去，失敗或取消時原本的檔案不會動。已經在下載的話什麼都不做。</summary>
    /// <param name="path">完整路徑。</param>
    public async Task SaveAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (_stop is not null) return;

        using var stop = _stop = new CancellationTokenSource();
        OnPropertyChanged(nameof(IsRunning));
        (Status, IsProblem) = (Starting, false);

        var partial = $"{path}.{Guid.NewGuid():N}.part";
        string? problem = null;
        var (isSaved, isDifferent) = (false, false);
        try
        {
            await using (var file = new CheckedStream(new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None), _given?.Algorithm, Report))
            {
                problem = await _load(file, stop.Token);
                isDifferent = file.Hash() is { } actual && !actual.Equals(_given!.Value, StringComparison.OrdinalIgnoreCase);
            }

            stop.Token.ThrowIfCancellationRequested();
            if (problem is null)
            {
                DownloadMark.Add(partial);
                File.Move(partial, path, overwrite: true);
                isSaved = true;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // 使用者取消了
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "檔案存不進去，請確認空間和權限";
        }
        finally
        {
            TryDelete(partial);
            _stop = null;
        }

        IsProblem = problem is not null || (isSaved && isDifferent);
        Status = problem is not null ? $"下載失敗：{problem}"
            : IsProblem ? $"和附上的 {_given!.Algorithm} 不一樣，檔案可能不完整，或被換過了"
            : isSaved ? "已下載" : null;
        OnPropertyChanged(nameof(IsRunning));

        void Report(long received) => Dispatcher.UIThread.Post(() =>
        {
            // 排在後面的回報可能在結束之後才輪到
            if (_stop == stop) Status = _size is > 0 and var size ? $"下載中 {Math.Min(99, received * 100 / size)}%" : $"下載中 {SizeText.Describe(received)}";
        });
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 防毒軟體可能正在掃，留著一個 .part 檔不影響使用
        }
    }

    /// <summary>寫檔、回報進度，有附上雜湊碼的話邊寫邊算。寫入從插件的連線那邊來，不在畫面執行緒上。</summary>
    /// <param name="algorithm">附上的是哪一種雜湊碼。沒有附上，或不認得的不算。</param>
    private sealed class CheckedStream(FileStream file, string? algorithm, Action<long> report) : Stream
    {
        private readonly IncrementalHash? _hash = NameOf(algorithm) is { } name ? IncrementalHash.CreateHash(name) : null;
        private long _received;
        private long _reportedAt;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _received;

        public override long Position
        {
            get => _received;
            set => throw new NotSupportedException();
        }

        /// <summary>收到的內容的雜湊碼，十六進位。沒有要算是 null。</summary>
        public string? Hash() => _hash is null ? null : Convert.ToHexStringLower(_hash.GetHashAndReset());

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            file.Write(buffer);
            _hash?.AppendData(buffer);
            _received += buffer.Length;
            if (Environment.TickCount64 - _reportedAt < ReportEvery.TotalMilliseconds) return;
            _reportedAt = Environment.TickCount64;
            report(_received);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Flush() => file.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                file.Dispose();
                _hash?.Dispose();
            }

            base.Dispose(disposing);
        }

        // 對方給哪一種就算哪一種，只用來比對，不是拿來保護什麼
        private static HashAlgorithmName? NameOf(string? algorithm) => algorithm?.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "MD5" => HashAlgorithmName.MD5,
            "SHA1" => HashAlgorithmName.SHA1,
            "SHA256" => HashAlgorithmName.SHA256,
            "SHA384" => HashAlgorithmName.SHA384,
            "SHA512" => HashAlgorithmName.SHA512,
            _ => null,
        };
    }
}
