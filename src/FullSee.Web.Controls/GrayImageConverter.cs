using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FullSee.Web.Controls;

/// <summary>상태를 색으로 보일 때 쓴다.</summary>
public enum Condition { None, Good, Warning, Bad }

/// <summary>흑백 픽셀을 화면용 영상으로 바꾼다. 불량 이미지(byte[])와 WebPreview 를 받는다.</summary>
public sealed class GrayImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        byte[] pixels => Create(pixels, Defect.ImageSize, Defect.ImageSize),
        WebPreview preview => Create(preview.Pixels, preview.Width, preview.Height),
        _ => null,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();

    private static BitmapSource Create(byte[] pixels, int width, int height)
    {
        BitmapSource image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
        image.Freeze();
        return image;
    }
}
