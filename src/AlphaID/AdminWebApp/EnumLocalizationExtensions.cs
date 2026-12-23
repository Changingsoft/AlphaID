using Microsoft.AspNetCore.Mvc.Localization;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Globalization;

namespace AdminWebApp;

/// <summary>
/// 枚举值的本地化辅助：按 <c>Enum_{枚举类型名}_{成员名}</c> 约定到共享资源中查找显示文本，
/// 并生成下拉列表选项，避免 <c>Html.GetEnumSelectList</c> 直接输出英文成员名。
/// </summary>
public static class EnumLocalizationExtensions
{
    private const string KeyPrefix = "Enum_";

    /// <summary>
    /// 获取枚举值的本地化显示文本；资源缺失时回退为资源键本身（与 <see cref="IHtmlLocalizer"/> 行为一致）。
    /// </summary>
    /// <param name="localizer">共享资源本地化器（如视图中的 <c>SL</c>）。</param>
    /// <param name="value">枚举值。</param>
    public static string LocalizedText(this IHtmlLocalizer localizer, Enum value)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(value);

        return localizer[$"{KeyPrefix}{value.GetType().Name}_{value}"].Value;
    }

    /// <summary>
    /// 生成枚举的本地化下拉选项（值为枚举的整数值，文本为本地化显示文本）。
    /// </summary>
    /// <typeparam name="TEnum">枚举类型。</typeparam>
    /// <param name="localizer">共享资源本地化器（如视图中的 <c>SL</c>）。</param>
    public static IReadOnlyList<SelectListItem> LocalizedEnumSelectList<TEnum>(this IHtmlLocalizer localizer)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(localizer);

        return [.. Enum.GetValues<TEnum>().Select(value => new SelectListItem(
            localizer.LocalizedText(value),
            Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)))];
    }
}
