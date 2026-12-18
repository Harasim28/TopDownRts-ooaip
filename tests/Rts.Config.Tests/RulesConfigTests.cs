using Rts.Domain;

namespace Rts.Config.Tests;

/// <summary>
/// Эксперимент (ветка experiment/json-rules-config): загрузка ПАРАМЕТРОВ игры из JSON
/// через Rts.Config. Проверяется: эталонный файл = дефолты домена, пустой объект = дефолты,
/// неизвестные свойства/типы/значения и ошибки чтения файла — RulesConfigException с путём свойства.
/// </summary>
public class RulesConfigTests
{
    // --- для сценария «от загрузки пресета до спавна обеих сторон» ---

    private static readonly PlayerId P1 = new("p1");
    private static readonly PlayerId P2 = new("p2");
    private static readonly PlayerId P3 = new("p3");
    private static readonly PlayerId P4 = new("p4");
    private static readonly Team TeamA = new(0);

    // --- happy path ---

    [Fact]
    public void Тик_и_лимиты_клиентского_слоя_берутся_из_правил()
    {
        var defaults = RulesConfig.Parse("{}");
        Assert.Equal(500, defaults.Movement.TickIntervalMilliseconds);

        var configured = RulesConfig.Parse("""{"movement":{"tickIntervalMilliseconds":750},"fleet":{"startingBudget":100,"maxShipsPerFleet":3,"maxShipsPerClass":2}}""");
        Assert.Equal(750, configured.Movement.TickIntervalMilliseconds);
        Assert.Equal(3, configured.Fleet.MaxShipsPerFleet);
        Assert.Equal(2, configured.Fleet.MaxShipsPerClass);
    }

