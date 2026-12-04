namespace Rts.Config;

/// <summary>
/// Ошибка конфига правил: значение вне диапазона/формата, неизвестное свойство,
/// непонятная секция или нечитаемый файл. Сообщение несёт путь свойства
/// (например «movement.mapWidth: …»), чтобы хозяин файла сразу видел место правки.
/// </summary>
public sealed class RulesConfigException : Exception
{
    /// <summary>Путь свойства в JSON, если ошибка привязана к конкретному месту (иначе null).</summary>
    public string? Path { get; }

    public RulesConfigException(string message)
        : base(message)
    {
    }

    public RulesConfigException(string path, string message)
        : base($"{path}: {message}")
    {
        Path = path;
    }
}
