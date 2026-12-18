namespace Rts.Domain.Tests;

/// <summary>
/// Сценарии 3b: классы кораблей и капа закупа.
/// Спец-роли (поддержка/снабжение/разведка) в бою НЕ внедрены (не подтверждены владельцем) —
/// класс пока задаёт ТОЛЬКО профиль закупа: стоимость, корпус, щит.
/// </summary>
public class ShipTests
{
    private static BalanceConfig Balance => TestBalance.Balance;

    /// <summary>Корабль известного класса: корпус и щит берутся из профиля класса (числа — из конфига).</summary>
    private static ShipUnit Ship(string id, string @class)
    {
        var profile = Balance.ShipClasses[@class];
        return new ShipUnit(new ShipId(id), @class, profile.Hull, profile.Shield);
    }

    /// <summary>Корабль НЕизвестного класса: корпус/щит по дефолтному профилю, класс — как в старых тестах.</summary>
    private static ShipUnit Linac(string id) =>
        new(new ShipId(id), "linac", Balance.UnknownClassProfile.Hull, Balance.UnknownClassProfile.Shield);

    private static ShipUnit[] Repeat(string @class, int count) =>
        Enumerable.Range(0, count).Select(i => Ship($"{@class}{i}", @class)).ToArray();

    private static ShipUnit[] RepeatUnknown(int count) =>
        Enumerable.Range(0, count).Select(i => Linac($"linac{i}")).ToArray();

