using System.Text.Json;
using System.Text.Json.Serialization;
using Rts.Domain;

namespace Rts.Config;

/// <summary>
/// Конфиг параметров игры, загруженный из JSON (эксперимент, ветка experiment/json-rules-config):
/// три секции — mode (HostRuleSet), movement (MovementConfig), rating (EloConfig).
/// Секции необязательны: отсутствующая секция = дефолты домена, значения в файле — те же числа,
/// что и в коде. ДОМЕННЫЕ правила (ограничения и дефолты движения/Эло) живут в Rts.Domain
/// (DomainRules/MovementConfig/EloConfig) — адаптер проверяет числа ровно ими.
/// Частичный пресет точек баз дополняется доменными значениями: незаданные точки берутся из
/// MovementConfig.DefaultBasePoints, чтобы спавн обеих сторон оставался возможен.
/// Домен остаётся без I/O: файл читает только этот проект.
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

    /// <summary>Бюджет и цены закупки; сумма валидируется доменным FleetRegistry.</summary>
    public BalanceConfig Fleet { get; init; } = new();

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
            // путь JSON ($...movement.mapWidth) переводим в путь свойства домена (movement.mapWidth)
            throw FromJsonError(e);
        }

        return new RulesConfig
        {
            Mode = BuildMode(root.Mode),
            Movement = BuildMovement(root.Movement),
            Rating = BuildRating(root.Rating),
            Fleet = BuildFleet(root.Fleet),
        };
    }

    private static RulesConfigException FromJsonError(JsonException e)
    {
        var path = e.Path?.TrimStart('$');
        if (string.IsNullOrEmpty(path) || path == "")
        {
            return new RulesConfigException($"некорректный JSON: {e.Message}");
        }

        path = path.TrimStart('.');
        return path.Length == 0
            ? new RulesConfigException($"некорректный JSON: {e.Message}")
            : new RulesConfigException(path, $"некорректное значение: {e.Message}");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // --- mode ---

    private static BalanceConfig BuildFleet(FleetDto? dto)
    {
        var defaults = new BalanceConfig();
        var budget = BoundedPositive(dto?.StartingBudget, defaults.PurchaseCapPoints, "fleet.startingBudget");
        var medium = BoundedPositive(dto?.Prices?.Medium, defaults.MediumShipPrice, "fleet.prices.medium");
        var light = BoundedPositive(dto?.Prices?.Light, defaults.LightShipPrice, "fleet.prices.light");
        var scout = BoundedPositive(dto?.Prices?.Scout, defaults.ScoutShipPrice, "fleet.prices.scout");
        var classes = new Dictionary<string, ShipClassProfile>(BalanceConfig.DefaultShipClasses, StringComparer.Ordinal)
        {
            ["medium"] = BalanceConfig.DefaultShipClasses["medium"] with { Cost = medium },
            ["light"] = BalanceConfig.DefaultShipClasses["light"] with { Cost = light },
            ["scout"] = BalanceConfig.DefaultShipClasses["scout"] with { Cost = scout },
        };
        return defaults with
        {
            MaxShipsPerFleet = BoundedPositive(dto?.MaxShipsPerFleet, defaults.MaxShipsPerFleet, "fleet.maxShipsPerFleet"),
            MaxShipsPerClass = BoundedPositive(dto?.MaxShipsPerClass, defaults.MaxShipsPerClass, "fleet.maxShipsPerClass"),
            PurchaseCapPoints = budget,
            MediumShipPrice = medium,
            LightShipPrice = light,
            ScoutShipPrice = scout,
            ShipClasses = classes,
        };
    }

    private static int BoundedPositive(int? value, int fallback, string path)
    {
        var result = value ?? fallback;
        if (result is < 1 or > 10000)
            throw new RulesConfigException(path, "значение должно быть в диапазоне 1..10000");
        return result;
    }

    private static HostRuleSet BuildMode(ModeDto? dto)
    {
        if (dto is null)
        {
            return HostRuleSet.Default();
        }

        var mode = Rts.Domain.Mode.BaseControl;
        if (dto.Type is { } type)
        {
            // доменное ограничение: ТОЛЬКО определённые значения Mode (числовые «999» — в домене нет)
            if (!DomainRules.TryParseModeName(type, out var parsed))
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

        // Ограничения движения — доменные (DomainRules), дефолты — константы MovementConfig.Default*;
        // InvalidOperationException доменных правил оборачивается в RulesConfigException с путём поля.
        var config = new MovementConfig
        {
            MapWidth = Move(dto.MapWidth, MovementConfig.DefaultMapWidth, "movement.mapWidth", DomainRules.MovementPositive),
            MapHeight = Move(dto.MapHeight, MovementConfig.DefaultMapHeight, "movement.mapHeight", DomainRules.MovementPositive),
            BaseZoneRadius = Move(dto.BaseZoneRadius, MovementConfig.DefaultBaseZoneRadius, "movement.baseZoneRadius", DomainRules.MovementPositive),
            BaseSpeedUnitsPerSecond = Move(dto.BaseSpeedUnitsPerSecond, MovementConfig.DefaultBaseSpeedUnitsPerSecond, "movement.baseSpeedUnitsPerSecond", DomainRules.MovementPositive),
            UnknownClassSpeedMultiplier = Move(dto.UnknownClassSpeedMultiplier, MovementConfig.DefaultUnknownClassSpeedMultiplier, "movement.unknownClassSpeedMultiplier", DomainRules.MovementPositive),
            AfterburnerFuelPerSecond = Move(dto.AfterburnerFuelPerSecond, MovementConfig.DefaultAfterburnerFuelPerSecond, "movement.afterburnerFuelPerSecond", DomainRules.MovementPositive),
            FuelCapacity = Move(dto.FuelCapacity, MovementConfig.DefaultFuelCapacity, "movement.fuelCapacity", DomainRules.MovementPositive),
            FuelRegenPerSecond = Move(dto.FuelRegenPerSecond, MovementConfig.DefaultFuelRegenPerSecond, "movement.fuelRegenPerSecond", DomainRules.MovementNonNegative),
            ShipClearanceRadius = ShipClearanceRadius(dto.ShipClearanceRadius),
            MeteorLogClearanceRadius = MeteorLogClearanceRadius(dto.MeteorLogClearanceRadius),
            TickIntervalMilliseconds = TickInterval(dto.TickIntervalMilliseconds),
            MeteorSeed = dto.MeteorSeed ?? MovementConfig.DefaultMeteorSeed,
            MeteorStaticCount = MeteorCount(dto.MeteorStaticCount),
            MeteorRadius = Move(dto.MeteorRadius, MovementConfig.DefaultMeteorRadius, "movement.meteorRadius", DomainRules.MovementPositive),
            MeteorDamage = Move(dto.MeteorDamage, MovementConfig.DefaultMeteorDamage, "movement.meteorDamage", DomainRules.MovementPositive),
            MeteorSpeed = Move(dto.MeteorSpeed, MovementConfig.DefaultMeteorSpeed, "movement.meteorSpeed", DomainRules.MovementPositive),
            MeteorSpawnIntervalSeconds = MeteorSpawnInterval(dto.MeteorSpawnIntervalSeconds),
            MeteorFlightRadius = Move(dto.MeteorFlightRadius, MovementConfig.DefaultMeteorFlightRadius, "movement.meteorFlightRadius", DomainRules.MovementPositive),
            AfterburnerSpeedMultiplier = Move(
                dto.AfterburnerSpeedMultiplier,
                MovementConfig.DefaultAfterburnerSpeedMultiplier,
                "movement.afterburnerSpeedMultiplier",
                (value, @default, path) => DomainRules.MovementAtLeastOne(value, @default, path, "должно быть >= 1 (форсаж не может замедлять)")),
            BasePoints = BuildBasePoints(dto.BasePoints),
            ClassSpeedMultipliers = BuildClassSpeedMultipliers(dto.ClassSpeedMultipliers),
        };

        // Legacy JSON with only the old value stays fixed; new rules get a useful default range.
        var (meteorMinSpeed, meteorMaxSpeed) = MeteorRange(
            dto.MeteorMinSpeed, dto.MeteorMaxSpeed, dto.MeteorSpeed is null ? null : config.MeteorSpeed,
            MovementConfig.DefaultMeteorMinSpeed, MovementConfig.DefaultMeteorMaxSpeed,
            MovementConfig.MinimumMeteorFlightSpeed, MovementConfig.MaximumMeteorFlightSpeed,
            "movement.meteorMinSpeed", "movement.meteorMaxSpeed");
        var (meteorMinRadius, meteorMaxRadius) = MeteorRange(
            dto.MeteorMinFlightRadius, dto.MeteorMaxFlightRadius,
            dto.MeteorFlightRadius is null || config.MeteorFlightRadius <= 0 ? null : config.MeteorFlightRadius,
            MovementConfig.DefaultMeteorMinFlightRadius, MovementConfig.DefaultMeteorMaxFlightRadius,
            MovementConfig.MinimumMeteorFlightRadius, MovementConfig.MaximumMeteorFlightRadius,
            "movement.meteorMinFlightRadius", "movement.meteorMaxFlightRadius");
        return config with
        {
            MeteorMinSpeed = meteorMinSpeed,
            MeteorMaxSpeed = meteorMaxSpeed,
            MeteorMinFlightRadius = meteorMinRadius,
            MeteorMaxFlightRadius = meteorMaxRadius,
        };
    }

    private static double MeteorLogClearanceRadius(double? value)
    {
        var radius = value ?? MovementConfig.DefaultMeteorLogClearanceRadius;
        if (!double.IsFinite(radius) || radius < 0 || radius > 100)
            throw new RulesConfigException("movement.meteorLogClearanceRadius", "значение должно быть конечным и в диапазоне [0, 100]");
        return radius;
    }

    private static int TickInterval(int? value)
    {
        var interval = value ?? MovementConfig.DefaultTickIntervalMilliseconds;
        if (interval is < 1 or > MovementConfig.MaximumTickIntervalMilliseconds)
            throw new RulesConfigException("movement.tickIntervalMilliseconds", "значение должно быть в диапазоне 1..5000 мс");
        return interval;
    }

    private static double ShipClearanceRadius(double? value)
    {
        var radius = value ?? MovementConfig.DefaultShipClearanceRadius;
        if (!double.IsFinite(radius) || radius < 0 || radius > 100)
            throw new RulesConfigException("movement.shipClearanceRadius", "значение должно быть конечным и в диапазоне [0, 100]");
        return radius;
    }

    private static int MeteorCount(int? value)
    {
        var result = value ?? MovementConfig.DefaultMeteorStaticCount;
        if (result < 0 || result > MovementConfig.MaximumMeteorStaticCount)
            throw new RulesConfigException("movement.meteorStaticCount", $"значение должно быть от 0 до {MovementConfig.MaximumMeteorStaticCount}");
        return result;
    }

    private static (double Min, double Max) MeteorRange(
        double? minValue, double? maxValue, double? legacyValue,
        double defaultMin, double defaultMax, double minimumAllowed, double maximumAllowed,
        string minPath, string maxPath)
    {
        var min = minValue ?? legacyValue ?? defaultMin;
        var max = maxValue ?? legacyValue ?? defaultMax;
        if (!double.IsFinite(min) || min < minimumAllowed || min > maximumAllowed)
            throw new RulesConfigException(minPath, $"значение должно быть в диапазоне {minimumAllowed}..{maximumAllowed}");
        if (!double.IsFinite(max) || max < min || max > maximumAllowed)
            throw new RulesConfigException(maxPath, $"значение должно быть не меньше {min} и не больше {maximumAllowed}");
        return (min, max);
    }

    private static double MeteorSpawnInterval(double? value)
    {
        var result = value ?? MovementConfig.DefaultMeteorSpawnIntervalSeconds;
        if (!double.IsFinite(result) || result < MovementConfig.MinimumMeteorSpawnIntervalSeconds)
            throw new RulesConfigException("movement.meteorSpawnIntervalSeconds", $"значение должно быть не меньше {MovementConfig.MinimumMeteorSpawnIntervalSeconds} с");
        return result;
    }

    private static int NonNegative(int? value, int fallback, string path)
    {
        var result = value ?? fallback;
        if (result < 0) throw new RulesConfigException(path, "значение должно быть неотрицательным");
        return result;
    }

    /// <summary>Доменное правило движения: исключение правила → RulesConfigException с путём поля.</summary>
    private static double Move(double? value, double @default, string path, Func<double?, double, string, double> rule)
    {
        try
        {
            return rule(value, @default, path);
        }
        catch (InvalidOperationException e)
        {
            throw new RulesConfigException(path, e.Message);
        }
    }

    /// <summary>
    /// Точки баз из JSON. ЧАСТИЧНЫЙ пресет дополняется доменными значениями: незаданные точки
    /// берутся из MovementConfig.DefaultBasePoints — тогда существующий файл с одной точкой homeA
    /// продолжает работать, а спавн обеих сторон остаётся возможен (карта всегда содержит все три точки).
    /// </summary>
    private static IReadOnlyDictionary<BaseId, ShipPosition> BuildBasePoints(Dictionary<string, JsonElement>? points)
    {
        if (points is null)
        {
            return MovementConfig.DefaultBasePoints;
        }

        var result = new Dictionary<BaseId, ShipPosition>(MovementConfig.DefaultBasePoints);
        foreach (var (key, element) in points)
        {
            var path = $"movement.basePoints.{key}";
            if (!DomainRules.TryParseBaseId(key, out var baseId))
            {
                throw new RulesConfigException(path, $"неизвестная база '{key}' (доступны homeA, central, homeB)");
            }

            result[baseId] = ReadBasePoint(element, path);
        }

        return result;
    }

    /// <summary>Координаты точки: массив из двух КОНЕЧНЫХ чисел; null/не число/1e400 — ошибкa с путём x/y.</summary>
    private static ShipPosition ReadBasePoint(JsonElement element, string path)
    {
        if (element.ValueKind is not JsonValueKind.Array)
        {
            throw new RulesConfigException(path, "точка базы — массив из двух чисел [x, y]");
        }

        if (element.GetArrayLength() < 2)
        {
            throw new RulesConfigException(path, "точка базы — массив из двух чисел [x, y]");
        }

        return new ShipPosition(ReadCoordinate(element[0], $"{path}.x"), ReadCoordinate(element[1], $"{path}.y"));
    }

    private static double ReadCoordinate(JsonElement element, string axisPath)
    {
        if (element.ValueKind is JsonValueKind.Null)
        {
            throw new RulesConfigException(axisPath, "координата не задана (null)");
        }

        if (element.ValueKind is not JsonValueKind.Number || !TryFiniteDouble(element, out var value))
        {
            throw new RulesConfigException(axisPath, "координата должна быть конечным числом");
        }

        return value;
    }

    /// <summary>Число из JSON: конечное (переполнение double, например 1e400, отклоняется).</summary>
    private static bool TryFiniteDouble(JsonElement element, out double value)
    {
        try
        {
            value = element.GetDouble();
        }
        catch (FormatException)
        {
            value = double.NaN;
        }

        return double.IsFinite(value);
    }

    private static IReadOnlyDictionary<string, double> BuildClassSpeedMultipliers(Dictionary<string, double>? multipliers)
    {
        if (multipliers is null)
        {
            return MovementConfig.DefaultClassSpeedMultipliers;
        }

        foreach (var (className, multiplier) in multipliers)
        {
            if (!double.IsFinite(multiplier) || multiplier <= 0)
            {
                throw new RulesConfigException($"movement.classSpeedMultipliers.{className}", "множитель скорости должен быть конечным числом > 0");
            }
        }

        return multipliers;
    }

    // --- rating ---

    private static EloConfig BuildRating(RatingDto? dto)
    {
        if (dto is null)
        {
            return new EloConfig();
        }

        // Дефолты Эло — из домена (EloConfig), ограничения — DomainRules; адаптер не заводит своих чисел.
        var @default = new EloConfig();
        return new EloConfig
        {
            StartRating = dto.StartRating ?? @default.StartRating,
            D = EloRule(dto.D, @default.D, "rating.d", DomainRules.EloGreaterThanZero),
            NoviceK = EloRule(dto.NoviceK, @default.NoviceK, "rating.noviceK", DomainRules.EloGreaterThanZero),
            NormalK = EloRule(dto.NormalK, @default.NormalK, "rating.normalK", DomainRules.EloGreaterThanZero),
            MasterK = EloRule(dto.MasterK, @default.MasterK, "rating.masterK", DomainRules.EloGreaterThanZero),
            NoviceGamesThreshold = EloRule(dto.NoviceGamesThreshold, @default.NoviceGamesThreshold, "rating.noviceGamesThreshold", DomainRules.EloNonNegative),
            MasterRatingThreshold = dto.MasterRatingThreshold ?? @default.MasterRatingThreshold,
            DrawScore = EloRule01(dto.DrawScore, @default.DrawScore, "rating.drawScore", DomainRules.EloInRange01),
        };
    }

    /// <summary>Доменное правило Эло: исключение правила → RulesConfigException с путём поля.</summary>
    private static int EloRule(int? value, int @default, string path, Func<int?, int, string, int> rule)
    {
        try
        {
            return rule(value, @default, path);
        }
        catch (InvalidOperationException e)
        {
            throw new RulesConfigException(path, e.Message);
        }
    }

    /// <summary>Доменное правило Эло (дробь): исключение правила → RulesConfigException с путём поля.</summary>
    private static double EloRule01(double? value, double @default, string path, Func<double?, double, string, double> rule)
    {
        try
        {
            return rule(value, @default, path);
        }
        catch (InvalidOperationException e)
        {
            throw new RulesConfigException(path, e.Message);
        }
    }

    // --- DTO: форма JSON-файла; неизвестные свойства запрещены ---

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class RootDto
    {
        public ModeDto? Mode { get; set; }
        public MovementDto? Movement { get; set; }
        public RatingDto? Rating { get; set; }
        public FleetDto? Fleet { get; set; }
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
        public Dictionary<string, JsonElement>? BasePoints { get; set; } // координаты валидируем вручную (null/1e400 — с путём)
        public Dictionary<string, double>? ClassSpeedMultipliers { get; set; }
        public double? UnknownClassSpeedMultiplier { get; set; }
        public double? AfterburnerSpeedMultiplier { get; set; }
        public double? AfterburnerFuelPerSecond { get; set; }
        public double? FuelCapacity { get; set; }
        public double? FuelRegenPerSecond { get; set; }
        public double? ShipClearanceRadius { get; set; }
        public double? MeteorLogClearanceRadius { get; set; }
        public int? TickIntervalMilliseconds { get; set; }
        public int? MeteorSeed { get; set; }
        public int? MeteorStaticCount { get; set; }
        public double? MeteorRadius { get; set; }
        public double? MeteorDamage { get; set; }
        public double? MeteorSpeed { get; set; }
        public double? MeteorMinSpeed { get; set; }
        public double? MeteorMaxSpeed { get; set; }
        public double? MeteorSpawnIntervalSeconds { get; set; }
        public double? MeteorFlightRadius { get; set; }
        public double? MeteorMinFlightRadius { get; set; }
        public double? MeteorMaxFlightRadius { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class FleetDto
    {
        public int? StartingBudget { get; set; }
        public int? MaxShipsPerFleet { get; set; }
        public int? MaxShipsPerClass { get; set; }
        public FleetPricesDto? Prices { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class FleetPricesDto
    {
        public int? Medium { get; set; }
        public int? Light { get; set; }
        public int? Scout { get; set; }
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
