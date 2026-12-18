namespace Rts.Domain.Tests;

// ---- P11: спад урона от дистанции как необязательная политика полного хода ----
// Дефолт сессий — конфиг null: урон без спада, старое поведение цело.

public class DamageFalloffTests
{
    private static readonly PlayerId PA = new("pa");
    private static readonly PlayerId PB = new("pb");
    private static readonly Team TeamA = new(0);
    private static readonly Team TeamB = new(1);

    private static ShipUnit Ship(string id) => CanonicalShip(id, "light");

    /// <summary>Политика с картой позиций стрелок/цель (контракты P11 проверяются по дистанциям).</summary>
    private static DamageFalloffPolicy Policy(double from, double to) =>
        new(key => key.Owner == PA ? new ShipPosition(from, 0) : new ShipPosition(to, 0), 300);

    private static double Multiplier(double distance) =>
        Policy(0, distance).ShotMultiplierOf(PA, Ship("a"), PB, Ship("b"));

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    public void Некорректный_FarFloor_отклоняется(double farFloor)
    {
        var config = new DamageFalloffConfig { FarFloor = farFloor };
        Assert.Throws<ArgumentOutOfRangeException>(() => new DamageFalloffPolicy(_ => ShipPosition.Zero, 300, config));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(300)]
    [InlineData(double.NaN)]
    public void Некорректный_CloseRange_отклоняется(double closeRange)
    {
        var config = new DamageFalloffConfig { CloseRange = closeRange };
        Assert.Throws<ArgumentOutOfRangeException>(() => new DamageFalloffPolicy(_ => ShipPosition.Zero, 300, config));
    }

    [Fact]
    public void Вблизи_CloseRange_урон_полный()
    {
        Assert.Equal(1.0, Multiplier(100));
        Assert.Equal(1.0, Multiplier(150)); // граница близкой дистанции включительно
    }

    [Fact]
    public void Середина_спада_линейна()
    {
        // середина между 150 (урон 100%) и 300 (минимум 0.4): 0.4 + 0.6 × (300−225)/(300−150) = 0.7
        Assert.Equal(0.7, Multiplier(225), precision: 9);
    }

    [Fact]
    public void На_WeaponRange_минимум_x04_и_дальше_не_падает()
    {
        Assert.Equal(0.4, Multiplier(300), precision: 9); // граница дальности: минимум
        Assert.Equal(0.4, Multiplier(350), precision: 9); // дальше триггера боя тик и не запускается
    }

