namespace Rts.Domain;

/// <summary>
/// Ограничения и значения по умолчанию для ДВИЖЕНИЯ и ЭЛО — единый источник правил, живущий
/// в домене: внешний адаптер (например JSON-конфигурация Rts.Config) обязан проверять числа
/// РОВНО этими правилами, чтобы в файле нельзя было задать то, что домен считает недопустимым.
/// Значения по умолчанию — константы MovementConfig.Default* и запись EloConfig (тоже доменные).
/// Методы кидают InvalidOperationException с понятным сообщением; адаптер оборачивает его в свою
/// ошибку, сохранив путь свойства (как это делает домен для слайдеров — Slider.EnsureValid).
/// </summary>
public static class DomainRules
{
    // --- движение: числа, заданные хостом через файл/прочий адаптер, обязаны попадать в эти ограничения ---

    /// <summary>Число движения обязано быть конечным и > 0 (ширина карты, скорость, бак...).</summary>
    public static double MovementPositive(double? value, double @default, string path)
    {
        if (value is null)
        {
            return @default; // отсутствует — дефолт домена
        }

        if (double.IsNaN(value.Value) || !double.IsFinite(value.Value) || value.Value <= 0)
        {
            throw new InvalidOperationException($"{path}: должно быть конечным числом > 0, а не {value.Value}");
        }

        return value.Value;
    }

    /// <summary>Число движения, допустимо и нулевое (регенерация топлива обязана быть >= 0).</summary>
    public static double MovementNonNegative(double? value, double @default, string path)
    {
        if (value is null)
        {
            return @default;
        }

        if (double.IsNaN(value.Value) || !double.IsFinite(value.Value) || value.Value < 0)
        {
            throw new InvalidOperationException($"{path}: должно быть конечным числом >= 0, а не {value.Value}");
        }

        return value.Value;
    }

    /// <summary>Множитель форсажа: >= 1 (форсаж не может замедлять).</summary>
    public static double MovementAtLeastOne(double? value, double @default, string path, string message)
    {
        if (value is null)
        {
            return @default;
        }

        if (double.IsNaN(value.Value) || !double.IsFinite(value.Value) || value.Value < 1)
        {
            throw new InvalidOperationException($"{path}: {message}");
        }

        return value.Value;
    }

    // --- эло ---

    /// <summary>Целое > 0 (D, ступени K).</summary>
    public static int EloGreaterThanZero(int? value, int @default, string path)
    {
        if (value is null)
        {
            return @default;
        }

        if (value <= 0)
        {
            throw new InvalidOperationException($"{path}: должно быть > 0, а не {value}");
        }

        return value.Value;
    }

    /// <summary>Целое >= 0 (порог числа rated-игр).</summary>
    public static int EloNonNegative(int? value, int @default, string path)
    {
        if (value is null)
        {
            return @default;
        }

        if (value < 0)
        {
            throw new InvalidOperationException($"{path}: должно быть >= 0, а не {value}");
        }

        return value.Value;
    }

    /// <summary>Дробь 0..1 (очки за ничью S).</summary>
    public static double EloInRange01(double? value, double @default, string path)
    {
        if (value is null)
        {
            return @default;
        }

        if (!double.IsFinite(value.Value) || value < 0 || value > 1)
        {
            throw new InvalidOperationException($"{path}: должно быть конечным числом в диапазоне 0..1, а не {value.Value}");
        }

        return value.Value;
    }

    /// <summary>Имя базы из файла: только определённые значения BaseId (homeA, central, homeB).</summary>
    public static bool TryParseBaseId(string? raw, out BaseId baseId)
    {
        baseId = default;
        return raw is not null
            && Enum.TryParse(raw, ignoreCase: true, out baseId)
            && Enum.IsDefined(baseId);
    }

    // --- режим ---

    /// <summary>
    /// Имя режима из файла: допускаются ТОЛЬКО определённые значения Mode (Enum.IsDefined).
    /// Чисто числовое «999» Enum.TryParse пропустил бы как значение enum — это запрещено:
    /// вне домена нет режимов, которые домен не знает.
    /// </summary>
    public static bool TryParseModeName(string? raw, out Mode mode)
    {
        mode = default;
        return raw is not null
            && Enum.TryParse(raw, ignoreCase: true, out mode)
            && Enum.IsDefined(mode);
    }
}
