using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DeskNotifier.Trial;

public static class TrayIconImages
{
    private const string Bell = "M6 17V11a6 6 0 0 1 12 0v6l2 2H4z M10 21.5h4";
    private const string Exclamation = "M12 4.5v9 M12 18.5v0.5";

    public static WindowIcon Normal() => Draw(Color.Parse("#0F6E56"), Bell);

    public static WindowIcon Alert() => Draw(Color.Parse("#C2410C"), Exclamation);

    private static WindowIcon Draw(Color background, string shape)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var canvas = bitmap.CreateDrawingContext())
        {
            canvas.DrawRectangle(new SolidColorBrush(background), null, new RoundedRect(new Rect(2, 2, 60, 60), 16));
            using (canvas.PushTransform(Matrix.CreateScale(2, 2) * Matrix.CreateTranslation(8, 7)))
            {
                var pen = new Pen(Brushes.White, 2.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                canvas.DrawGeometry(null, pen, Geometry.Parse(shape));
            }
        }

        return new WindowIcon(bitmap);
    }
}
