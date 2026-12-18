using Rts.Domain;

namespace Rts.App;

internal static class SelfTest
{
    public static void Run()
    {
        var client = new GameClient();
        client.NewMatch();
        var ship = client.State.Ships.First(s => s.Alive && s.Player == client.CurrentPlayer);
        client.SelectShip(ship.Ship);
        client.SetDestination(new ShipPosition(700, 800));
        for (var i = 0; i < 5; i++) client.Tick(TimeSpan.FromSeconds(1));
        var state = client.State;
        var moved = state.Ships.Single(s => s.Player == client.CurrentPlayer && s.Ship == ship.Ship);
        if (moved.Position.DistanceTo(ship.Position) <= 0.01)
            throw new InvalidOperationException("Selftest failed: ship did not move after receiving its route");
        Console.WriteLine($"SELFTEST OK: ticks={client.TickNumber}; selected={client.SelectedShip?.Value}; " +
            $"ship={moved.Ship.Value}; position=({moved.Position.X:0.0},{moved.Position.Y:0.0}); " +
            $"target=(700,800); hull={moved.Hull}; fuel={moved.Fuel:0.0}; " +
            $"bases={state.Bases.Count}; staticMeteors={state.StaticMeteors?.Count ?? 0}; outcome={state.Outcome}");
    }
}
