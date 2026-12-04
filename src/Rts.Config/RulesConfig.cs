using System.Text.Json;
using System.Text.Json.Serialization;
using Rts.Domain;

namespace Rts.Config;

/// <summary>
/// Конфиг параметров игры, загруженный из JSON (эксперимент, ветка experiment/json-rules-config):
/// три секции — mode (HostRuleSet), movement (MovementConfig), rating (EloConfig).
/// Секции необязательны: отсутствующая секция = дефолты домена, значения в файле — те же числа,
/// что и в коде. Домен остаётся без I/O: файл читает только этот проект.
/// Это ПАРАМЕТРЫ, а не поведение: меняет числа ползунков/движения/рейтинга, не механику.
/// </summary>
public sealed record RulesConfig
{
    /// <summary>Правила режима (ползунки хоста). По умолчанию — HostRuleSet.Default().</summary>
    public HostRuleSet Mode { get; init; } = HostRuleSet.Default();

    /// <summary>Параметры карты и движения. По умолчанию — MovementConfig.Default().</summary>
    public MovementConfig Movement { get; init; } = MovementConfig.Default();

    /// <summary>Параметры рейтинговой политики Эло. По умолчанию — new EloConfig().</summary>
    public EloConfig Rating { get; init; } = new();

    /// <summary>Прочитать конфиг из файла. Любая ошибка чтения/разбора — RulesConfigException.</summary>
    public static RulesConfig Load(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            throw new RulesConfigException($"не удалось прочитать файл конфига '{path}': {e.Message}");
        }

