namespace Rts.Domain.Tests;

/// <summary>
/// Интеграционные сценарии «полного игрового хода» (кадры 1 + 3a/3b + 4a/4b + 5):
/// карта и движение — прямо через IBaseMap/IFleetMovementService (числа берём из конфига),
/// полный ход 2v2 — через IGameSession: комната → лобби → закуп → MatchStarted →
/// движение → базы → бой лэйнов → исход → рейтинг.
/// </summary>
public class GameSessionTests
{
    private static readonly PlayerId P1 = new("p1");
    private static readonly PlayerId P2 = new("p2");
    private static readonly PlayerId P3 = new("p3");
    private static readonly PlayerId P4 = new("p4");
    private static readonly Team TeamA = new(0);
    private static readonly Team TeamB = new(1);

    private static MovementConfig Cfg => MovementConfig.Default();

    [Fact]
    public void GameSession_настраивает_дальность_и_ближайшую_цель_по_позициям()
    {
        var rooms = new RoomService();
        var room = rooms.CreateRoom(P1).Room.Id;
        rooms.Join(room, P2);
        rooms.Join(room, P3);
        rooms.Join(room, P4);
        rooms.Start(room, P1);
        var movement = new FleetMovementService();
        var movementConfig = MovementConfig.Default() with
        {
            MeteorStaticCount = 0,
            MeteorDamage = 0,
            MeteorSpawnIntervalSeconds = 10000,
            BaseSpeedUnitsPerSecond = 1000,
            BaseZoneRadius = 0.1,
            BasePoints = new Dictionary<BaseId, ShipPosition>
            {
                [BaseId.HomeA] = new(100, 100),
                [BaseId.Central] = new(1000, 1000),
                [BaseId.HomeB] = new(115, 100),
            },
        };
        var session = GameSessionService.StartFromRoom(
            rooms, room, HostRuleSet.Default(), movement: movementConfig, tuning: new GameSessionTuning { WeaponRange = 50, SpawnOffsetPerPlayer = 0, SpawnSpreadPerShip = 60 },
            movementService: movement);
        var profile = TestBalance.Balance.ShipClasses["medium"];
        ShipUnit NewShip(string id) => new(new ShipId(id), "medium", profile.Hull, profile.Shield);
        session.SetFleet(P1, [NewShip("attacker")]);
        session.SetFleet(P2, [NewShip("attacker-b")]);
        session.SetFleet(P3, [NewShip("far-1"), NewShip("near"), NewShip("far-2")]);
        session.SetFleet(P4, [NewShip("near-b"), NewShip("far-b-1"), NewShip("far-b-2")]);
        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);

        movement.SetPath(new MoveKey(P1, new ShipId("attacker")), [new Waypoint(new ShipPosition(106, 100))]);
        movement.SetPath(new MoveKey(P2, new ShipId("attacker-b")), [new Waypoint(new ShipPosition(106, 100))]);
        var nearKey = new MoveKey(P3, new ShipId("near"));
        var farKey = new MoveKey(P3, new ShipId("far-1"));

        session.Tick(TimeSpan.FromMilliseconds(1));