    [Fact]
    public void Спад_в_тике_боя_щит_гасит_не_больше_нанесённого()
    {
        var positions = new Dictionary<MoveKey, ShipPosition>
        {
            [new MoveKey(PA, new ShipId("a"))] = new(0, 0),
            [new MoveKey(PB, new ShipId("b"))] = new(300, 0), // на границе дальности: множитель 0.4
        };
        var combat = new CombatService(TestBalance.Balance);
        combat.SetShotModifier(new DamageFalloffPolicy(key => positions[key], 300));
        var battle = combat.Start(new MatchId("m"),
            new Fleet(PA, TeamA, [Ship("a")]),
            new Fleet(PB, TeamB, [Ship("b")]));

        var tick = combat.Tick(battle);

        // урон 10 × 0.4 = 4: щит гасит только 4 (а не регламентные 6), корпус цел;
        // обратный огонь симметричен (дистанция та же)
        Assert.Equal(16, tick.Battle.TeamB.Ships[0].Shield);
        Assert.Equal(50, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(16, tick.Battle.TeamA.Ships[0].Shield);
        Assert.Equal(50, tick.Battle.TeamA.Ships[0].Hull);
        Assert.Equal(0, tick.HullDamageToTeamA); // в корпус ушло 4−4 = 0
        Assert.Equal(0, tick.HullDamageToTeamB);
    }

    [Fact]
    public void По_дистанционному_спаду_ближняя_цель_получает_больше_урона()
    {
        var positions = new Dictionary<MoveKey, ShipPosition>
        {
            [new MoveKey(PA, new ShipId("a"))] = new(0, 0),
            [new MoveKey(PB, new ShipId("near"))] = new(100, 0),
            [new MoveKey(PB, new ShipId("far"))] = new(800, 0),
        };
        var movement = new FleetMovementService(new MovementConfig());
        foreach (var (key, position) in positions)
            movement.RegisterShip(key, "medium", position);
        var combat = new CombatService(TestBalance.Balance);
        combat.SetPositionProvider(movement.PositionOf);
        combat.SetWeaponRange(1000);
        combat.SetShotModifier(new DamageFalloffPolicy(movement.PositionOf, 1000,
            new DamageFalloffConfig { CloseRange = 50, FarFloor = 0.1 }));
        var battle = combat.Start(new MatchId("falloff-near-far"),
            new Fleet(PA, TeamA, [Ship("a")]),
            new Fleet(PB, TeamB, [Ship("near"), Ship("far")]));

        var result = combat.Tick(battle);

        Assert.True(result.Battle.TeamB.Ships[0].Hull < 50); // выбранная ближайшая цель получила урон
        Assert.Equal(50, result.Battle.TeamB.Ships[1].Hull); // дальняя цель не выбрана
    }

    // ---- Сессия: спад через тик боёв; def null — прежнее поведение ----

    private static (RoomService Rooms, RoomId Room) BuildRoom()
    {
        var rooms = new RoomService();
        var created = rooms.CreateRoom(new PlayerId("p1"));
        rooms.Join(created.Room.Id, new PlayerId("p2"));
        rooms.Join(created.Room.Id, new PlayerId("p3"));
        rooms.Join(created.Room.Id, new PlayerId("p4"));
        return (rooms, created.Room.Id);
    }

    private static GameSessionService NewSession(DamageFalloffConfig? falloff)
    {
        var (rooms, room) = BuildRoom();
        return GameSessionService.StartFromRoom(rooms, room, HostRuleSet.Default(), damageFalloff: falloff);
    }

    private static int HullOf(GameSessionService session, PlayerId player) =>
        session.GetState().Ships.First(s => s.Player == player).Hull;

    /// <summary>Light P1 едет к light P3, останавливается на дистанции 270 (спад 0.52) и оба стоят под огнём.</summary>
    private static int RunParkedVolley(GameSessionService session)
    {
        session.SetFleet(new PlayerId("p1"), [Ship("a")]);
        session.SetFleet(new PlayerId("p2"), [Ship("a2")]);
        session.SetFleet(new PlayerId("p3"), [Ship("b")]);
        session.SetFleet(new PlayerId("p4"), [Ship("b2")]);
        foreach (var player in new[] { "p1", "p2", "p3", "p4" })
        {
            session.ConfirmFleet(new PlayerId(player));
        }

        // спавн p1: (370,1000); едет к (1300,1000): дистанция до p3 (1570,1000) → 270, спад ×0.52
        session.SetPath(new PlayerId("p1"), new ShipId("a"), [new Waypoint(new ShipPosition(1300, 1000))]);
        TickSeconds(session, 11); // боевые тики с t7 (сошлись на 270) — 5 тиков огня у всех на месте
        return HullOf(session, new PlayerId("p3"));
    }

    [Fact]
    public void Сессия_со_спадом_на_дальней_урон_меньше()
    {
        var faded = RunParkedVolley(NewSession(new DamageFalloffConfig()));
        var plain = RunParkedVolley(NewSession(null)); // def null: прежний урон без спада

        // 5 боевых тиков на дистанции 270: спад ×0.52 → урон 5 в тик (щит гасит 5) против 10 у дефолта;
        // корпус P3: 50 − 5 = 45 со спадом и 50 − (8+10) = 20 без
        Assert.Equal(20, plain);
        Assert.Equal(45, faded);
    }

    // ---- Волна 3.1: настройкой боя владеет точка сборки, а не сессия ----

    private static ShipUnit Ship(string id, string shipClass) => CanonicalShip(id, shipClass);

    private static ShipUnit CanonicalShip(string id, string shipClass)
    {
        var profile = TestBalance.Balance.ShipClasses.TryGetValue(shipClass, out var known)
            ? known
            : TestBalance.Balance.UnknownClassProfile;
        return new ShipUnit(new ShipId(id), shipClass, profile.Hull, profile.Shield);
    }

    /// <summary>Модификатор урона выстрела с фиксированным коэффициентом (эмуляция внешней политики).</summary>
    private sealed class FixedMultiplier : IShotDamageModifier
    {
        private readonly double _factor;

        public FixedMultiplier(double factor) => _factor = factor;

        public double ShotMultiplierOf(PlayerId attacker, ShipUnit attackerShip, PlayerId target, ShipUnit targetShip) => _factor;
    }

    /// <summary>Бой с уже установленным внешним модификатором ×0.5 — так его настраивал бы внешний слой.</summary>
    private sealed class HalfDamageCombat : ICombatService, ICombatShotTuning
    {
        private readonly CombatService _inner;
        private readonly IShotDamageModifier _own = new FixedMultiplier(0.5);

        public HalfDamageCombat(BalanceConfig config)
        {
            _inner = new CombatService(config);
            _inner.SetShotModifier(_own);
        }

        public void SetShotModifier(IShotDamageModifier? modifier) => _inner.SetShotModifier(modifier);

        /// <summary>Модификатор точки сборки ложится ПОВЕРХ собственного ×0.5, а не затирает его.</summary>
        public void ApplyOwnAnd(IShotDamageModifier? modifier) =>
            _inner.SetShotModifier(modifier is null ? _own : new AggregateShotModifier([_own, modifier]));

        public Battle Start(MatchId match, Fleet teamA, Fleet teamB) => _inner.Start(match, teamA, teamB);

        public BattleTickResult Tick(Battle battle) => _inner.Tick(battle);
    }

    /// <summary>Точка сборки с внешним модификатором; остальные сервисы — дефолтные.</summary>
    private sealed class DecoratedCombatFactory : IDomainFactory
    {
        public ICombatService CreateCombat(BalanceConfig config) => TestDomain.Factory.CreateCombat(config);

        public ICombatService CreateCombat(BalanceConfig config, IShotDamageModifier? shotModifier)
        {
            var combat = new HalfDamageCombat(config);
            combat.ApplyOwnAnd(shotModifier);
            return combat;
        }

        public IMatchmakingService CreateLobby(BalanceConfig config) => TestDomain.Factory.CreateLobby(config);

        public IFleetRegistry CreateFleetRegistry() => TestDomain.Factory.CreateFleetRegistry();

        public IFleetRegistry CreateFleetRegistry(BalanceConfig config) => TestDomain.Factory.CreateFleetRegistry(config);

        public IRatingRepository CreateRating(BalanceConfig config) => TestDomain.Factory.CreateRating(config);

        public IMatchOrchestrator CreateOrchestrator(IMatchmakingService lobby, IFleetRegistry fleets, ICombatService combat) =>
            TestDomain.Factory.CreateOrchestrator(lobby, fleets, combat);
    }

    /// <summary>Точка сборки, не умеющая применять модификатор: обязана падать на сборке, а не терять опцию молча.</summary>
    private sealed class NoTuningFactory : IDomainFactory
    {
        public ICombatService CreateCombat(BalanceConfig config) => TestDomain.Factory.CreateCombat(config);

        public ICombatService CreateCombat(BalanceConfig config, IShotDamageModifier? shotModifier) =>
            throw new NotSupportedException("сервис боя не поддерживает настройку выстрела");

        public IMatchmakingService CreateLobby(BalanceConfig config) => TestDomain.Factory.CreateLobby(config);

        public IFleetRegistry CreateFleetRegistry() => TestDomain.Factory.CreateFleetRegistry();

        public IFleetRegistry CreateFleetRegistry(BalanceConfig config) => TestDomain.Factory.CreateFleetRegistry(config);

        public IRatingRepository CreateRating(BalanceConfig config) => TestDomain.Factory.CreateRating(config);

        public IMatchOrchestrator CreateOrchestrator(IMatchmakingService lobby, IFleetRegistry fleets, ICombatService combat) =>
            TestDomain.Factory.CreateOrchestrator(lobby, fleets, combat);
    }

    private static GameSessionService NewSessionWith(
        IDomainFactory factory,
        DamageFalloffConfig? falloff = null,
        IClassRolesPolicy? classRoles = null)
    {
        var (rooms, room) = BuildRoom();
        return GameSessionService.StartFromRoom(rooms, room, HostRuleSet.Default(),
            factory: factory, classRoles: classRoles, damageFalloff: falloff);
    }

    [Fact]
    public void Внешний_модификатор_декоратора_не_затирается_при_пустом_наборе_встроенных_эффектов()
    {
        // встроенных эффектов нет (ни спада, ни спец-ролей) → сессия передаёт в точку сборки null,
        // и раньше это обнуляло внешний модификатор через SetShotModifier(null): корпус 20 вместо 45
        var decorated = RunParkedVolley(NewSessionWith(new DecoratedCombatFactory()));
        var plain = RunParkedVolley(NewSession(null));

        Assert.Equal(20, plain); // базовая линия: без модификаторов
        Assert.Equal(45, decorated); // внешний ×0.5 цел: 5 в тик, щит гасит 5, пятый тик уходит в корпус
    }

    [Fact]
    public void Сборка_сессии_падает_если_точка_сборки_не_умеет_применять_модификатор()
    {
        var (rooms, room) = BuildRoom();

        // раньше спад молча игнорировался (тихая потеря настроенной опции), теперь — fail-fast на сборке
        var error = Assert.Throws<NotSupportedException>(() =>
            GameSessionService.StartFromRoom(rooms, room, HostRuleSet.Default(),
                factory: new NoTuningFactory(), damageFalloff: new DamageFalloffConfig()));

        Assert.Contains("настройку выстрела", error.Message);
    }

    [Fact]
    public void Спад_и_уклонение_scout_вместе_перемножаются()
    {
        var session = NewSessionWith(TestDomain.Factory, new DamageFalloffConfig(), new ClassRolesService());
        session.SetFleet(new PlayerId("p1"), [Ship("a")]);
        session.SetFleet(new PlayerId("p2"), [Ship("a2")]);
        session.SetFleet(new PlayerId("p3"), [Ship("b", "scout")]);
        session.SetFleet(new PlayerId("p4"), [Ship("b2", "scout")]);
        foreach (var player in new[] { "p1", "p2", "p3", "p4" })
        {
            session.ConfirmFleet(new PlayerId(player));
        }

        // спавн p1: (370,1000); едет к (1300,1000): дистанция до p3 (1570,1000) → 270, спад ×0.52
        session.SetPath(new PlayerId("p1"), new ShipId("a"), [new Waypoint(new ShipPosition(1300, 1000))]);
        TickSeconds(session, 11);

        // множители перемножаются: спад ×0.52 × уклонение scout ×0.7 = 0.364 → 10 × 0.364 = 3.64 → 4 в тик;
        // Щит scout погасил часть начального залпа; дальнейший урон не пробил оставшийся щит.
        var target = session.GetState().Ships.First(s => s.Player == new PlayerId("p3"));
        Assert.Equal(20, target.Hull);
    }

    private static void TickSeconds(GameSessionService session, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            session.Tick(TimeSpan.FromSeconds(1));
        }
    }
}
