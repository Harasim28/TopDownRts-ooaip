using Rts.Domain;

namespace Rts.App;

internal static class SelfTest
{
    public static void Run()
    {
        var client = new GameClient();
        client.NewMatch();
        if (!client.LobbyActive || client.State.Ships.Count != 0)
            throw new InvalidOperationException("Selftest failed: new match must open an empty fleet lobby");
        var initialBases = client.State.Bases;
        if (initialBases.Count != 3 || initialBases.Single(b => b.Base == BaseId.HomeA).Owner?.Index != 0 ||
            initialBases.Single(b => b.Base == BaseId.HomeB).Owner?.Index != 1 ||
            initialBases.Single(b => b.Base == BaseId.Central).Owner is not null)
            throw new InvalidOperationException("Selftest failed: initial base ownership state is incorrect");

        client.StartBattle(new Dictionary<string, int> { ["medium"] = 1, ["light"] = 1, ["scout"] = 1 });
        if (client.LobbyActive || client.State.Ships.Count != 12)
            throw new InvalidOperationException("Selftest failed: fleet lobby did not start the 12-ship match");
        var ship = client.State.Ships.First(s => s.Alive && s.Player == client.CurrentPlayer);
        client.SelectShip(ship.Ship);
        client.SetDestination(new ShipPosition(700, 800), afterburner: true);
        for (var i = 0; i < 5; i++) client.Tick(TimeSpan.FromSeconds(1));
        var state = client.State;
        var moved = state.Ships.Single(s => s.Player == client.CurrentPlayer && s.Ship == ship.Ship);
        if (moved.Position.DistanceTo(ship.Position) <= 0.01)
            throw new InvalidOperationException("Selftest failed: ship did not move after receiving its route");
        // Маршрут с форсажем расходует топливо — проверяем расход, а не только перемещение.
        if (moved.Fuel >= ship.Fuel)
            throw new InvalidOperationException("Selftest failed: afterburner route must consume fuel");
        if (state.Bases.Count != 3 || state.Bases.Any(b => b.Base is not (BaseId.HomeA or BaseId.Central or BaseId.HomeB)))
            throw new InvalidOperationException("Selftest failed: base state is not exposed to the client");
        Console.WriteLine($"SELFTEST OK (model only, no rendering): ticks={client.TickNumber}; selected={client.SelectedShip?.Value}; " +
            $"ship={moved.Ship.Value}; position=({moved.Position.X:0.0},{moved.Position.Y:0.0}); " +
            $"target=(700,800); hull={moved.Hull}; fuel={moved.Fuel:0.0}; " +
            $"bases={state.Bases.Count}; lobby={client.LobbyActive}; staticMeteors={state.StaticMeteors?.Count ?? 0}; outcome={state.Outcome}");
    }
}