        try
        {
            return Parse(json);
        }
        catch (RulesConfigException e)
        {
            throw new RulesConfigException($"'{path}': {e.Message}");
        }
    }

    /// <summary>Разобрать конфиг из строки JSON. Ошибки разбора/валидации — RulesConfigException.</summary>
    public static RulesConfig Parse(string json)
    {
        RootDto root;
        try
        {
            root = JsonSerializer.Deserialize<RootDto>(json, JsonOptions) ?? new RootDto();
        }
        catch (JsonException e)
        {
            throw new RulesConfigException($"некорректный JSON: {e.Message}");
        }

        return new RulesConfig
        {
            Mode = BuildMode(root.Mode),
            Movement = BuildMovement(root.Movement),
            Rating = BuildRating(root.Rating),
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // --- mode ---

    private static HostRuleSet BuildMode(ModeDto? dto)
    {
        if (dto is null)
        {
            return HostRuleSet.Default();
        }

        var mode = Rts.Domain.Mode.BaseControl;
        if (dto.Type is { } type)
        {
            if (!Enum.TryParse<Rts.Domain.Mode>(type, ignoreCase: true, out var parsed))
            {
                throw new RulesConfigException("mode.type", $"неподдержанный режим '{type}' (доступен только '{nameof(Rts.Domain.Mode.BaseControl)}')");
            }

            mode = parsed;
        }

        // Ползунки проверяем по одному, чтобы ошибка несла точный путь свойства (mode.captureSeconds и т.д.);
        // сами диапазоны остаются в домене — Slider.EnsureValid.
        var holdAllBasesMinutes = Slider(dto.HoldAllBasesMinutes, "mode.holdAllBasesMinutes", HostRuleSet.HoldAllBasesMinutesSlider);
        var victoryScoreThreshold = Slider(dto.VictoryScoreThreshold, "mode.victoryScoreThreshold", HostRuleSet.VictoryScoreThresholdSlider);
        var ownBaseScorePerMinute = Slider(dto.OwnBaseScorePerMinute, "mode.ownBaseScorePerMinute", HostRuleSet.OwnBaseScorePerMinuteSlider);
        var centralBaseScorePerMinute = Slider(dto.CentralBaseScorePerMinute, "mode.centralBaseScorePerMinute", HostRuleSet.CentralBaseScorePerMinuteSlider);
        var enemyBaseScorePerMinute = Slider(dto.EnemyBaseScorePerMinute, "mode.enemyBaseScorePerMinute", HostRuleSet.EnemyBaseScorePerMinuteSlider);
        var captureSeconds = Slider(dto.CaptureSeconds, "mode.captureSeconds", HostRuleSet.CaptureSecondsSlider);

        return new HostRuleSet(
            mode,
            holdAllBasesMinutes,
            victoryScoreThreshold,
            ownBaseScorePerMinute,
            centralBaseScorePerMinute,
            enemyBaseScorePerMinute,
            captureSeconds);
    }

    private static int Slider(int? value, string path, Slider slider)
    {
        if (value is null)
        {
            return slider.Default;
        }

        try
        {
            return slider.EnsureValid(value.Value, path);
        }
        catch (InvalidOperationException e)
        {
            throw new RulesConfigException(path, e.Message);
        }
    }

    // --- movement ---

    private static MovementConfig BuildMovement(MovementDto? dto)
    {
        if (dto is null)
        {
            return MovementConfig.Default();
        }

        var config = new MovementConfig
        {
            MapWidth = Positive(dto.MapWidth, MovementConfig.DefaultMapWidth, "movement.mapWidth"),
            MapHeight = Positive(dto.MapHeight, MovementConfig.DefaultMapHeight, "movement.mapHeight"),
            BaseZoneRadius = Positive(dto.BaseZoneRadius, MovementConfig.DefaultBaseZoneRadius, "movement.baseZoneRadius"),
            BaseSpeedUnitsPerSecond = Positive(dto.BaseSpeedUnitsPerSecond, MovementConfig.DefaultBaseSpeedUnitsPerSecond, "movement.baseSpeedUnitsPerSecond"),
            UnknownClassSpeedMultiplier = Positive(dto.UnknownClassSpeedMultiplier, MovementConfig.DefaultUnknownClassSpeedMultiplier, "movement.unknownClassSpeedMultiplier"),
            AfterburnerFuelPerSecond = Positive(dto.AfterburnerFuelPerSecond, MovementConfig.DefaultAfterburnerFuelPerSecond, "movement.afterburnerFuelPerSecond"),
            FuelCapacity = Positive(dto.FuelCapacity, MovementConfig.DefaultFuelCapacity, "movement.fuelCapacity"),
            FuelRegenPerSecond = NonNegative(dto.FuelRegenPerSecond, MovementConfig.DefaultFuelRegenPerSecond, "movement.fuelRegenPerSecond"),
            AfterburnerSpeedMultiplier = AtLeastOne(
                dto.AfterburnerSpeedMultiplier,
                MovementConfig.DefaultAfterburnerSpeedMultiplier,
                "movement.afterburnerSpeedMultiplier",
                "должно быть >= 1 (форсаж не может замедлять)"),
            BasePoints = BuildBasePoints(dto.BasePoints),
            ClassSpeedMultipliers = BuildClassSpeedMultipliers(dto.ClassSpeedMultipliers),
        };

        return config;
    }

    /// <summary>Точки баз из JSON или дефолтные точки домена, если секция не задана.</summary>
    private static IReadOnlyDictionary<BaseId, ShipPosition> BuildBasePoints(Dictionary<string, double[]>? points)
    {
        if (points is null)
        {
            return MovementConfig.DefaultBasePoints;
        }

        var result = new Dictionary<BaseId, ShipPosition>();
        foreach (var (key, coordinates) in points)
        {
            var path = $"movement.basePoints.{key}";
            if (!Enum.TryParse<BaseId>(key, ignoreCase: true, out var baseId))
            {
                throw new RulesConfigException(path, $"неизвестная база '{key}' (доступны homeA, central, homeB)");
            }

            if (coordinates.Length != 2)
            {
                throw new RulesConfigException(path, "точка базы — массив из двух чисел [x, y]");
            }

            result[baseId] = new ShipPosition(coordinates[0], coordinates[1]);
        }

        return result;
    }

    private static IReadOnlyDictionary<string, double> BuildClassSpeedMultipliers(Dictionary<string, double>? multipliers)
    {
        if (multipliers is null)
        {
            return MovementConfig.DefaultClassSpeedMultipliers;
        }

        foreach (var (className, multiplier) in multipliers)
        {
            if (multiplier <= 0)
            {
                throw new RulesConfigException($"movement.classSpeedMultipliers.{className}", "множитель скорости должен быть > 0");
            }
        }

        return multipliers;
    }

    private static double Positive(double? value, double defaultValue, string path)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value <= 0)
        {
            throw new RulesConfigException(path, "должно быть > 0");
        }

        return value.Value;
    }

    private static double NonNegative(double? value, double defaultValue, string path)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value < 0)
        {
            throw new RulesConfigException(path, "должно быть >= 0");
        }

        return value.Value;
    }

    private static double AtLeastOne(double? value, double defaultValue, string path, string message)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value < 1)
        {
            throw new RulesConfigException(path, message);
        }

        return value.Value;
    }

    // --- rating ---

    private static EloConfig BuildRating(RatingDto? dto)
    {
        if (dto is null)
        {
            return new EloConfig();
        }

        return new EloConfig
        {
            StartRating = dto.StartRating ?? 0,
            D = IntGreaterThanZero(dto.D, 400, "rating.d"),
            NoviceK = IntGreaterThanZero(dto.NoviceK, 40, "rating.noviceK"),
            NormalK = IntGreaterThanZero(dto.NormalK, 20, "rating.normalK"),
            MasterK = IntGreaterThanZero(dto.MasterK, 10, "rating.masterK"),
            NoviceGamesThreshold = IntNonNegative(dto.NoviceGamesThreshold, 30, "rating.noviceGamesThreshold"),
            MasterRatingThreshold = dto.MasterRatingThreshold ?? 2400,
            DrawScore = InRange01(dto.DrawScore, 0.5, "rating.drawScore"),
        };
    }

    private static int IntGreaterThanZero(int? value, int defaultValue, string path)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value <= 0)
        {
            throw new RulesConfigException(path, "должно быть > 0");
        }

        return value.Value;
    }

    private static int IntNonNegative(int? value, int defaultValue, string path)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value < 0)
        {
            throw new RulesConfigException(path, "должно быть >= 0");
        }

        return value.Value;
    }

    private static double InRange01(double? value, double defaultValue, string path)
    {
        if (value is null)
        {
            return defaultValue;
        }

        if (value < 0 || value > 1)
        {
            throw new RulesConfigException(path, "должно быть в диапазоне 0..1");
        }

        return value.Value;
    }

    // --- DTO: форма JSON-файла; неизвестные свойства запрещены ---

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class RootDto
    {
        public ModeDto? Mode { get; set; }
        public MovementDto? Movement { get; set; }
        public RatingDto? Rating { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class ModeDto
    {
        public string? Type { get; set; }
        public int? HoldAllBasesMinutes { get; set; }
        public int? VictoryScoreThreshold { get; set; }
        public int? OwnBaseScorePerMinute { get; set; }
        public int? CentralBaseScorePerMinute { get; set; }
        public int? EnemyBaseScorePerMinute { get; set; }
        public int? CaptureSeconds { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class MovementDto
    {
        public double? MapWidth { get; set; }
        public double? MapHeight { get; set; }
        public double? BaseZoneRadius { get; set; }
        public double? BaseSpeedUnitsPerSecond { get; set; }
        public Dictionary<string, double[]>? BasePoints { get; set; }
        public Dictionary<string, double>? ClassSpeedMultipliers { get; set; }
        public double? UnknownClassSpeedMultiplier { get; set; }
        public double? AfterburnerSpeedMultiplier { get; set; }
        public double? AfterburnerFuelPerSecond { get; set; }
        public double? FuelCapacity { get; set; }
        public double? FuelRegenPerSecond { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class RatingDto
    {
        public int? StartRating { get; set; }
        public int? D { get; set; }
        public int? NoviceK { get; set; }
        public int? NormalK { get; set; }
        public int? MasterK { get; set; }
        public int? NoviceGamesThreshold { get; set; }
        public int? MasterRatingThreshold { get; set; }
        public double? DrawScore { get; set; }
    }
}
