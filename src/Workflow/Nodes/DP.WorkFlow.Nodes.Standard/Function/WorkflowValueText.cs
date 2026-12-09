using System.Globalization;
using System.Reflection;
using System.Text;

namespace DP.WorkFlow;

/// <summary>
/// 结果判定、多分支、文本格式化、数据记录共用的取值规则：一律按 InvariantCulture 解释，
/// 与操作系统的区域设置无关（小数点固定为“.”）。
/// </summary>
internal static class WorkflowValueText
{
    /// <summary>把上游值写成文本；<paramref name="decimals"/> ≥ 0 时浮点数固定小数位。</summary>
    public static string Format(object? value, int decimals = -1)
    {
        switch (value)
        {
            case null: return string.Empty;
            case string text: return text;
            case double number when decimals >= 0: return number.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            case float number when decimals >= 0: return number.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            case decimal number when decimals >= 0: return number.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            case IFormattable formattable: return formattable.ToString(null, CultureInfo.InvariantCulture);
            default: return value.ToString() ?? string.Empty;
        }
    }

    /// <summary>取数值：数值类型直接转换，文本按 InvariantCulture 解析，布尔为 1/0。</summary>
    public static bool TryGetDouble(object? value, out double number)
    {
        number = double.NaN;
        switch (value)
        {
            case null: return false;
            case bool flag: number = flag ? 1 : 0; return true;
            case string text: return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            case IConvertible convertible when IsNumeric(convertible.GetTypeCode()):
                number = convertible.ToDouble(CultureInfo.InvariantCulture);
                return true;
            default: return false;
        }
    }

    /// <summary>
    /// 取布尔：布尔直接用；数值非 0 为真；文本 true/false 或数值；
    /// 其他对象若有公开的 bool Passed 成员（例如缺陷判定结果）则用它。
    /// </summary>
    public static bool TryGetBool(object? value, out bool flag)
    {
        flag = false;
        switch (value)
        {
            case null: return false;
            case bool direct: flag = direct; return true;
            case string text:
                if (bool.TryParse(text.Trim(), out flag)) return true;
                if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) { flag = parsed != 0; return true; }
                return false;
            case IConvertible convertible when IsNumeric(convertible.GetTypeCode()):
                flag = convertible.ToDouble(CultureInfo.InvariantCulture) != 0;
                return true;
        }
        if (value.GetType().GetProperty("Passed", BindingFlags.Instance | BindingFlags.Public) is { PropertyType: var type } property
            && type == typeof(bool) && property.GetIndexParameters().Length == 0)
        {
            flag = (bool)property.GetValue(value)!;
            return true;
        }
        return false;
    }

    private static bool IsNumeric(TypeCode code) => code is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16
        or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    /// <summary>
    /// 展开模板里的时间占位符 <c>{date}</c> / <c>{date:格式}</c>（格式同 .NET 日期格式，例如 yyyyMMdd、HH-mm-ss）。
    /// <paramref name="escapeBraces"/> 为真时把结果里的花括号转义，便于再交给 <see cref="string.Format(IFormatProvider, string, object[])"/>。
    /// </summary>
    /// <exception cref="FormatException">占位符没有闭合或日期格式无效。</exception>
    public static string ExpandDate(string template, DateTime now, bool escapeBraces)
    {
        const string Token = "{date";
        if (template.IndexOf(Token, StringComparison.OrdinalIgnoreCase) < 0)
            return template;
        var builder = new StringBuilder(template.Length + 16);
        var index = 0;
        while (index < template.Length)
        {
            var start = template.IndexOf(Token, index, StringComparison.OrdinalIgnoreCase);
            // “{{date}}”是转义后的普通文本，不展开。
            if (start < 0 || (start > 0 && template[start - 1] == '{' && escapeBraces))
            {
                var copyEnd = start < 0 ? template.Length : start + Token.Length;
                builder.Append(template, index, copyEnd - index);
                index = copyEnd;
                continue;
            }
            var after = start + Token.Length;
            if (after >= template.Length || (template[after] != '}' && template[after] != ':'))
            {
                builder.Append(template, index, after - index);
                index = after;
                continue;
            }
            var close = template.IndexOf('}', after);
            if (close < 0)
                throw new FormatException("时间占位符 {date…} 没有闭合的 “}”。");
            var format = template[after] == ':' ? template.Substring(after + 1, close - after - 1) : "yyyyMMdd";
            if (format.Length == 0)
                throw new FormatException("时间占位符 {date:} 缺少日期格式。");
            var text = now.ToString(format, CultureInfo.InvariantCulture);
            if (escapeBraces)
                text = text.Replace("{", "{{").Replace("}", "}}");
            builder.Append(template, index, start - index).Append(text);
            index = close + 1;
        }
        return builder.ToString();
    }
}