    [Fact]
    public void Эталонный_файл_даёт_дефолтные_правила_движение_и_рейтинг()
    {
        var config = RulesConfig.Load("rules.example.json");
        Assert.Equal(100, config.Fleet.PurchaseCapPoints);
        Assert.Equal(30, config.Fleet.ShipClasses["medium"].Cost);
        Assert.Equal(20, config.Fleet.ShipClasses["light"].Cost);
        Assert.Equal(10, config.Fleet.ShipClasses["scout"].Cost);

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
        Assert.Equal(expectedMovement.ShipClearanceRadius, config.Movement.ShipClearanceRadius);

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

    [Theory]
    [InlineData("startingBudget", 0)]
    [InlineData("startingBudget", 10001)]
    [InlineData("medium", 0)]
    [InlineData("medium", 10001)]
    [InlineData("light", -2)]
    [InlineData("scout", 10001)]
    public void Fleet_JSON_rejects_nonpositive_or_excessive_values(string key, int value)
    {
        var json = key == "startingBudget"
            ? $"{{ \"fleet\": {{ \"startingBudget\": {value} }} }}"
            : $"{{ \"fleet\": {{ \"prices\": {{ \"{key}\": {value} }} }} }}";
        Assert.Throws<RulesConfigException>(() => RulesConfig.Parse(json));
    }

    [Fact]
    public void Fleet_JSON_updates_domain_class_prices()
    {
        var config = RulesConfig.Parse("""{ "fleet": { "startingBudget": 75, "prices": { "medium": 25, "light": 15, "scout": 5 } } }""");
        Assert.Equal(75, config.Fleet.PurchaseCapPoints);
        Assert.Equal(25, config.Fleet.ShipClasses["medium"].Cost);
        Assert.Equal(15, config.Fleet.ShipClasses["light"].Cost);
        Assert.Equal(5, config.Fleet.ShipClasses["scout"].Cost);
    }

    [Fact]
    public void Радиус_клиренса_поддерживает_дефолт_и_валидацию()
    {
        Assert.Equal(10, RulesConfig.Parse("{}").Movement.ShipClearanceRadius);
        Assert.Equal(25, RulesConfig.Parse("""{ "movement": { "shipClearanceRadius": 25 } }""").Movement.ShipClearanceRadius);
        Assert.Throws<RulesConfigException>(() => RulesConfig.Parse("""{ "movement": { "shipClearanceRadius": -1 } }"""));
        Assert.Throws<RulesConfigException>(() => RulesConfig.Parse("""{ "movement": { "shipClearanceRadius": 101 } }"""));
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

    /// <summary>Ревизия «Валидация JSON»: числовое «999» Enum.TryParse пропускал бы как значение enum —
    /// домен признаёт только определённые значения Mode, всё прочее (и «999») отклоняется с путём.</summary>
    [Fact]
    public void Числовой_мусор_в_mode_type_отклоняется()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "mode": { "type": "999" } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("mode.type", rulesEx.Message);
        Assert.Contains("999", rulesEx.Message);
    }

    /// <summary>Ревизия «Валидация JSON»: null-координата точки базы — RulesConfigException с путём поля.</summary>
    [Fact]
    public void Null_координата_точки_базы_отклоняется_с_путём_оси()
    {
        var ex = Record.Exception(() => RulesConfig.Parse(
            """{ "movement": { "basePoints": { "homeA": [null, 1000] } } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("movement.basePoints.homeA.x", rulesEx.Message);
        Assert.Contains("null", rulesEx.Message);
    }

    /// <summary>Валидация JSON: переполнение double (1e400) отклоняется с путём поля.</summary>
    [Theory]
    [InlineData("""{ "movement": { "meteorStaticCount": 501 } }""", "movement.meteorStaticCount")]
    [InlineData("""{ "movement": { "meteorSpawnIntervalSeconds": 1e-20 } }""", "movement.meteorSpawnIntervalSeconds")]
    public void Ограничения_метеоритов_проверяются_с_путём(string json, string path)
    {
        var exception = Assert.Throws<RulesConfigException>(() => RulesConfig.Parse(json));
        Assert.Contains(path, exception.Message);
    }

    [Theory]
    [InlineData("""{ "movement": { "meteorMinSpeed": 200, "meteorMaxSpeed": 100 } }""", "movement.meteorMaxSpeed")]
    [InlineData("""{ "movement": { "meteorMinFlightRadius": 30, "meteorMaxFlightRadius": 10 } }""", "movement.meteorMaxFlightRadius")]
    [InlineData("""{ "movement": { "meteorDamage": 0 } }""", "movement.meteorDamage")]
    [InlineData("""{ "movement": { "meteorFlightRadius": 0 } }""", "movement.meteorFlightRadius")]
    public void Максимум_диапазона_метеорита_меньше_минимума_отклоняется(string json, string path)
    {
        var exception = Assert.Throws<RulesConfigException>(() => RulesConfig.Parse(json));
        Assert.Contains(path, exception.Message);
    }

    [Fact]
    public void Старые_поля_скорости_и_радиуса_остаются_рабочими_как_значения_диапазона()
    {
        var config = RulesConfig.Parse("""{ "movement": { "meteorSpeed": 99, "meteorFlightRadius": 17 } }""").Movement;
        Assert.Equal(99, config.MeteorMinSpeed);
        Assert.Equal(99, config.MeteorMaxSpeed);
        Assert.Equal(17, config.MeteorMinFlightRadius);
        Assert.Equal(17, config.MeteorMaxFlightRadius);
    }

    [Fact]
    public void Число_1e400_в_mapWidth_отклоняется_с_путём()
    {
        var ex = Record.Exception(() => RulesConfig.Parse("""{ "movement": { "mapWidth": 1e400 } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("movement.mapWidth", rulesEx.Message);
    }

    /// <summary>Переполнение double в координатах точки тоже отклоняется с путём оси.</summary>
    [Fact]
    public void Число_1e400_в_координате_отклоняется_с_путём_оси()
    {
        var ex = Record.Exception(() => RulesConfig.Parse(
            """{ "movement": { "basePoints": { "homeA": [500, 1e400] } } }"""));

        var rulesEx = Assert.IsType<RulesConfigException>(ex);
        Assert.Contains("movement.basePoints.homeA.y", rulesEx.Message);
    }

    // --- ревизия «Карта из JSON»: частичный пресет дополняется доменными значениями ---

    [Fact]
    public void Часть_точек_баз_дополняется_доменными_дефолтами()
    {
        var config = RulesConfig.Parse("""{ "movement": { "basePoints": { "homeA": [300, 1000] } } }""");

        // заданная точка — из файла, остальные две — доменные дефолты: карта всегда полная
        Assert.Equal(3, config.Movement.BasePoints.Count);
        Assert.Equal(new ShipPosition(300, 1000), config.Movement.BasePoints[BaseId.HomeA]);
        Assert.Equal(MovementConfig.DefaultBasePoints[BaseId.Central], config.Movement.BasePoints[BaseId.Central]);
        Assert.Equal(MovementConfig.DefaultBasePoints[BaseId.HomeB], config.Movement.BasePoints[BaseId.HomeB]);
    }

    /// <summary>Полный путь: загрузка пресета с ОДНОЙ точкой homeA → спавн ОБОИХ сторон успешен
    /// (карта содержит все три точки, спавн у homeB возможен; раньше падал на CenterOf(HomeB)).</summary>
    [Fact]
    public void От_загрузки_пресета_с_одной_точкой_до_спавна_обеих_сторон()
    {
        var config = RulesConfig.Parse("""{ "movement": { "basePoints": { "homeA": [300, 1000] } } }""");

        var rooms = new RoomService();
        var created = rooms.CreateRoom(P1);
        rooms.Join(created.Room.Id, P2);
        rooms.Join(created.Room.Id, P3);
        rooms.Join(created.Room.Id, P4);
        var session = GameSessionService.StartFromRoom(rooms, created.Room.Id, HostRuleSet.Default(), movement: config.Movement);

        session.SetFleet(P1, [new ShipUnit(new ShipId("a1"), "scout", 30, 10)]);
        session.SetFleet(P3, [new ShipUnit(new ShipId("b1"), "scout", 30, 10)]);
        session.ConfirmFleet(P1);
        Assert.NotNull(session.ConfirmFleet(P3)); // пара стартует на втором подтверждении
        session.SetFleet(P2, [new ShipUnit(new ShipId("a2"), "scout", 30, 10)]);
        session.SetFleet(P4, [new ShipUnit(new ShipId("b2"), "scout", 30, 10)]);
        session.ConfirmFleet(P2); // пара ещё не дозакупилась (P4 не подтвердил) — это нормально
        Assert.NotNull(session.ConfirmFleet(P4)); // спавн второй стороны не падает на homeB

        var state = session.GetState();
        Assert.True(state.BattleStarted);
        Assert.Equal(4, state.Ships.Count); // по одному кораблю на игрока, обе пары заспавнены
        foreach (var ship in state.Ships)
        {
            var homeSide = ship.Team == TeamA
                ? config.Movement.BasePoints[BaseId.HomeA]
                : config.Movement.BasePoints[BaseId.HomeB];
            Assert.True(ship.Position.DistanceTo(homeSide) <= config.Movement.BaseZoneRadius,
                $"корабль {ship.Ship.Value} спавнится в зоне своей стороны");
        }
    }

    // --- ошибки файла ---

    [Theory]
    [InlineData("meteorStaticCount", "-1")]
    [InlineData("meteorStaticCount", "501")]
    [InlineData("meteorSpawnIntervalSeconds", "1e-20")]
    [InlineData("meteorRadius", "-1")]
    [InlineData("meteorRadius", "1e400")]
    [InlineData("meteorDamage", "-1")]
    [InlineData("meteorDamage", "1e400")]
    [InlineData("meteorSpeed", "-1")]
    [InlineData("meteorSpeed", "0")]
    [InlineData("meteorSpawnIntervalSeconds", "0")]
    [InlineData("meteorFlightRadius", "-1")]
    public void Неверные_правила_метеоритов_отклоняются(string property, string value)
    {
        var ex = Assert.Throws<RulesConfigException>(() => RulesConfig.Parse($"{{ \"movement\": {{ \"{property}\": {value} }} }}"));
        Assert.Contains(property, ex.Message);
    }

    [Fact]
    public void Отсутствующий_файл_даёт_RulesConfigException_а_не_FileNotFoundException()
    {
        var ex = Record.Exception(() => RulesConfig.Load("нет_такого_файла.json"));

        Assert.IsType<RulesConfigException>(ex);
        Assert.IsNotType<FileNotFoundException>(ex);
    }
}