    private static ShipUnit[] Compose(params ShipUnit[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void Избыточный_урон_не_опускает_корпус_ниже_нуля()
    {
        var combat = new CombatService(TestBalance.Balance);
        var battle = combat.Start(new MatchId("m1"),
            new Fleet(new PlayerId("a"), new Team(0), [new ShipUnit(new ShipId("a1"), "light", 10, 0)]),
            new Fleet(new PlayerId("b"), new Team(1), [new ShipUnit(new ShipId("b1"), "light", 10, 0)]));

        var tick = combat.Tick(battle);

        Assert.Equal(0, tick.Battle.TeamB.Ships[0].Hull);
        Assert.Equal(0, tick.Battle.TeamA.Ships[0].Hull);
    }

    [Fact]
    public void Профили_шести_классов_дают_числа_закупа()
    {
        Assert.Equal(6, Balance.ShipClasses.Count);

        Assert.Equal(20, Balance.ShipClasses["light"].Cost);
        Assert.Equal(50, Balance.ShipClasses["light"].Hull);
        Assert.Equal(20, Balance.ShipClasses["light"].Shield);

        Assert.Equal(30, Balance.ShipClasses["medium"].Cost);
        Assert.Equal(80, Balance.ShipClasses["medium"].Hull);
        Assert.Equal(40, Balance.ShipClasses["medium"].Shield);

        Assert.Equal(12, Balance.ShipClasses["heavy"].Cost);
        Assert.Equal(150, Balance.ShipClasses["heavy"].Hull);
        Assert.Equal(80, Balance.ShipClasses["heavy"].Shield);

        Assert.Equal(10, Balance.ShipClasses["support"].Cost);
        Assert.Equal(70, Balance.ShipClasses["support"].Hull);
        Assert.Equal(50, Balance.ShipClasses["support"].Shield);

        Assert.Equal(10, Balance.ShipClasses["scout"].Cost);
        Assert.Equal(30, Balance.ShipClasses["scout"].Hull);
        Assert.Equal(10, Balance.ShipClasses["scout"].Shield);

        Assert.Equal(9, Balance.ShipClasses["supply"].Cost);
        Assert.Equal(60, Balance.ShipClasses["supply"].Hull);
        Assert.Equal(30, Balance.ShipClasses["supply"].Shield);
    }

    [Fact]
    public void Пустой_флот_не_принимается()
    {
        var registry = TestDomain.Factory.CreateFleetRegistry(Balance);
        Assert.Throws<ArgumentException>(() => registry.SetFleet(new MatchId("empty"), new PlayerId("a"), Array.Empty<ShipUnit>()));
    }

    [Fact]
    public void Флот_не_может_превысить_лимит_кораблей_одного_класса_или_общий()
    {
        var registry = TestDomain.Factory.CreateFleetRegistry(Balance);
        var match = new MatchId("limits");
        var player = new PlayerId("a");
        Assert.Throws<InvalidOperationException>(() => registry.SetFleet(match, player,
            Compose(Repeat("support", 2), Repeat("light", 7))));
        Assert.Throws<InvalidOperationException>(() => registry.SetFleet(match, player,
            Compose(Repeat("support", 2), Repeat("light", 6), Repeat("scout", 5))));
    }

    [Fact]
    public void Цена_закупки_используется_доменом_а_не_только_UI()
    {
        var config = Balance with
        {
            PurchaseCapPoints = 40,
            ShipClasses = Balance.ShipClasses.ToDictionary(pair => pair.Key,
                pair => pair.Key == "medium" ? pair.Value with { Cost = 40 } : pair.Value, StringComparer.Ordinal),
        };
        var registry = TestDomain.Factory.CreateFleetRegistry(config);
        Assert.Throws<InvalidOperationException>(() => registry.SetFleet(new MatchId("price"), new PlayerId("a"),
            Compose(Repeat("medium", 1), Repeat("light", 2))));
    }

    [Fact]
    public void Состав_из_классов_в_пределах_капы_принимается()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");
        var ships = Compose(Repeat("medium", 1), Repeat("light", 1), Repeat("scout", 1)); // 30+20+10=60 < 100

        fleets.SetFleet(matchId, player, ships);

        var fleet = fleets.TryGetFleet(matchId, player);
        Assert.NotNull(fleet);
        Assert.Equal(3, fleet!.Ships.Count);
        Assert.Equal("medium", fleet.Ships[0].Class);
    }

    [Fact]
    public void Ровно_на_границе_сто_очков_принимается()
    {
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");
        var config = Balance with { PurchaseCapPoints = 100 };
        var fleets = TestDomain.Factory.CreateFleetRegistry(config with
        {
            ShipClasses = config.ShipClasses.ToDictionary(pair => pair.Key,
                pair => pair.Value with { Cost = pair.Key == "medium" ? 20 : pair.Key == "light" ? 20 : pair.Value.Cost }, StringComparer.Ordinal),
        });
        var ships = Compose(Repeat("medium", 3), Repeat("light", 2)); // 3*20+2*20 = ровно 100

        fleets.SetFleet(matchId, player, ships);

        Assert.NotNull(fleets.TryGetFleet(matchId, player));
    }

    [Fact]
    public void Превышение_капы_на_очко_отклоняется()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");
        var ships = Compose(Repeat("medium", 3), Repeat("light", 1)); // 110 > 100

        Assert.Throws<InvalidOperationException>(() => fleets.SetFleet(matchId, player, ships));

        Assert.Null(fleets.TryGetFleet(matchId, player)); // отказ — состав не запоминается
    }

    [Fact]
    public void Капа_независима_у_двух_игроков_одного_матча()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("m1");
        var a = new PlayerId("a");
        var b = new PlayerId("b");
        var full = Compose(Repeat("medium", 1), Repeat("light", 1), Repeat("scout", 1)); // по 60 каждому

        fleets.SetFleet(matchId, a, full);
        fleets.SetFleet(matchId, b, full);
        fleets.ConfirmFleet(matchId, a);

        // попытка b залезть за капу отклоняется и не задевает ни a, ни прежний состав b
        Assert.Throws<InvalidOperationException>(() =>
            fleets.SetFleet(matchId, b, Compose(Repeat("medium", 3), Repeat("light", 1))));