        var state = session.GetState();
        Assert.True(state.Ships.Single(ship => ship.Player == nearKey.Owner && ship.Ship == nearKey.Ship).Hull < profile.Hull);
        Assert.Equal(profile.Hull, state.Ships.Single(ship => ship.Player == farKey.Owner && ship.Ship == farKey.Ship).Hull);
    }

    [Fact]
    public async Task SetPath_отклоняет_NaN_без_изменения_маршрута_и_тик_завершается()
    {
        var movement = new FleetMovementService();
        var key = new MoveKey(P1, new ShipId("nan-path"));
        movement.RegisterShip(key, "scout", new ShipPosition(10, 10));
        movement.SetPath(key, [new Waypoint(new ShipPosition(20, 10))]);

        Assert.Throws<ArgumentException>(() => movement.SetPath(key, [new Waypoint(new ShipPosition(double.NaN, 30))]));
        Assert.True(movement.IsMoving(key));
        Assert.Equal(new ShipPosition(10, 10), movement.PositionOf(key));
        var tick = Task.Run(() => movement.Tick(TimeSpan.FromSeconds(1)));
        await tick.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.NotEqual(new ShipPosition(10, 10), movement.PositionOf(key));
    }

    [Fact]
    public async Task RegisterShip_отклоняет_NaN_не_регистрируя_корабль_и_тик_завершается()
    {
        var movement = new FleetMovementService();
        var key = new MoveKey(P1, new ShipId("nan-spawn"));

        Assert.Throws<ArgumentException>(() => movement.RegisterShip(key, "scout", new ShipPosition(10, double.NaN)));
        movement.RegisterShip(key, "scout", new ShipPosition(10, 10));
        var tick = Task.Run(() => movement.Tick(TimeSpan.FromMilliseconds(1)));
        await tick.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(new ShipPosition(10, 10), movement.PositionOf(key));
    }

    [Fact]
    public void AddFuel_отклоняет_NaN_и_отрицательное_значение()
    {
        var movement = new FleetMovementService();
        var key = new MoveKey(P1, new ShipId("fuel"));
        movement.RegisterShip(key, "scout", new ShipPosition(10, 10));
        var fuel = movement.FuelOf(key);

        Assert.Throws<ArgumentOutOfRangeException>(() => movement.AddFuel(key, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => movement.AddFuel(key, -1));
        Assert.Equal(fuel, movement.FuelOf(key));
    }

    [Fact]
    public void Частые_клики_и_большой_шаг_не_пересекают_метеорит()
    {
        var config = new MovementConfig { ShipClearanceRadius = 10 };
        var meteor = new StaticMeteor(new ShipPosition(100, 0), 20, StaticMeteorType.Rocky);
        var movement = new FleetMovementService(config);
        var key = new MoveKey(new PlayerId("p"), new ShipId("s"));
        movement.RegisterShip(key, "medium", new ShipPosition(0, 0));
        var obstacle = new[] { meteor };

        for (var i = 0; i < 20; i++)
        {
            movement.SetPath(key, [new Waypoint(new ShipPosition(200, i - 10))]);
            movement.Tick(TimeSpan.FromSeconds(1), obstacle);
            Assert.True(movement.PositionOf(key).DistanceTo(meteor.Position) >= 30 - 1e-8);
        }

        movement.SetPath(key, [new Waypoint(new ShipPosition(200, 0))]);
        movement.Tick(TimeSpan.FromSeconds(10), obstacle);
        Assert.True(movement.PositionOf(key).DistanceTo(meteor.Position) >= 30 - 1e-8);
    }

    [Fact]
    public void Цель_внутри_метеорита_подрезается_и_корабль_изнутри_выталкивается()
    {
        var config = new MovementConfig { ShipClearanceRadius = 10 };
        var meteor = new StaticMeteor(new ShipPosition(100, 0), 20, StaticMeteorType.Rocky);
        var obstacle = new[] { meteor };
        var movement = new FleetMovementService(config);
        var key = new MoveKey(new PlayerId("p"), new ShipId("s"));
        movement.RegisterShip(key, "medium", new ShipPosition(0, 0));
        movement.SetPath(key, [new Waypoint(new ShipPosition(105, 0))]);
        movement.Tick(TimeSpan.FromSeconds(10), obstacle);
        Assert.True(movement.PositionOf(key).DistanceTo(meteor.Position) >= 30 - 1e-8);

        var inside = new FleetMovementService(config);
        inside.RegisterShip(key, "medium", new ShipPosition(105, 0));
        inside.Tick(TimeSpan.FromSeconds(1), obstacle);
        Assert.InRange(inside.PositionOf(key).DistanceTo(meteor.Position), 30 - 1e-7, 30 + 1e-7);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void Конфигурация_движения_отклоняет_невалидный_расход_форсажа(double fuelPerSecond)
    {
        var config = new MovementConfig { AfterburnerFuelPerSecond = fuelPerSecond };

        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetMovementService(config));
    }

    [Fact]
    public void Генерация_метеоритов_воспроизводима_и_не_пересекает_базы_и_стартовые_позиции()
    {
        var config = new MovementConfig { MeteorSeed = 823, MeteorStaticCount = 30 };
        var starts = new[] { new ShipPosition(370, 1000), new ShipPosition(430, 1000) };
        var first = MeteorField.Generate(config, starts);
        var second = MeteorField.Generate(config, starts);
        Assert.Equal(first, second);
        Assert.True(first.Count <= config.MeteorStaticCount);
        foreach (var meteor in first)
        {
            Assert.All(config.BasePoints.Values, point => Assert.True(meteor.Position.DistanceTo(point) > config.BaseZoneRadius + meteor.Radius));
            Assert.All(starts, point => Assert.True(meteor.Position.DistanceTo(point) > meteor.Radius * 2));
        }
    }

    [Fact]
    public void Летающие_метеориты_появляются_со_всех_сторон_и_диапазоны_воспроизводимы()
    {
        var config = new MovementConfig
        {
            MeteorSeed = 71,
            MapWidth = 1000,
            MapHeight = 800,
            MeteorSpeed = 120,
            MeteorFlightRadius = 20,
            MeteorMinSpeed = 50,
            MeteorMaxSpeed = 500,
            MeteorMinFlightRadius = 5,
            MeteorMaxFlightRadius = 40,
            MeteorSpawnIntervalSeconds = 1,
        };
        static (long Id, double Radius, double Speed, double DirectionX, double DirectionY, double InitialX, double InitialY)[] SpawnMany(MovementConfig rules)
        {
            var field = new MeteorField(rules);
            var seen = new Dictionary<long, (long Id, double Radius, double Speed, double DirectionX, double DirectionY, double InitialX, double InitialY)>();
            var ships = new Dictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)>();
            for (var i = 0; i < 100; i++)
            {
                field.Tick(TimeSpan.FromSeconds(1), ships);
                foreach (var meteor in field.FlyingMeteors)
                    seen.TryAdd(meteor.Id, (meteor.Id, meteor.Radius,
                        Math.Sqrt(meteor.Velocity.X * meteor.Velocity.X + meteor.Velocity.Y * meteor.Velocity.Y),
                        meteor.Velocity.X, meteor.Velocity.Y, meteor.InitialPosition.X, meteor.InitialPosition.Y));
            }
            return seen.Values.OrderBy(m => m.Id).ToArray();
        }

        var first = SpawnMany(config);
        var second = SpawnMany(config);
        Assert.Equal(first, second);
        Assert.True(first.Length >= 100);
        Assert.Contains(first, m => m.DirectionX > 0);
        Assert.Contains(first, m => m.DirectionX < 0);
        Assert.Contains(first, m => m.DirectionY > 0);
        Assert.Contains(first, m => m.DirectionY < 0);
        Assert.Contains(first, m => Math.Abs(m.DirectionX) > 0.1 && Math.Abs(m.DirectionY) > 0.1);
        Assert.Contains(first, m => Math.Abs(Math.Atan2(m.DirectionY, m.DirectionX) * 180 / Math.PI % 45) > 1);
        var quadrants = first.Select(m => (m.DirectionX >= 0, m.DirectionY >= 0)).Distinct().Count();
        Assert.Equal(4, quadrants);
        foreach (var meteor in first)
        {
            ShipPosition inward;
            if (meteor.InitialX < 0)
            {
                inward = new ShipPosition(1, 0);
                Assert.InRange(meteor.InitialY, 0, config.MapHeight);
                Assert.Equal(meteor.Radius + 1, -meteor.InitialX, 8);
            }
            else if (meteor.InitialX > config.MapWidth)
            {
                inward = new ShipPosition(-1, 0);
                Assert.InRange(meteor.InitialY, 0, config.MapHeight);
                Assert.Equal(meteor.Radius + 1, meteor.InitialX - config.MapWidth, 8);
            }
            else if (meteor.InitialY < 0)
            {
                inward = new ShipPosition(0, 1);
                Assert.InRange(meteor.InitialX, 0, config.MapWidth);
                Assert.Equal(meteor.Radius + 1, -meteor.InitialY, 8);
            }
            else
            {
                inward = new ShipPosition(0, -1);
                Assert.InRange(meteor.InitialX, 0, config.MapWidth);
                Assert.Equal(meteor.Radius + 1, meteor.InitialY - config.MapHeight, 8);
            }
            Assert.True(meteor.InitialX < 0 || meteor.InitialX > config.MapWidth
                || meteor.InitialY < 0 || meteor.InitialY > config.MapHeight);
            Assert.True(meteor.DirectionX * inward.X + meteor.DirectionY * inward.Y > 0);
        }
        var radii = first.Select(m => m.Radius).ToArray();
        Assert.All(radii, radius => Assert.InRange(radius, config.MeteorMinFlightRadius, config.MeteorMaxFlightRadius));
        Assert.NotEqual(radii.Min(), radii.Max());
        var speeds = first.Select(m => m.Speed).ToArray();
        Assert.All(speeds, speed => Assert.InRange(speed, config.MeteorMinSpeed, config.MeteorMaxSpeed));
        Assert.NotEqual(speeds.Min(), speeds.Max());
    }

    [Fact]
    public void Крупный_летящий_метеорит_наносит_больше_урона()
    {
        var config = new MovementConfig { MapWidth = 100, MapHeight = 100, MeteorStaticCount = 0, MeteorFlightRadius = 10 };
        static int HullAfterHit(MovementConfig rules, double radius)
        {
            var field = new MeteorField(rules);
            var ship = new ShipUnit(new ShipId($"radius-{radius}"), "medium", 100, 0);
            var key = new MoveKey(new PlayerId("p1"), ship.Id);
            field.AddFlying(new FlyingMeteor(1, new ShipPosition(10, 50), radius,
                new ShipPosition(0, 0), rules.MeteorDamage * radius / rules.MeteorFlightRadius));
            field.Tick(TimeSpan.FromSeconds(0.1), new Dictionary<MoveKey, (ShipUnit, ShipPosition)> { [key] = (ship, new ShipPosition(10, 50)) });
            return ship.Hull;
        }

        Assert.True(HullAfterHit(config, 20) < HullAfterHit(config, 5));
    }

    [Fact]
    public void Доли_сторон_спавна_летящих_метеоритов_близки_к_равным()
    {
        // Random.Next(4) должен давать все четыре стороны без перекоса — проверяем доли, а не факт наличия.
        const int mapWidth = 1000;
        const int mapHeight = 800;
        var field = new MeteorField(new MovementConfig
        {
            MeteorSeed = 7,
            MapWidth = 1000,
            MapHeight = 800,
            MeteorSpawnIntervalSeconds = 1,
        });
        var sides = new[] { 0, 0, 0, 0 };
        var directionBins = new bool[360];
        var empty = new Dictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)>();
        for (var i = 0; i < 200; i++)
        {
            field.Tick(TimeSpan.FromSeconds(1), empty);
            foreach (var meteor in field.FlyingMeteors)
            {
                var outward = new ShipPosition(mapWidth / 2.0, mapHeight / 2.0) - meteor.Position;
                var side = Math.Abs(outward.X) > Math.Abs(outward.Y) ? (outward.X < 0 ? 0 : 1) : (outward.Y < 0 ? 2 : 3);
                sides[side]++;
                var degrees = (int)Math.Floor((Math.Atan2(meteor.Velocity.Y, meteor.Velocity.X) * 180 / Math.PI + 360) % 360);
                directionBins[degrees] = true;
                Assert.True(outward.Length() > 0);
            }
        }

        var total = sides.Sum();
        Assert.True(total >= 200, $"ожидалось >= 200 метеоритов, получено {total}");
        foreach (var count in sides)
            Assert.InRange(count / (double)total, 0.15, 0.35);
        Assert.True(directionBins.Count(value => value) > 120, "направления должны покрывать круг, а не только несколько секторов");
    }

    [Fact]
    public void Равные_границы_диапазона_дают_постоянные_скорость_и_радиус()
    {
        var field = new MeteorField(new MovementConfig
        {
            MeteorSeed = 3,
            MapWidth = 500,
            MapHeight = 500,
            MeteorSpawnIntervalSeconds = 1,
            MeteorMinSpeed = 111,
            MeteorMaxSpeed = 111,
            MeteorMinFlightRadius = 13,
            MeteorMaxFlightRadius = 13,
        });
        var empty = new Dictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)>();
        for (var i = 0; i < 20; i++) field.Tick(TimeSpan.FromSeconds(1), empty);

        Assert.NotEmpty(field.FlyingMeteors);
        Assert.All(field.FlyingMeteors, m => Assert.Equal(13, m.Radius, 6));
        foreach (var meteor in field.FlyingMeteors)
        {
            var speed = Math.Sqrt(meteor.Velocity.X * meteor.Velocity.X + meteor.Velocity.Y * meteor.Velocity.Y);
            Assert.Equal(111, speed, 6);
        }
    }

    [Fact]
    public void Урон_фактического_спавна_растёт_с_радиусом_и_всегда_положителен()
    {
        // Урон берём из состояния (то, что реально рассчитал Spawn), а не пересчитываем формулу в тесте.
        var field = new MeteorField(new MovementConfig
        {
            MeteorSeed = 11,
            MapWidth = 800,
            MapHeight = 800,
            MeteorSpawnIntervalSeconds = 1,
            MeteorMinFlightRadius = 5,
            MeteorMaxFlightRadius = 40,
            MeteorDamage = 10,
        });
        var empty = new Dictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)>();
        var seen = new Dictionary<long, FlyingMeteor>();
        for (var i = 0; i < 60; i++)
        {
            field.Tick(TimeSpan.FromSeconds(1), empty);
            foreach (var meteor in field.FlyingMeteors) seen.TryAdd(meteor.Id, meteor);
        }

        var meteors = seen.Values.ToArray();
        Assert.True(meteors.Length >= 10);
        Assert.All(meteors, m => Assert.True(m.Damage > 0, $"урон {m.Damage} не положителен"));

        var smallest = meteors.MinBy(m => m.Radius)!;
        var largest = meteors.MaxBy(m => m.Radius)!;
        Assert.True(largest.Damage > smallest.Damage,
            $"крупный ({largest.Radius}) урон {largest.Damage} не больше мелкого ({smallest.Radius}) {smallest.Damage}");
    }

    [Fact]
    public void Метеоритное_поле_ограничивает_малый_интервал_и_спавн_за_тик()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteorField(new MovementConfig { MeteorSpawnIntervalSeconds = 1e-20 }));

        var field = new MeteorField(new MovementConfig
        {
            MeteorSpawnIntervalSeconds = MovementConfig.MinimumMeteorSpawnIntervalSeconds,
        });
        field.Tick(TimeSpan.FromSeconds(1000), new Dictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)>());

        Assert.Equal(MovementConfig.MaximumMeteorSpawnsPerTick, field.FlyingMeteors.Count);
    }

    [Fact]
    public void Статичные_метеориты_не_накрывают_корабли_со_спредом()
    {
        var session = NewSession(movement: new MovementConfig { MeteorStaticCount = 100 });
        foreach (var player in new[] { P1, P2, P3, P4 }) session.SetFleet(player, Ships(player.Value, "medium", 3));
        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);

        var state = session.GetState();
        foreach (var meteor in state.StaticMeteors!)
        foreach (var ship in state.Ships)
            Assert.True(meteor.Position.DistanceTo(ship.Position) > meteor.Radius,
                $"Метеорит в {meteor.Position} накрывает корабль {ship.Ship} в {ship.Position}");
    }

    [Fact]
    public void Движение_останавливается_на_границе_статичного_метеорита()
    {
        var obstacle = new StaticMeteor(new ShipPosition(50, 0), 10, StaticMeteorType.Rocky);
        var movement = new FleetMovementService(new MovementConfig { BaseSpeedUnitsPerSecond = 100, FuelRegenPerSecond = 0 }, [obstacle]);
        var key = new MoveKey(P1, new ShipId("meteor-block"));
        movement.RegisterShip(key, "medium", ShipPosition.Zero);
        movement.SetPath(key, [new Waypoint(new ShipPosition(100, 0))]);
        movement.Tick(TimeSpan.FromSeconds(2));
        Assert.InRange(movement.PositionOf(key).X, 29.999, 30.001);
        Assert.False(movement.IsMoving(key));
    }

    [Fact]
    public void Пролетающий_метеорит_наносит_урон_один_раз_и_удаляется_за_краем()
    {
        var config = new MovementConfig { MapWidth = 100, MapHeight = 100, MeteorStaticCount = 0, MeteorSpeed = 20, MeteorMinSpeed = 20, MeteorMaxSpeed = 20, MeteorSpawnIntervalSeconds = 1, MeteorFlightRadius = 1, MeteorMinFlightRadius = 1, MeteorMaxFlightRadius = 1 };
        var field = new MeteorField(config);
        var ship = Ship("meteor-damage", "medium");
        var key = new MoveKey(P1, ship.Id);
        field.AddFlying(new FlyingMeteor(1, new ShipPosition(10, 50), 3, new ShipPosition(20, 0), 7));
        var ships = new Dictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)> { [key] = (ship, new ShipPosition(20, 50)) };
        field.Tick(TimeSpan.FromSeconds(1), ships);
        Assert.Equal(ship.MaxHull - 7, ship.Hull);
        field.Tick(TimeSpan.FromSeconds(1), ships);
        Assert.Equal(ship.MaxHull - 7, ship.Hull);
        for (var i = 0; i < 100; i++) field.Tick(TimeSpan.FromSeconds(1), new Dictionary<MoveKey, (ShipUnit, ShipPosition)>());
        Assert.DoesNotContain(field.FlyingMeteors, meteor => meteor.Id == 1);
    }

    [Fact]
    public void Метеориты_отображаются_в_состоянии_сессии()
    {
        var session = NewSession(movement: new MovementConfig { MeteorStaticCount = 2, MeteorSpawnIntervalSeconds = 1, MeteorSpeed = 1 });
        Assert.Equal(2, session.GetState().StaticMeteors!.Count);
        foreach (var player in new[] { P1, P2, P3, P4 }) session.SetFleet(player, Ships(player.Value, "medium", 1));
        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);
        session.Tick(TimeSpan.FromSeconds(1));
        Assert.NotEmpty(session.GetState().FlyingMeteors!);
    }

    [Fact]
    public void Подменённая_реализация_движения_получает_препятствия_в_контракте()
    {
        var movement = new ObstacleRecordingMovement();
        var session = NewSession(new HostRuleSet(), new MovementConfig { MeteorStaticCount = 10 }, movement);
        foreach (var player in new[] { P1, P2, P3, P4 }) session.SetFleet(player, Ships(player.Value, "medium", 1));
        session.ConfirmFleet(P1);
        session.ConfirmFleet(P2);
        session.ConfirmFleet(P3);
        session.ConfirmFleet(P4);
        session.Tick(TimeSpan.FromSeconds(1));
        Assert.NotNull(movement.Obstacles);
        Assert.NotEmpty(movement.Obstacles);
    }

    [Fact]
    public void Реализация_движения_без_поддержки_препятствий_не_двигает_молча()
    {
        // Default-реализация Tick(span, obstacles) бросает исключение: иначе внешняя
        // реализация незаметно водила бы корабли сквозь статичные метеориты.
        var movement = new LegacyMovement();
        var session = NewSession(new HostRuleSet(), new MovementConfig { MeteorStaticCount = 10 }, movement);
        foreach (var player in new[] { P1, P2, P3, P4 }) session.SetFleet(player, Ships(player.Value, "medium", 1));
        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);

        var error = Assert.Throws<NotSupportedException>(() => session.Tick(TimeSpan.FromSeconds(1)));
        Assert.Contains("препятствия", error.Message);
    }

    // ---- Карта и движение (кадр 4a): через карты/движение домена, числа — из MovementConfig ----

    [Fact]
    public void Форсаж_при_частичном_остатке_топлива_снижает_скорость_до_конца_тика()
    {
        var config = new MovementConfig { FuelCapacity = 5, AfterburnerFuelPerSecond = 10, FuelRegenPerSecond = 0 };
        var movement = new FleetMovementService(config);
        var key = new MoveKey(P1, new ShipId("partial-fuel"));
        movement.RegisterShip(key, "heavy", ShipPosition.Zero);
        movement.SetPath(key, [new Waypoint(new ShipPosition(1000, 0), Afterburner: true)]);

        movement.Tick(TimeSpan.FromSeconds(1));

        var baseSpeed = config.BaseSpeedUnitsPerSecond * config.ClassSpeedMultipliers["heavy"];
        var boostSpeed = baseSpeed * config.AfterburnerSpeedMultiplier;
        var expected = boostSpeed * 0.5 + baseSpeed * 0.5;
        Assert.Equal(expected, movement.PositionOf(key).X, 6);
        Assert.Equal(0, movement.FuelOf(key));
    }

    [Fact]
    public void Дефолтная_карта_определяет_зоны_баз_по_точкам_и_радиусу_из_конфига()
    {
        var map = new BattleMap(Cfg);
        var points = Cfg.BasePoints;

        Assert.Equal(points[BaseId.HomeA], map.CenterOf(BaseId.HomeA));
        Assert.Equal(points[BaseId.Central], map.CenterOf(BaseId.Central));
        Assert.Equal(points[BaseId.HomeB], map.CenterOf(BaseId.HomeB));

        Assert.Equal(points[BaseId.HomeA], map.CenterOf(BaseId.HomeA)); // дом A на своей точке
        Assert.Equal(BaseId.HomeA, map.TryZoneOf(points[BaseId.HomeA]));
        Assert.Equal(BaseId.Central, map.TryZoneOf(points[BaseId.Central]));
        Assert.Equal(BaseId.HomeB, map.TryZoneOf(points[BaseId.HomeB]));

        // граница зоны: на радиусе — в зоне, за радиусом — вне (радиус из конфига)
        var a = points[BaseId.HomeA];
        Assert.Equal(BaseId.HomeA, map.TryZoneOf(a + new ShipPosition(Cfg.BaseZoneRadius, 0)));
        Assert.Null(map.TryZoneOf(a + new ShipPosition(Cfg.BaseZoneRadius + 1, 0)));
        Assert.Null(map.TryZoneOf(new ShipPosition(200, 1000))); // пустой угол карты
    }

    [Fact]
    public void Скаут_доезжает_до_точки_за_расчётное_время_и_дальше_стоит()
    {
        var movement = new FleetMovementService(Cfg);
        var start = Cfg.BasePoints[BaseId.HomeA];
        var target = Cfg.BasePoints[BaseId.Central]; // 600 юнитов по оси X на дефолт-карте
        var key = new MoveKey(P1, new ShipId("s1"));
        movement.RegisterShip(key, "scout", start);
        movement.SetPath(key, [new Waypoint(target)]);

        var speed = Cfg.BaseSpeedUnitsPerSecond * Cfg.ClassSpeedMultipliers["scout"]; // 180 ед/с
        var seconds = start.DistanceTo(target) / speed;                               // ≈ 3,33 с

        // чуть раньше срока — ещё в пути, позиция движется строго по скорости
        movement.Tick(TimeSpan.FromSeconds(seconds - 0.01));
        Assert.True(movement.IsMoving(key));
        Assert.True((movement.PositionOf(key).X - start.X) < target.X - start.X);

        movement.Tick(TimeSpan.FromSeconds(0.1)); // докатывание до точки
        Assert.Equal(target, movement.PositionOf(key));
        Assert.False(movement.IsMoving(key));

        // «докинул до точки — стоит»: тики стоят на месте
        movement.Tick(TimeSpan.FromSeconds(1));
        movement.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(target, movement.PositionOf(key));
    }

    [Fact]
    public void Скорость_пути_складывается_из_класса_а_неизвестный_класс_идёт_как_медиум()
    {
        var movement = new FleetMovementService(Cfg);
        var scout = new MoveKey(P1, new ShipId("sc"));
        var heavy = new MoveKey(P2, new ShipId("hv"));
        var unknown = new MoveKey(P3, new ShipId("un"));
        movement.RegisterShip(scout, "scout", new ShipPosition(0, 0));
        movement.RegisterShip(heavy, "heavy", new ShipPosition(0, 0));
        movement.RegisterShip(unknown, "linac", new ShipPosition(0, 0)); // класс вне словаря
        movement.SetPath(scout, [new Waypoint(new ShipPosition(Cfg.MapWidth, 0))]);
        movement.SetPath(heavy, [new Waypoint(new ShipPosition(Cfg.MapWidth, 0))]);
        movement.SetPath(unknown, [new Waypoint(new ShipPosition(Cfg.MapWidth, 0))]);

        movement.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(Cfg.BaseSpeedUnitsPerSecond * Cfg.ClassSpeedMultipliers["scout"], movement.PositionOf(scout).X);
        Assert.Equal(Cfg.BaseSpeedUnitsPerSecond * Cfg.ClassSpeedMultipliers["heavy"], movement.PositionOf(heavy).X);
        Assert.Equal(Cfg.BaseSpeedUnitsPerSecond * Cfg.UnknownClassSpeedMultiplier, movement.PositionOf(unknown).X);
    }

    [Fact]
    public void Форсаж_удваивает_скорость_и_списывает_десять_топлива_в_секунду()
    {
        var movement = new FleetMovementService(Cfg);
        var key = new MoveKey(P1, new ShipId("s1"));
        movement.RegisterShip(key, "scout", new ShipPosition(0, 0));
        movement.SetPath(key, [new Waypoint(new ShipPosition(Cfg.MapWidth, 0), Afterburner: true)]);

        var boostSpeed = Cfg.BaseSpeedUnitsPerSecond * Cfg.ClassSpeedMultipliers["scout"]
                         * Cfg.AfterburnerSpeedMultiplier; // 360

        movement.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(boostSpeed, movement.PositionOf(key).X);
        Assert.Equal(Cfg.FuelCapacity - Cfg.AfterburnerFuelPerSecond, movement.FuelOf(key)); // 100 − 10
    }

    [Fact]
    public void Регенерация_идёт_в_обычном_ходу_а_в_форсаже_нет_и_не_переливает_бак()
    {
        var movement = new FleetMovementService(Cfg);
        var key = new MoveKey(P1, new ShipId("s1"));
        movement.RegisterShip(key, "scout", new ShipPosition(0, 0));
        movement.SetPath(key, [new Waypoint(new ShipPosition(Cfg.MapWidth, 0), Afterburner: true)]);

        movement.Tick(TimeSpan.FromSeconds(1)); // форсаж: топливо сожжено, без регена
        Assert.Equal(Cfg.FuelCapacity - Cfg.AfterburnerFuelPerSecond, movement.FuelOf(key));

        movement.SetPath(key, []); // стоим (обычный ход)
        movement.Tick(TimeSpan.FromSeconds(1));
        movement.Tick(TimeSpan.FromSeconds(1));
        movement.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(Cfg.FuelCapacity - Cfg.AfterburnerFuelPerSecond + 3 * Cfg.FuelRegenPerSecond, movement.FuelOf(key));

        // бак не переливается выше ёмкости: свежий корабль с маленьким баком стоит и регенится
        var tiny = new MovementConfig { FuelCapacity = 10, FuelRegenPerSecond = 3 };
        var service = new FleetMovementService(tiny);
        var key2 = new MoveKey(P2, new ShipId("s2"));
        service.RegisterShip(key2, "scout", new ShipPosition(0, 0));
        service.Tick(TimeSpan.FromSeconds(1));
        service.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(tiny.FuelCapacity, service.FuelOf(key2));
    }

    [Fact]
    public void Топливо_кончилось_скорость_падает_к_базовой_до_конца_участка()
    {
        var movement = new FleetMovementService(Cfg);
        var key = new MoveKey(P1, new ShipId("s1"));
        // тяжёлый: форсаж 140 ед/с, бак 100 при расходе 10/с → 10 с форсажа = 1400 юнитов
        movement.RegisterShip(key, "heavy", new ShipPosition(0, 0));
        movement.SetPath(key, [new Waypoint(new ShipPosition(1620, 0), Afterburner: true)]);

        var boostSpeed = Cfg.BaseSpeedUnitsPerSecond * Cfg.ClassSpeedMultipliers["heavy"]
                         * Cfg.AfterburnerSpeedMultiplier;               // 140
        var dryTicks = Cfg.FuelCapacity / Cfg.AfterburnerFuelPerSecond;  // 10 тиков по 1 с
        for (var i = 0; i < dryTicks; i++) movement.Tick(TimeSpan.FromSeconds(1));

        Assert.Equal(boostSpeed * dryTicks, movement.PositionOf(key).X); // 1400 — всё ещё на форсаже
        Assert.Equal(0, movement.FuelOf(key));
        Assert.True(movement.IsMoving(key));

        // дальше участка: обычная скорость (база × класс), топливо начало регенерироваться;
        // на этом же участке форсаж не включается снова
        movement.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(boostSpeed * dryTicks + Cfg.BaseSpeedUnitsPerSecond * Cfg.ClassSpeedMultipliers["heavy"],
            movement.PositionOf(key).X);
        Assert.Equal(Cfg.FuelRegenPerSecond, movement.FuelOf(key));

        // доезжает до точки в итоге и стоит
        while (movement.IsMoving(key)) movement.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(new ShipPosition(1620, 0), movement.PositionOf(key));
        Assert.False(movement.IsMoving(key));
    }

    // ---- Полный игровой ход 2v2 (кадры 1 + 3 + 4 + 5): через IGameSession ----

    private static GameSessionService NewSession(HostRuleSet? rules = null, MovementConfig? movement = null, IFleetMovementService? movementService = null)
    {
        var rooms = new RoomService();
        var created = rooms.CreateRoom(P1);
        rooms.Join(created.Room.Id, P2);
        rooms.Join(created.Room.Id, P3);
        rooms.Join(created.Room.Id, P4);
        return GameSessionService.StartFromRoom(rooms, created.Room.Id, rules ?? HostRuleSet.Default(), movement: movement, movementService: movementService);
    }

    private static ShipUnit[] Ships(string prefix, string @class, int count) =>
        Enumerable.Range(0, count).Select(i => Ship($"{prefix}{i}", @class)).ToArray();

    private static ShipUnit Ship(string id, string @class)
    {
        var profile = TestBalance.Balance.ShipClasses.TryGetValue(@class, out var known)
            ? known
            : TestBalance.Balance.UnknownClassProfile;
        return new ShipUnit(new ShipId(id), @class, profile.Hull, profile.Shield);
    }

    private sealed class ObstacleRecordingMovement : IFleetMovementService
    {
        private readonly FleetMovementService _inner = new();
        public IReadOnlyList<StaticMeteor>? Obstacles { get; private set; }
        public void RegisterShip(MoveKey key, string shipClass, ShipPosition at) => _inner.RegisterShip(key, shipClass, at);
        public void SetPath(MoveKey key, IReadOnlyList<Waypoint> path) => _inner.SetPath(key, path);
        public void Tick(TimeSpan span) => _inner.Tick(span);
        public void Tick(TimeSpan span, IReadOnlyList<StaticMeteor>? obstacles)
        {
            Obstacles = obstacles;
            _inner.Tick(span, obstacles);
        }
        public ShipPosition PositionOf(MoveKey key) => _inner.PositionOf(key);
        public double FuelOf(MoveKey key) => _inner.FuelOf(key);
        public void AddFuel(MoveKey key, double amount) => _inner.AddFuel(key, amount);
        public bool IsMoving(MoveKey key) => _inner.IsMoving(key);
    }

    /// <summary>Внешняя реализация, которая знает только старый Tick(span) — проверка безопасного поведения.</summary>
    private sealed class LegacyMovement : IFleetMovementService
    {
        private readonly FleetMovementService _inner = new();
        public void RegisterShip(MoveKey key, string shipClass, ShipPosition at) => _inner.RegisterShip(key, shipClass, at);
        public void SetPath(MoveKey key, IReadOnlyList<Waypoint> path) => _inner.SetPath(key, path);
        public void Tick(TimeSpan span) => _inner.Tick(span);
        public ShipPosition PositionOf(MoveKey key) => _inner.PositionOf(key);
        public double FuelOf(MoveKey key) => _inner.FuelOf(key);
        public void AddFuel(MoveKey key, double amount) => _inner.AddFuel(key, amount);
        public bool IsMoving(MoveKey key) => _inner.IsMoving(key);
    }

    private static void TickSeconds(GameSessionService session, int ticks, double seconds = 1)
    {
        for (var i = 0; i < ticks; i++) session.Tick(TimeSpan.FromSeconds(seconds));
    }

    private static void TickUntil(GameSessionService session, Func<bool> done, int maxTicks = 40)
    {
        for (var i = 0; i < maxTicks && !done(); i++) session.Tick(TimeSpan.FromSeconds(1));
        Assert.True(done(), $"условие не выполнилось за {maxTicks} тиков по 1 с");
    }

    private static SessionShipState ShipState(GameSessionState state, PlayerId player) =>
        state.Ships.First(s => s.Player == player);

    private static SessionBaseState BaseState(GameSessionState state, BaseId baseId) =>
        state.Bases.Single(b => b.Base == baseId);

    private static ShipId S(string id) => new(id);

    [Fact]
    public void Повторяющийся_участник_комнаты_не_принимается_в_сессию()
    {
        var rooms = new RoomService();
        var room = rooms.CreateRoom(P1).Room.Id;
        rooms.Join(room, P2);
        rooms.Join(room, P3);
        rooms.Join(room, P4);
        var participants = new PlayerId[] { P1, P2, P3, P1 };

        Assert.Throws<InvalidOperationException>(() => new GameSessionService(
            room, participants, HostRuleSet.Default()));
    }

    [Fact]
    public void Полный_ход_от_комнаты_до_MatchStarted_спавнит_восемь_кораблей_у_домашних_баз()
    {
        var session = NewSession();

        // закуп и подтверждение: пара лэйна стартует на втором подтверждении
        session.SetFleet(P1, Ships("a", "scout", 2));
        Assert.Null(session.ConfirmFleet(P1));
        session.SetFleet(P3, Ships("b", "scout", 2));
        Assert.NotNull(session.ConfirmFleet(P3)); // первый MatchStarted и спавн лэйна 1

        session.SetFleet(P2, Ships("a2", "scout", 2));
        Assert.Null(session.ConfirmFleet(P2));
        session.SetFleet(P4, Ships("b2", "scout", 2));
        Assert.NotNull(session.ConfirmFleet(P4)); // второй MatchStarted и спавн лэйна 2

        var state = session.GetState();
        Assert.Equal(8, state.Ships.Count);
        foreach (var ship in state.Ships)
        {
            var homeSide = ship.Team == TeamA ? Cfg.BasePoints[BaseId.HomeA] : Cfg.BasePoints[BaseId.HomeB];
            Assert.True(ship.Position.DistanceTo(homeSide) <= Cfg.BaseZoneRadius,
                "корабли спавнятся в зоне своей домашней базы");
        }

        // лобби-фаза прошла честно: оба матча собраны и в BothReady
        Assert.Equal(ReadyState.BothReady, session.Lobby.TryGetMatch(P1)!.State);
        Assert.Equal(ReadyState.BothReady, session.Lobby.TryGetMatch(P4)!.State);
    }

    [Fact]
    public void Коллекции_команд_нельзя_привести_к_изменяемому_внутреннему_списку()
    {
        var session = NewSession();

        Assert.IsNotType<List<PlayerId>>(session.TeamAPlayers);
        Assert.IsNotType<List<PlayerId>>(session.TeamBPlayers);
        Assert.Equal(new[] { P1, P2 }, session.TeamAPlayers);
        Assert.Equal(new[] { P3, P4 }, session.TeamBPlayers);
    }

    [Fact]
    public void Тик_при_одной_стартовавшей_паре_проходит_а_после_второй_тикают_обе()
    {
        var session = NewSession();

        session.SetFleet(P1, Ships("a", "scout", 1));
        session.ConfirmFleet(P1);
        session.SetFleet(P3, Ships("b", "scout", 1));
        Assert.NotNull(session.ConfirmFleet(P3));

        session.Tick(TimeSpan.FromSeconds(1));

        session.SetFleet(P2, Ships("a2", "scout", 1));
        session.ConfirmFleet(P2);
        session.SetFleet(P4, Ships("b2", "scout", 1));
        Assert.NotNull(session.ConfirmFleet(P4));

        session.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(4, session.GetState().Ships.Count);
    }

    [Fact]
    public void Сессия_делит_четырёх_участников_пополам_по_порядку_и_сводит_лэйны_крест_накрест()
    {
        var session = NewSession();

        Assert.Equal(new[] { P1, P2 }, session.TeamAPlayers);
        Assert.Equal(new[] { P3, P4 }, session.TeamBPlayers);

        var lane1 = session.Lobby.TryGetMatch(P1)!; // спаривание крест-накрест: A(0)↔B(0), A(1)↔B(1)
        var lane2 = session.Lobby.TryGetMatch(P2)!;
        Assert.Equal(P3, lane1.B);
        Assert.Equal(P4, lane2.B);
    }

    [Fact]
    public void До_подтверждения_флотов_сессия_не_спавнит_корабли_и_тики_делают_ничего()
    {
        var session = NewSession();
        session.SetFleet(P1, Ships("a", "scout", 1));
        Assert.Null(session.ConfirmFleet(P1)); // второй игрок лэйна не подтвердил

        TickSeconds(session, 5);
        for (var i = 0; i < 3; i++) session.Tick(TimeSpan.FromSeconds(1));

        var state = session.GetState();
        Assert.Empty(state.Ships);
        Assert.False(state.BattleStarted);
        Assert.Equal(SessionOutcome.None, session.Outcome);
        Assert.False(session.IsOver);
    }

    [Fact]
    public void Тик_сессии_применяет_урон_к_состоянию_боя()
    {
        var session = NewSession();
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetFleet(player, [Ship($"{player.Value}-s", "scout")]);
        }

        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetPath(
                player, new ShipId($"{player.Value}-s"),
                [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
        }

        var initialHull = ShipState(session.GetState(), P1).Hull;
        TickUntil(session, () => ShipState(session.GetState(), P1).Hull < initialHull, 40);

        Assert.True(ShipState(session.GetState(), P1).Hull < initialHull);
    }

    [Fact]
    public void Скаут_сессии_доезжает_до_центра_за_расчётное_время_и_захватывает_базу()
    {
        var session = NewSession();
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetFleet(player, [Ship($"{player.Value}-s", "scout")]);
        }

        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);
        TickSeconds(session, 2);

        session.SetPath(P1, S("p1-s"), [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
        TickUntil(session, () => ShipState(session.GetState(), P1).Position == Cfg.BasePoints[BaseId.Central]);

        // противник у себя дома (тоже доезжает и стоит) — боя на таком раздорожье нет (WeaponRange)
        var central = BaseState(session.GetState(), BaseId.Central);
        Assert.Null(central.Owner);

        // захват виден в моменте: кто копит и сколько накопил; владение переходит к A
        Team? capturingSeen = TeamB; // заведомо не совпадёт с «копирующим»
        TickUntil(session, () =>
        {
            var baseState = BaseState(session.GetState(), BaseId.Central);
            if (baseState.Owner == TeamA) return true;
            capturingSeen = baseState.Capturing;
            if (baseState.Capturing == TeamA)
            {
                Assert.True(baseState.CaptureProgressSeconds > 0, "прогресс захвата растёт с присутствием");
            }

            return false;
        }, 40);
        Assert.Equal(TeamA, capturingSeen); // захват вёлся командой A
        var captured = BaseState(session.GetState(), BaseId.Central);
        Assert.Null(captured.Capturing); // база наша — никто больше не копит

        // враг никуда не доехал: стоял в своей зоне всё время
        Assert.True(ShipState(session.GetState(), P3).Position.DistanceTo(Cfg.BasePoints[BaseId.HomeB])
                    <= Cfg.BaseZoneRadius);
    }

    [Fact]
    public void Поочерёдный_захват_всех_баз_даёт_победу_по_таймеру_удержания()
    {
        var rules = new HostRuleSet(holdAllBasesMinutes: 2, victoryScoreThreshold: 2000); // дефолты сценария
        var session = NewSession(rules);
        foreach (var player in new[] { P1, P2 })
        {
            session.SetFleet(player, Ships(player.Value, "scout", 2));
        }

        foreach (var player in new[] { P3, P4 })
        {
            session.SetFleet(player, Ships(player.Value, "scout", 1));
        }

        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);
        TickSeconds(session, 2);

        // сторона B уходит из своей зоны и стоит за пределами дальности боя
        foreach (var player in new[] { P3, P4 })
        {
            session.SetPath(player, S($"{player.Value}0"), [new Waypoint(new ShipPosition(1600, 1400))]);
        }

        // сторона A идёт захватывать центр: сначала туда — это первый поочерёдный шаг
        foreach (var player in new[] { P1, P2 })
        {
            foreach (var ship in session.GetState().Ships.Where(s => s.Player == player))
            {
                session.SetPath(player, ship.Ship, [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
            }
        }

        TickUntil(session, () => BaseState(session.GetState(), BaseId.Central).Owner == TeamA);

        // поочерёдный захват: за центром — чужой дом
        foreach (var player in new[] { P1, P2 })
        {
            foreach (var ship in session.GetState().Ships.Where(s => s.Player == player))
            {
                session.SetPath(player, ship.Ship, [new Waypoint(Cfg.BasePoints[BaseId.HomeB])]);
            }
        }

        TickUntil(session, () => BaseState(session.GetState(), BaseId.HomeB).Owner == TeamA, 60);

        TickUntil(session, () => session.IsOver, 220);
        Assert.Equal(SessionOutcome.TeamAWon, session.Outcome);
        Assert.Equal(TeamA, session.Winner);

        var state = session.GetState();
        Assert.True(state.HoldAllSecondsTeamA >= rules.HoldAllBasesMinutes * 60,
            "победа по таймеру владения всеми тремя базами");
        Assert.True(state.ScoreTeamA < rules.VictoryScoreThreshold, "победа не по очкам: порог не набран");

        // сторона B жива — исход решён базами, а не уничтожением
        Assert.True(state.Ships.Where(s => s.Player == P3 || s.Player == P4).All(s => s.Alive));
    }

    [Fact]
    public void Взаимное_уничтожение_последних_кораблей_даёт_ничью_без_рейтинга()
    {
        var session = NewSession();
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetFleet(player, [Ship($"{player.Value}-s", "scout")]);
            session.ConfirmFleet(player);
        }

        // пути заказываем после спавна: корабли известны сессии после MatchStarted лэйна
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetPath(player, S($"{player.Value}-s"), [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
        }

        TickUntil(session, () => session.IsOver, 30);
        Assert.Equal(SessionOutcome.Draw, session.Outcome);
        Assert.Null(session.Winner);

        var state = session.GetState();
        Assert.True(state.Ships.All(s => !s.Alive), "взаимные залпы уничтожили все корабли обеих сторон");

        // при ничьей плоская схема рейтинга не пишет побед/поражений
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            var rating = session.Ratings.GetOrCreate(player);
            Assert.Equal(0, rating.Points);
            Assert.Equal(0, rating.Wins);
            Assert.Equal(0, rating.Losses);
        }
    }

    [Fact]
    public void Зеркальный_размен_по_победе_на_лейн_даёт_ничью_и_рейтинг_0_0()
    {
        var session = NewSession();
        // зеркальные силы: по слабому против сильного в каждом лэйне
        session.SetFleet(P1, [Ship("p1-s", "scout")]); // лейн 1: A-скаут против B-тяжёлого
        session.SetFleet(P2, [Ship("p2-h", "heavy")]); // лейн 2: A-тяжёлый против B-скаута
        session.SetFleet(P3, [Ship("p3-h", "heavy")]);
        session.SetFleet(P4, [Ship("p4-s", "scout")]);
        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            var isScout = player == P1 || player == P4;
            var target = isScout ? "s" : "h"; // каждому — его корабль
            session.SetPath(player, S($"{player.Value}-{target}"), [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
        }

        TickUntil(session, () => session.IsOver, 30);

        // каждая сторона потратила по одному лэйну («одинаковое уничтожение»), живые остались у обеих
        Assert.Equal(SessionOutcome.Draw, session.Outcome);
        Assert.Null(session.Winner);
        var state = session.GetState();
        Assert.True(state.Ships.Count(s => s.Alive) == 2, "после размена жив один корабль с каждой стороны");
        Assert.True(state.Ships.Count(s => (s.Player == P1 || s.Player == P4) && !s.Alive) == 2, "погибли оба скаута");

        // ничья: рейтинг не пишется — у всех нули (дефолт «0/0»)
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            var rating = session.Ratings.GetOrCreate(player);
            Assert.True(rating.Points == 0 && rating.Wins == 0 && rating.Losses == 0, $"у {player.Value} 0/0");
        }
    }

    [Fact]
    public void После_ничьей_сессия_замерзает_и_рейтинг_не_дописывается()
    {
        var session = NewSession();
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetFleet(player, [Ship($"{player.Value}-s", "scout")]);
            session.ConfirmFleet(player);
        }

        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetPath(player, S($"{player.Value}-s"), [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
        }

        TickUntil(session, () => session.IsOver, 30);
        Assert.Equal(SessionOutcome.Draw, session.Outcome);
        var before = SessionSnapshot(session);

        TickSeconds(session, 10);

        // мутирующие команды после исхода запрещены
        Assert.Throws<InvalidOperationException>(() => session.SetPath(P1, S("p1-s"), []));
        Assert.Throws<InvalidOperationException>(() => session.SetFleet(P2, [Ship("x", "scout")]));
        Assert.Throws<InvalidOperationException>(() => session.ConfirmFleet(P2));

        var after = SessionSnapshot(session);
        Assert.Equal(SessionOutcome.Draw, after.Outcome); // исход не меняется
        Assert.Equal(before.Outcome, after.Outcome);
        Assert.Equal<IEnumerable<(ShipId, ShipPosition, double, bool)>>(before.Ships, after.Ships);
        Assert.Equal<IEnumerable<(BaseId, Team?, Team?, double)>>(before.Bases, after.Bases);
        Assert.Equal(before.ScoreA, after.ScoreA);
        Assert.Equal(before.ScoreB, after.ScoreB);
        Assert.Equal(before.HoldA, after.HoldA);
        Assert.Equal(before.HoldB, after.HoldB);

        // ничья не записывает победы/поражения, в том числе после дополнительных тиков
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            var rating = session.Ratings.GetOrCreate(player);
            Assert.Equal(0, rating.Points);
            Assert.Equal(0, rating.Wins);
            Assert.Equal(0, rating.Losses);
        }
    }

    private static (List<(ShipId, ShipPosition, double, bool)> Ships, List<(BaseId, Team?, Team?, double)> Bases,
        double ScoreA, double ScoreB, double HoldA, double HoldB, SessionOutcome Outcome) SessionSnapshot(
        GameSessionService session)
    {
        var state = session.GetState();
        return (
            state.Ships.Select(s => (s.Ship, s.Position, s.Fuel, s.Alive)).ToList(),
            state.Bases.Select(b => (b.Base, b.Owner, b.Capturing, b.CaptureProgressSeconds)).ToList(),
            state.ScoreTeamA, state.ScoreTeamB, state.HoldAllSecondsTeamA, state.HoldAllSecondsTeamB, state.Outcome);
    }

    [Fact]
    public void GetState_отражает_позиции_топливо_владение_базами_очки_и_hold()
    {
        var session = NewSession();
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            session.SetFleet(player, [Ship($"{player.Value}-s", "scout")]);
        }

        foreach (var player in new[] { P1, P2, P3, P4 }) session.ConfirmFleet(player);
        TickSeconds(session, 2);

        session.SetPath(P1, S("p1-s"), [new Waypoint(Cfg.BasePoints[BaseId.Central])]);
        TickSeconds(session, 5); // скаут в пути к центру (без форсажа)

        var state = session.GetState();
        var scout = ShipState(state, P1);
        Assert.True(scout.Position.X > Cfg.BasePoints[BaseId.HomeA].X, "корабль поехал к центру");
        Assert.True(scout.Fuel > 0, "топливо видно клиенту в [0..ёмкость]");
        Assert.Equal(Cfg.FuelCapacity, scout.Fuel); // без форсажа расхода нет
        Assert.True(scout.Alive);

        var homeA = BaseState(state, BaseId.HomeA);
        Assert.Equal(TeamA, homeA.Owner);
        Assert.Null(homeA.Capturing);
        var homeB = BaseState(state, BaseId.HomeB);
        Assert.Equal(TeamB, homeB.Owner);
        var central = BaseState(state, BaseId.Central);
        Assert.Null(central.Owner);

        Assert.True(state.ScoreTeamA > 0, "очки за свой дом тикают");
        Assert.True(state.ScoreTeamB > 0);
        Assert.Equal(0, state.HoldAllSecondsTeamA); // всех трёх баз нет — таймер не идёт
        Assert.False(session.IsOver);
        Assert.Equal(SessionOutcome.None, state.Outcome);
    }

    [Fact]
    public void Перебор_капы_закупа_отклоняется_до_мутаций()
    {
        var session = NewSession();
        var cap = TestBalance.Balance.PurchaseCapPoints;
        var over = new List<ShipUnit>();
        var cost = 0;
        foreach (var (classs, klass) in TestBalance.Balance.ShipClasses.OrderBy(kv => kv.Value.Cost))
        {
            while (cost + klass.Cost <= cap)
            {
                over.Add(Ship($"{classs}{cost}", classs));
                cost += klass.Cost;
            }
        }

        var cheapest = TestBalance.Balance.ShipClasses.Values.Min(p => p.Cost);
        over.Add(Ship("overflow", "light")); // ровно на один самый дешёвый сверх капы

        Assert.True(cost + cheapest > cap, "состав собран с перебором капы");
        Assert.Throws<InvalidOperationException>(() => session.SetFleet(P1, over));
        Assert.Throws<InvalidOperationException>(() => session.ConfirmFleet(P1)); // состава нет — подтверждать нечего
    }
}

