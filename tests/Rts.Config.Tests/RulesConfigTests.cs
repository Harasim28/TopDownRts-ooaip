using Rts.Domain;

namespace Rts.Config.Tests;

/// <summary>
/// Эксперимент (ветка experiment/json-rules-config): загрузка ПАРАМЕТРОВ игры из JSON
/// через Rts.Config. Проверяется: эталонный файл = дефолты домена, пустой объект = дефолты,
/// неизвестные свойства/типы/значения и ошибки чтения файла — RulesConfigException с путём свойства.
/// </summary>
public class RulesConfigTests
{
    // --- happy path ---

    [Fact]
    public void Эталонный_файл_даёт_дефолтные_правила_движение_и_рейтинг()
    {
        var config = RulesConfig.Load("rules.example.json");

        var expectedMode = HostRuleSet.Default();
        Assert.Equal(expectedMode.Mode, config.Mode.Mode);
        Assert.Equal(expectedMode.HoldAllBasesMinutes, config.Mode.HoldAllBasesMinutes);
        Assert.Equal(expectedMode.VictoryScoreThreshold, config.Mode.VictoryScoreThreshold);
        Assert.Equal(expectedMode.OwnBaseScorePerMinute, config.Mode.OwnBaseScorePerMinute);
        Assert.Equal(expectedMode.CentralBaseScorePerMinute, config.Mode.CentralBaseScorePerMinute);
        Assert.Equal(expectedMode.EnemyBaseScorePerMinute, config.Mode.EnemyBaseScorePerMinute);
        Assert.Equal(expectedMode.CaptureSeconds, config.Mode.CaptureSeconds);

        var expectedMovement = MovementConfig.Default();
        Assert.Equal(expectedMovement.MapWidth, config.Movement.MapWidth);
        Assert.Equal(expectedMovement.MapHeight, config.Movement.MapHeight);
        Assert.Equal(expectedMovement.BaseZoneRadius, config.Movement.BaseZoneRadius);
        Assert.Equal(expectedMovement.BaseSpeedUnitsPerSecond, config.Movement.BaseSpeedUnitsPerSecond);
        Assert.Equal(expectedMovement.UnknownClassSpeedMultiplier, config.Movement.UnknownClassSpeedMultiplier);
        Assert.Equal(expectedMovement.AfterburnerSpeedMultiplier, config.Movement.AfterburnerSpeedMultiplier);
        Assert.Equal(expectedMovement.AfterburnerFuelPerSecond, config.Movement.AfterburnerFuelPerSecond);
        Assert.Equal(expectedMovement.FuelCapacity, config.Movement.FuelCapacity);
        Assert.Equal(expectedMovement.FuelRegenPerSecond, config.Movement.FuelRegenPerSecond);

        // словари — поэлементно, без опоры на семантику сравнения словарей в xunit
        Assert.Equal(expectedMovement.BasePoints.Count, config.Movement.BasePoints.Count);
        foreach (var (baseId, position) in expectedMovement.BasePoints)
        {
            Assert.True(config.Movement.BasePoints.TryGetValue(baseId, out var actual));
            Assert.Equal(position, actual);
        }

        Assert.Equal(expectedMovement.ClassSpeedMultipliers.Count, config.Movement.ClassSpeedMultipliers.Count);
        foreach (var (className, multiplier) in expectedMovement.ClassSpeedMultipliers)
        {
            Assert.True(config.Movement.ClassSpeedMultipliers.TryGetValue(className, out var actual));
            Assert.Equal(multiplier, actual);
        }

        var expectedRating = new EloConfig();
        Assert.Equal(expectedRating.StartRating, config.Rating.StartRating);
        Assert.Equal(expectedRating.D, config.Rating.D);
        Assert.Equal(expectedRating.NoviceK, config.Rating.NoviceK);
        Assert.Equal(expectedRating.NormalK, config.Rating.NormalK);
        Assert.Equal(expectedRating.MasterK, config.Rating.MasterK);
        Assert.Equal(expectedRating.NoviceGamesThreshold, config.Rating.NoviceGamesThreshold);
        Assert.Equal(expectedRating.MasterRatingThreshold, config.Rating.MasterRatingThreshold);
        Assert.Equal(expectedRating.DrawScore, config.Rating.DrawScore);
    }

    [Fact]
    public void Пустой_объект_даёт_дефолты_всех_секций()
    {
        var config = RulesConfig.Parse("{}");

        Assert.Equal(HostRuleSet.Default().CaptureSeconds, config.Mode.CaptureSeconds);
        Assert.Equal(MovementConfig.Default().MapWidth, config.Movement.MapWidth);
        Assert.Equal(MovementConfig.Default().BasePoints.Count, config.Movement.BasePoints.Count);
        Assert.Equal(MovementConfig.Default().ClassSpeedMultipliers.Count, config.Movement.ClassSpeedMultipliers.Count);
        Assert.Equal(new EloConfig().D, config.Rating.D);
    }

    // --- ошибки формата ---

    [Fact]
    public void Неизвестное_свойство_в_секции_движения_отклоняется()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "movement": { "nope": 1 } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("nope", rulesEx.Message);
    }

    [Fact]
    public void Строка_вместо_числа_отклоняется()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "movement": { "fuelCapacity": "много" } }"""));

        Assert.IsType<RulesConfigException>(ex);
    }

    // --- валидация значений ---

    [Fact]
    public void Секунды_захвата_ниже_диапазона_отклоняются_с_указанием_диапазона()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "mode": { "captureSeconds": 3 } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("mode.captureSeconds", rulesEx.Message);
        Assert.Contains("5..60", rulesEx.Message);
    }

    [Fact]
    public void Нулевая_ширина_карты_отклоняется()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "movement": { "mapWidth": 0 } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("movement.mapWidth", rulesEx.Message);
        Assert.Contains("> 0", rulesEx.Message);
    }

    [Fact]
    public void DrawScore_вне_диапазона_0_1_отклоняется()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "rating": { "drawScore": 1.5 } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("rating.drawScore", rulesEx.Message);
    }

    [Fact]
    public void Неподдержанный_режим_отклоняется()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "mode": { "type": "Deathmatch" } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("mode.type", rulesEx.Message);
        Assert.Contains("Deathmatch", rulesEx.Message);
    }

    // --- ошибки файла ---

    [Fact]
    public void Отсутствующий_файл_даёт_RulesConfigException_а_не_FileNotFoundException()
    {
        var ex = Record.Exception(() => RulesConfig.Load("нет_такого_файла.json"));

        Assert.IsType<RulesConfigException>(ex);
        Assert.IsNotType<FileNotFoundException>(ex);
    }
}
