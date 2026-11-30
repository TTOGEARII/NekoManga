using System.Globalization;
using System.Windows.Data;

namespace NekoManga.App;

/// <summary>숫자에서 ConverterParameter만큼 뺌 (음수면 0)</summary>
/// <remarks>결과 창 풍선 콤보의 항목 MaxWidth(콤보 폭 - 32px)에 씀: 상한이 없으면 펼친 목록이 가장 긴 글만큼 넓어짐</remarks>
public sealed class SubtractConverter : IValueConverter
{
    /// <summary>값에서 ConverterParameter를 뺌</summary>
    /// <param name="value">숫자 (double이 아니면 0)</param>
    /// <param name="parameter">뺄 값 글 (숫자가 아니면 0)</param>
    /// <returns>뺀 값 (음수면 0)</returns>
    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
    {
        double v = value is double d ? d : 0;
        double sub = parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 0;
        return Math.Max(0, v - sub);
    }

    /// <summary>지원 안 함 (항상 예외)</summary>
    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
