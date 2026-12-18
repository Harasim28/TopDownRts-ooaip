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
        if (client.AllPlayers.Count != 4 || client.LobbyTeams.Count != 2 || client.LobbyTeams.Any(team => team.Count != 2))
            throw new InvalidOperationException("Selftest failed: shared lobby must expose two team sections with two players each");
        var defaultComposition = new Dictionary<string, int> { ["medium"] = 1, ["light"] = 1, ["scout"] = 1 };
        var distinctComposition = new Dictionary<string, int> { ["medium"] = 0, ["light"] = 1, ["scout"] = 2 };
        var overBudget = new Dictionary<string, int> { ["medium"] = 3, ["light"] = 1, ["scout"] = 0 };
        var separate = client.AllPlayers.ToDictionary(player => player,
            player => (IReadOnlyDictionary<string, int>)(player == client.AllPlayers[0] ? defaultComposition :
                player == client.AllPlayers[1] ? overBudget : distinctComposition));
        try
        {
            client.StartBattle(separate);
            throw new InvalidOperationException("Selftest failed: over-budget fleet must not start battle");
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("бюджет", StringComparison.OrdinalIgnoreCase)) { }
        if (!client.LobbyActive || client.State.Ships.Count != 0)
            throw new InvalidOperationException("Selftest failed: failed budget validation must leave lobby intact");

        separate[client.AllPlayers[1]] = defaultComposition;
        if (separate[client.AllPlayers[0]]["medium"] == separate[client.AllPlayers[2]]["medium"] &&
            separate[client.AllPlayers[0]]["light"] == separate[client.AllPlayers[2]]["light"] &&
            separate[client.AllPlayers[0]]["scout"] == separate[client.AllPlayers[2]]["scout"])
            throw new InvalidOperationException("Selftest failed: players must retain separate fleet compositions");
        client.StartBattle(separate);
        if (initialBases.Count != 3 || initialBases.Single(b => b.Base == BaseId.HomeA).Owner?.Index != 0 ||
            initialBases.Single(b => b.Base == BaseId.HomeB).Owner?.Index != 1 ||
            initialBases.Single(b => b.Base == BaseId.Central).Owner is not null)
            throw new InvalidOperationException("Selftest failed: initial base ownership state is incorrect");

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
