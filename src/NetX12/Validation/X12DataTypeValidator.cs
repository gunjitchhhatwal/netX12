using System.Globalization;
using NetX12.Schemas;

namespace NetX12.Validation;

public enum X12CharacterSet
{
    Basic,
    Extended,
}

public static class X12DataTypeValidator
{
    private const string BasicCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!\"&'()*+,-./:;?= ";
    private const string ExtendedCharacters = BasicCharacters + "abcdefghijklmnopqrstuvwxyz%~@[]_{}\\|<>#$";
    private const string Extended5010Characters = ExtendedCharacters + "^`";

    public static bool IsValid(
        string value,
        X12DataType dataType,
        X12CharacterSet characterSet = X12CharacterSet.Extended,
        string? interchangeVersion = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        return dataType switch
        {
            X12DataType.String or X12DataType.Identifier =>
                IsValidText(value, characterSet, interchangeVersion),
            X12DataType.Numeric => IsSignedDigits(value),
            X12DataType.Decimal => IsDecimal(value),
            X12DataType.Date => IsDate(value, null),
            X12DataType.Date6 => IsDate(value, 6),
            X12DataType.Date8 => IsDate(value, 8),
            X12DataType.DateRange8 => IsDateRange(value),
            X12DataType.Time => IsTime(value),
            X12DataType.Binary => true,
            _ => false,
        };
    }

    public static bool ContainsControlCharacter(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Any(static character =>
            character is '\u0001' or '\u0002' or '\u0003' or '\u0004' or '\u0005' or '\u0006' or
                '\u0007' or '\u0009' or '\u000A' or '\u000B' or '\u000C' or '\u000D' or
                '\u0011' or '\u0012' or '\u0013' or '\u0014' or '\u0015' or '\u0016' or
                '\u0017' or '\u001C' or '\u001D' or '\u001E' or '\u001F');
    }

    private static bool IsValidText(
        string value,
        X12CharacterSet characterSet,
        string? interchangeVersion)
    {
        if (ContainsControlCharacter(value))
        {
            return false;
        }

        var validCharacters = characterSet switch
        {
            X12CharacterSet.Basic => BasicCharacters,
            X12CharacterSet.Extended
                when interchangeVersion?.StartsWith("00501", StringComparison.Ordinal) == true =>
                Extended5010Characters,
            X12CharacterSet.Extended => ExtendedCharacters,
            _ => string.Empty,
        };
        return value.All(validCharacters.Contains);
    }

    private static bool IsSignedDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        var start = value[0] == '-' ? 1 : 0;
        return start < value.Length &&
            value.AsSpan(start).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private static bool IsDecimal(string value)
    {
        if (value.Length == 0 || value[0] == '+')
        {
            return false;
        }

        var start = value[0] == '-' ? 1 : 0;
        if (start == value.Length)
        {
            return false;
        }

        var decimalIndex = value.IndexOf('.', start);
        if (decimalIndex < 0)
        {
            return value.AsSpan(start).IndexOfAnyExceptInRange('0', '9') < 0;
        }

        return decimalIndex >= start &&
            decimalIndex < value.Length - 1 &&
            value.IndexOf('.', decimalIndex + 1) < 0 &&
            value.AsSpan(start, decimalIndex - start).IndexOfAnyExceptInRange('0', '9') < 0 &&
            value.AsSpan(decimalIndex + 1).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private static bool IsDateRange(string value)
    {
        var separator = value.IndexOf('-');
        return separator == 8 &&
            value.LastIndexOf('-') == separator &&
            IsDate(value[..separator], 8) &&
            IsDate(value[(separator + 1)..], 8);
    }

    private static bool IsDate(string value, int? requiredLength)
    {
        if (requiredLength is not null && value.Length != requiredLength ||
            value.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0)
        {
            return false;
        }

        var format = value.Length switch
        {
            6 => "yyMMdd",
            8 => "yyyyMMdd",
            12 => "yyyyMMddHHmm",
            _ => null,
        };
        if (format is null)
        {
            return false;
        }

        if (value.Length == 6)
        {
            var century = int.Parse(value.AsSpan(0, 2), CultureInfo.InvariantCulture) < 50 ? "20" : "19";
            value = century + value;
            format = "yyyyMMdd";
        }

        return DateTime.TryParseExact(
                value,
                format,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed) &&
            parsed.Year >= 1800;
    }

    private static bool IsTime(string value)
    {
        if (value.Length is < 4 or 5 or > 8 ||
            value.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0)
        {
            return false;
        }

        var hour = int.Parse(value.AsSpan(0, 2), CultureInfo.InvariantCulture);
        var minute = int.Parse(value.AsSpan(2, 2), CultureInfo.InvariantCulture);
        return hour <= 23 &&
            minute <= 59 &&
            (value.Length < 6 ||
             int.Parse(value.AsSpan(4, 2), CultureInfo.InvariantCulture) <= 59);
    }
}
