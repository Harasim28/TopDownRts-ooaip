namespace Rts.Domain.Tests;

/// <summary>
/// Проверка ревизии «Подтверждённый флот»: TryGetFleet выдаёт состав, защищённый от подмены
/// элементов через приведение к массиву/списку — публичный API не должен менять реестр.
/// </summary>
public class FleetRegistryProtectionTests
{
    private static readonly MatchId Match = new("m1");
    private static readonly PlayerId Player = new("a");

    private static FleetRegistry NewConfirmedRegistry()
    {
        var fleets = new FleetRegistry();
        fleets.SetFleet(Match, Player,
        [
            new ShipUnit(new ShipId("s1"), "light", 50, 20),
            new ShipUnit(new ShipId("s2"), "light", 50, 20),
        ]);
        fleets.ConfirmFleet(Match, Player);
        return fleets;
    }

    [Fact]
    public void Fleet_пустой_или_с_дублирующимися_Id_не_сохраняется()
    {
        var registry = new FleetRegistry(TestBalance.Balance);

        Assert.Throws<ArgumentException>(() => registry.SetFleet(Match, Player, []));
        Assert.Throws<ArgumentException>(() => registry.SetFleet(Match, Player, [
            new ShipUnit(new ShipId("same"), "light", 50, 0),
            new ShipUnit(new ShipId("same"), "light", 50, 0)]));
        Assert.Null(registry.TryGetFleet(Match, Player));
    }

    [Fact]
    public void Подтверждённый_флот_не_меняется_подменой_элемента_через_массив()
    {
        var fleets = NewConfirmedRegistry();
        var fleet = fleets.TryGetFleet(Match, Player)!;

        var array = (ShipUnit[])fleet.Ships; // «состав можно привести к массиву»
        array[0] = new ShipUnit(new ShipId("hax"), "heavy", 150, 80); // подмена элемента

        var same = fleets.TryGetFleet(Match, Player)!;
        Assert.Equal("light", same.Ships[0].Class); // реестр не подменён
        Assert.Equal(new ShipId("s1"), same.Ships[0].Id);
        Assert.Equal(2, same.Ships.Count);
    }

    [Fact]
    public void Попытка_правки_полученного_списка_не_влияет_на_последующие_чтения()
    {
        var fleets = NewConfirmedRegistry();

        var first = fleets.TryGetFleet(Match, Player)!;
        ((ShipUnit[])first.Ships)[1] = new ShipUnit(new ShipId("hax"), "heavy", 150, 80);

        var second = fleets.TryGetFleet(Match, Player)!;
        Assert.Equal(new ShipId("s2"), second.Ships[1].Id);
        Assert.Equal("light", second.Ships[1].Class);
    }
}
