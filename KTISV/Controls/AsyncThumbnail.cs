using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace KTISV.Controls;

/// <summary>
/// 非同步縮圖控制項:依 Url 下載並顯示圖片,圓角裁切、UniformToFill 置中填滿。
/// </summary>
public sealed class AsyncThumbnail : Control
{
    /// <summary>共用 HTTP 客戶端,逾時 10 秒。</summary>
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>限制同時進行的下載數為 4。</summary>
    private static readonly SemaphoreSlim _throttle = new(4, 4);

    /// <summary>圖片記憶體快取(僅在 UI 執行緒存取),上限 120 筆。</summary>
    private static readonly Dictionary<string, Bitmap> _cache = new();

    /// <summary>快取加入順序,滿了即淘汰最早加入的項目。</summary>
    private static readonly Queue<string> _order = new();

    /// <summary>沒圖時的半透明白底色(#18FFFFFF)。</summary>
    private static readonly IBrush _placeholder = new SolidColorBrush(Color.Parse("#18FFFFFF"));

    private const int CacheLimit = 120;
    private const int DecodeWidth = 320;

    /// <summary>目前顯示的圖片;null 時改畫底色。</summary>
    private Bitmap? _image;

    /// <summary>圖片網址(僅接受 https)。</summary>
    public static readonly StyledProperty<string?> UrlProperty =
        AvaloniaProperty.Register<AsyncThumbnail, string?>(nameof(Url));

    /// <summary>取得或設定圖片網址。</summary>
    public string? Url
    {
        get => GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    /// <summary>圓角半徑。</summary>
    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<AsyncThumbnail, double>(nameof(CornerRadius), 6.0);

    /// <summary>取得或設定圓角半徑,預設 6。</summary>
    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    static AsyncThumbnail()
    {
        AffectsRender<AsyncThumbnail>(UrlProperty, CornerRadiusProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UrlProperty) OnUrlChanged(change.GetNewValue<string?>());
    }

    /// <summary>Url 改變:先清掉目前圖片並重畫,再走快取或下載。</summary>
    private void OnUrlChanged(string? url)
    {
        _image = null;
        InvalidateVisual();

        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        // 快取命中(快取只在 UI 執行緒存取),直接使用
        if (_cache.TryGetValue(url, out var cached))
        {
            _image = cached;
            InvalidateVisual();
            return;
        }

        _ = LoadAsync(url);
    }

    /// <summary>下載並解碼圖片;任何例外都吞掉,縮圖失敗不影響功能。</summary>
    private async Task LoadAsync(string url)
    {
        try
        {
            await _throttle.WaitAsync().ConfigureAwait(false);
            try
            {
                var bytes = await _http.GetByteArrayAsync(url).ConfigureAwait(false);
                var decoded = await Task.Run(() =>
                {
                    using var stream = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(stream, DecodeWidth);
                });
                if (decoded is null)
                {
                    return;
                }

                Bitmap bitmap = decoded;

                // 回 UI 執行緒:先放快取;Url 已經變了就只放快取、不顯示
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    AddToCache(url, bitmap);
                    if (Url == url)
                    {
                        _image = bitmap;
                        InvalidateVisual();
                    }
                });
            }
            finally
            {
                _throttle.Release();
            }
        }
        catch
        {
            // 吞掉所有例外:縮圖失敗不影響功能
        }
    }

    /// <summary>加入快取;超過上限時移除最早加入的(不 Dispose,可能還在顯示)。</summary>
    private static void AddToCache(string url, Bitmap bitmap)
    {
        if (_cache.ContainsKey(url))
        {
            return;
        }

        _cache[url] = bitmap;
        _order.Enqueue(url);

        while (_cache.Count > CacheLimit && _order.Count > 0)
        {
            var oldest = _order.Dequeue();
            _cache.Remove(oldest);
        }
    }

    /// <summary>
    /// 圓角裁切繪製:有圖時 UniformToFill 置中;沒圖時填半透明白。
    /// 控制項大小一律由外部 Width/Height 決定,不受圖片影響。
    /// </summary>
    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var bounds = new Rect(Bounds.Size);
        using (context.PushClip(new RoundedRect(bounds, CornerRadius)))
        {
            if (_image is { } image &&
                image.Size.Width > 0 && image.Size.Height > 0 &&
                Bounds.Width > 0 && Bounds.Height > 0)
            {
                // UniformToFill:等比放大至填滿,置中後由圓角裁切超出部分
                var scale = Math.Max(Bounds.Width / image.Size.Width, Bounds.Height / image.Size.Height);
                var width = image.Size.Width * scale;
                var height = image.Size.Height * scale;
                var dest = new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
                context.DrawImage(image, dest);
            }
            else
            {
                context.DrawRectangle(_placeholder, null, bounds);
            }
        }
    }
}