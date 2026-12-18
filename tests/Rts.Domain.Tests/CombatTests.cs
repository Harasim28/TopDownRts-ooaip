namespace Rts.Domain.Tests;

public class CombatTests
{
    private static ShipUnit Ship(string id, int hull, int shield) =>
        new(new ShipId(id), "linac", hull, shield);

    private static ShipUnit CanonicalShip(string id) =>
        new(new ShipId(id), "linac", TestBalance.Balance.UnknownClassProfile.Hull,
            TestBalance.Balance.UnknownClassProfile.Shield);

    private static Fleet Fleet(string player, Team team, params ShipUnit[] ships) =>
        new(new PlayerId(player), team, ships);

    [Fact]
    public void Реестр_флотов_запоминает_и_подтверждает()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry();
        var matchId = new MatchId("m1");
        var ships = new ShipUnit[] { CanonicalShip("s1") };

        fleets.SetFleet(matchId, new PlayerId("a"), ships);
        Assert.False(fleets.IsConfirmed(matchId, new PlayerId("a")));
        Assert.NotNull(fleets.TryGetFleet(matchId, new PlayerId("a")));

        fleets.ConfirmFleet(matchId, new PlayerId("a"));
        Assert.True(fleets.IsConfirmed(matchId, new PlayerId("a")));
    }

    [Fact]
    public void Начало_боя_оба_флота_живы()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var a = Fleet("a", new Team(0), Ship("s1", 100, 0));
        var b = Fleet("b", new Team(1), Ship("s2", 100, 10));
        var battle = combat.Start(new MatchId("m1"), a, b);

        Assert.False(battle.IsOver);
        Assert.False(battle.TeamA.IsWiped);
        Assert.False(battle.TeamB.IsWiped);
    }

    [Fact]
    public void Пустой_флот_и_дубликаты_ShipId_отклоняются_без_изменения_реестра()
    {
        var registry = TestDomain.Factory.CreateFleetRegistry();
        var match = new MatchId("m1");
        var player = new PlayerId("a");
        var ship = CanonicalShip("s1");
        registry.SetFleet(match, player, [ship]);
        registry.ConfirmFleet(match, player);

        Assert.Throws<ArgumentException>(() => registry.SetFleet(match, player, []));
        Assert.Throws<ArgumentException>(() => registry.SetFleet(match, player, [CanonicalShip("dup"), CanonicalShip("dup")]));
        Assert.True(registry.IsConfirmed(match, player));
        Assert.Equal("s1", Assert.Single(registry.TryGetFleet(match, player)!.Ships).Id.Value);
    }

    [Fact]
    public void Тик_щит_гасит_часть_урона()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var a = Fleet("a", new Team(0), Ship("s1", 5, 0));
        var b = Fleet("b", new Team(1), Ship("s2", 100, 10));
        var battle = combat.Start(new MatchId("m1"), a, b);

        var tick = combat.Tick(battle);

        // урон 10; щит гасит первые 6 → щит 10-6=4; остаток урона 4 в корпус → hull 96
        Assert.Equal(96, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(4, tick.Battle.TeamB.Ships[0].Shield);
        Assert.Equal(4, tick.HullDamageToTeamB); // урон в корпус (после щита)
        // обратный огонь: у команды A щит 0, но до нуля оставалось только 5 Hull
        Assert.Equal(0, tick.Battle.TeamA.Ships[0].Hull);
        Assert.Equal(5, tick.HullDamageToTeamA);
    }

    [Fact]
    public void Оба_залпа_попадают_в_последние_корабли_даже_при_взаимном_уничтожении()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var battle = combat.Start(new MatchId("m1"),
            Fleet("a", new Team(0), Ship("s1", 5, 0)),
            Fleet("b", new Team(1), Ship("s2", 5, 0)));

        var tick = combat.Tick(battle);

        Assert.True(tick.Battle.TeamA.IsWiped);
        Assert.True(tick.Battle.TeamB.IsWiped);
        Assert.Equal(5, tick.HullDamageToTeamA);
        Assert.Equal(5, tick.HullDamageToTeamB);
    }

    [Fact]
    public void Урон_по_корпусу_ограничен_остатком_Hull()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var battle = combat.Start(new MatchId("m1"),
            Fleet("a", new Team(0), Ship("s1", 100, 0), Ship("s2", 100, 0)),
            Fleet("b", new Team(1), Ship("s3", 5, 0)));

        var tick = combat.Tick(battle);

        Assert.Equal(0, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(5, tick.HullDamageToTeamB);
    }

    [Fact]
    public void Тик_пустой_щит_нет_ущерба()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var a = Fleet("a", new Team(0), Ship("s1", 100, 0));
        var b = Fleet("b", new Team(1), Ship("s2", 100, 0));
        var battle = combat.Start(new MatchId("m1"), a, b);

        var tick = combat.Tick(battle);

        // щит 0 → весь урон в корпус: у обоих hull 100-10=90
        Assert.Equal(90, tick.Battle.TeamA.Ships[0].Hull);
        Assert.Equal(90, tick.Battle.TeamB.Ships[0].Hull);
    }

    [Fact]
    public void Гибель_корабля_разгром_и_конец_боя()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var a = Fleet("a", new Team(0), Ship("s1", 100, 30));
        var b = Fleet("b", new Team(1), Ship("s2", 10, 0));
        var battle = combat.Start(new MatchId("m1"), a, b);

        for (var i = 0; i < 10 && !battle.IsOver; i++)
        {
            battle = combat.Tick(battle).Battle;
        }

        Assert.True(battle.IsOver);
        Assert.True(battle.TeamB.IsWiped);
        Assert.False(battle.TeamA.IsWiped); // победа команды A
    }

    [Fact]
    public void Симметричные_армии_не_теряют_первые_корабли_синхронно()
    {
        var positions = new Dictionary<MoveKey, ShipPosition>();
        var left = Fleet("left", new Team(0), Ship("a1", 15, 0), Ship("a2", 15, 0));
        var right = Fleet("right", new Team(1), Ship("b1", 5, 0), Ship("b2", 40, 0));
        positions[new MoveKey(left.Owner, left.Ships[0].Id)] = new ShipPosition(0, 0);
        positions[new MoveKey(left.Owner, left.Ships[1].Id)] = new ShipPosition(500, 500);
        positions[new MoveKey(right.Owner, right.Ships[0].Id)] = new ShipPosition(10, 0);
        positions[new MoveKey(right.Owner, right.Ships[1].Id)] = new ShipPosition(520, 500);
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        ((ICombatPositionTuning)combat).SetPositionProvider(key => positions[key]);
        ((ICombatPositionTuning)combat).SetWeaponRange(1000);
        ((ICombatShotTuning)combat).SetShotModifier(new DamageFalloffPolicy(key => positions[key], 1000, new DamageFalloffConfig { CloseRange = 5, FarFloor = 0.1 }));
        var battle = combat.Start(new MatchId("asymmetric-casualties"), left, right);

        var firstTick = combat.Tick(battle);
        Assert.Contains(firstTick.Battle.TeamA.Ships, ship => ship.Hull != 0);
        Assert.Contains(firstTick.Battle.TeamB.Ships, ship => ship.Hull != 0);
        var hullsA = firstTick.Battle.TeamA.Ships.Select(ship => ship.Hull).ToArray();
        var hullsB = firstTick.Battle.TeamB.Ships.Select(ship => ship.Hull).ToArray();
        Assert.NotEqual(string.Join(',', hullsA), string.Join(',', hullsB));
        var destroyedA = firstTick.Battle.TeamA.Ships.Count(ship => ship.Destroyed);
        var destroyedB = firstTick.Battle.TeamB.Ships.Count(ship => ship.Destroyed);
        Assert.NotEqual(destroyedA, destroyedB);
    }

    [Fact]
    public void Два_корабля_урон_распределяется_по_живым()
    {
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        var a = Fleet("a", new Team(0), Ship("s1", 100, 0));
        var b = Fleet("b", new Team(1), Ship("s2", 100, 0), Ship("s3", 100, 0));
        var battle = combat.Start(new MatchId("m1"), a, b);

        var tick = combat.Tick(battle);

        Assert.Equal(90, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(100, tick.Battle.TeamB.Ships[1].Hull);
    }

    [Fact]
    public void Ближайшая_цель_получает_урон_даже_если_она_вторая_в_списке()
    {
        var movement = new FleetMovementService(new MovementConfig());
        var a = Fleet("a", new Team(0), Ship("attacker", 1000, 0));
        var far = Ship("far", 1000, 0);
        var near = Ship("near", 1000, 0);
        var b = Fleet("b", new Team(1), far, near);
        movement.RegisterShip(new MoveKey(a.Owner, a.Ships[0].Id), "medium", new ShipPosition(0, 0));
        movement.RegisterShip(new MoveKey(b.Owner, far.Id), "medium", new ShipPosition(100, 0));
        movement.RegisterShip(new MoveKey(b.Owner, near.Id), "medium", new ShipPosition(10, 0));
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        ((ICombatPositionTuning)combat).SetPositionProvider(movement.PositionOf);

        var tick = combat.Tick(combat.Start(new MatchId("m1"), a, b));

        Assert.Equal(1000, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(990, tick.Battle.TeamB.Ships[1].Hull);
    }

    [Fact]
    public void Равная_дистанция_выбирает_минимальный_ShipId_детерминированно()
    {
        var movement = new FleetMovementService(new MovementConfig());
        var attacker = Ship("attacker", 100, 0);
        var z = Ship("z", 100, 0);
        var a = Ship("a", 100, 0);
        var attackerOwner = new PlayerId("left");
        var defenderOwner = new PlayerId("right");
        movement.RegisterShip(new MoveKey(attackerOwner, attacker.Id), "medium", new ShipPosition(0, 0));
        movement.RegisterShip(new MoveKey(defenderOwner, z.Id), "medium", new ShipPosition(10, 0));
        movement.RegisterShip(new MoveKey(defenderOwner, a.Id), "medium", new ShipPosition(-10, 0));
        var combat = TestDomain.Factory.CreateCombat(TestBalance.Balance);
        ((ICombatPositionTuning)combat).SetPositionProvider(movement.PositionOf);

        var tick = combat.Tick(combat.Start(new MatchId("m1"), Fleet("left", new Team(0), attacker), Fleet("right", new Team(1), z, a)));

        Assert.Equal(100, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(90, tick.Battle.TeamB.Ships[1].Hull);
    }
}