        Assert.True(fleets.IsConfirmed(matchId, a)); // подтверждение a не сброшено чужим отказом
        Assert.Equal(3, fleets.TryGetFleet(matchId, b)!.Ships.Count); // у b остался прежний состав на 60
    }

    [Fact]
    public void Замена_флота_на_более_дорогой_после_подтверждения_сбрасывает_подтверждение()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");

        fleets.SetFleet(matchId, player, Repeat("light", 1)); // 20 очков
        fleets.ConfirmFleet(matchId, player);
        Assert.True(fleets.IsConfirmed(matchId, player));

        fleets.SetFleet(matchId, player, Repeat("heavy", 2)); // класс heavy не дороже закупочной капы

        Assert.False(fleets.IsConfirmed(matchId, player)); // правка состава требует повторного подтверждения
        Assert.Equal("heavy", fleets.TryGetFleet(matchId, player)!.Ships[0].Class);

        fleets.ConfirmFleet(matchId, player);
        Assert.True(fleets.IsConfirmed(matchId, player));
    }

    [Fact]
    public void Неизвестный_класс_linac_закупается_с_дефолтным_профилем()
    {
        Assert.False(Balance.ShipClasses.ContainsKey("linac")); // класса нет в спецификации (старые тесты его используют)

        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");
        var ships = RepeatUnknown(6); // лимит кораблей одного класса

        fleets.SetFleet(matchId, player, ships);

        Assert.NotNull(fleets.TryGetFleet(matchId, player));
        Assert.Equal("linac", fleets.TryGetFleet(matchId, player)!.Ships[0].Class);
    }

    [Fact]
    public void Неизвестный_класс_не_обходит_капу()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");
        var ships = RepeatUnknown(11); // 11 * Cost(10) = 110 > 100

        Assert.Throws<InvalidOperationException>(() => fleets.SetFleet(matchId, player, ships));
    }

    [Fact]
    public void Несоответствие_профилю_отклоняется_без_изменения_флота_и_подтверждения()
    {
        var fleets = TestDomain.Factory.CreateFleetRegistry(Balance);
        var matchId = new MatchId("canonical-profile");
        var player = new PlayerId("a");
        var canonicalScout = Ship("scout", "scout");
        fleets.SetFleet(matchId, player, [canonicalScout]);
        fleets.ConfirmFleet(matchId, player);

        var overpoweredScout = new ShipUnit(new ShipId("overpowered"), "scout",
            canonicalScout.MaxHull + 1, canonicalScout.MaxShield + 1);
        var emptyMatch = new MatchId("invalid-initial-profile");
        Assert.Throws<ArgumentException>(() => fleets.SetFleet(emptyMatch, player, [overpoweredScout]));
        Assert.Null(fleets.TryGetFleet(emptyMatch, player));

        Assert.Throws<ArgumentException>(() => fleets.SetFleet(matchId, player, [overpoweredScout]));
        var retained = Assert.Single(fleets.TryGetFleet(matchId, player)!.Ships);
        Assert.Equal(canonicalScout, retained);
        Assert.True(fleets.IsConfirmed(matchId, player));
    }

    [Fact]
    public void Изменение_исходного_списка_после_SetFleet_не_меняет_флот()
    {
        var config = Balance with { PurchaseCapPoints = 20, LightShipPrice = 5, ShipClasses = Balance.ShipClasses.ToDictionary(pair => pair.Key, pair => pair.Key == "light" ? pair.Value with { Cost = 5 } : pair.Value, StringComparer.Ordinal) };
        var fleets = TestDomain.Factory.CreateFleetRegistry(config);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");
        var ships = new List<ShipUnit> { Ship("light0", "light") };

        fleets.SetFleet(matchId, player, ships);
        fleets.ConfirmFleet(matchId, player);
        ships.Add(Ship("light1", "light"));

        var fleet = fleets.TryGetFleet(matchId, player)!;
        Assert.Single(fleet.Ships);
        Assert.True(fleets.IsConfirmed(matchId, player));
    }

    [Fact]
    public void Капа_берётся_из_конфига_а_не_из_кода()
    {
        var config = Balance with { PurchaseCapPoints = 40, MediumShipPrice = 10, ShipClasses = Balance.ShipClasses.ToDictionary(pair => pair.Key, pair => pair.Key == "medium" ? pair.Value with { Cost = 10 } : pair.Value, StringComparer.Ordinal) }; // компактная капа для сценария
        var fleets = TestDomain.Factory.CreateFleetRegistry(config);
        var matchId = new MatchId("m1");
        var player = new PlayerId("a");

        fleets.SetFleet(matchId, player, Repeat("medium", 4)); // 40 очков
        Assert.NotNull(fleets.TryGetFleet(matchId, player));

        Assert.Throws<InvalidOperationException>(() =>
            fleets.SetFleet(matchId, player, Repeat("medium", 5))); // 50 > 40
    }
}
