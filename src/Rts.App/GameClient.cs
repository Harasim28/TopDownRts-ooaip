using Rts.Config;
using Rts.Domain;

namespace Rts.App;

internal sealed class GameClient
{
    private static readonly PlayerId[] Players =
    [
        new("Команда A-1"), new("Команда A-2"),
        new("Команда B-1"), new("Команда B-2"),
    ];

    private readonly RulesConfig _config;

    public GameClient(RulesConfig? config = null) => _config = config ?? new RulesConfig();
    public MovementConfig Movement => _config.Movement;

    public GameSessionService Session { get; private set; } = null!;
    public PlayerId CurrentPlayer { get; private set; }
    public int CurrentPlayerIndex { get; private set; }
    public long TickNumber { get; private set; }
    public ShipId? SelectedShip { get; private set; }
    public ShipPosition? CursorPosition { get; set; }
    public GameSessionState State => Session.GetState();
    public IReadOnlyList<StaticMeteor> StaticMeteors => State.StaticMeteors ?? Array.Empty<StaticMeteor>();

    public void NewMatch()
    {
        var rooms = new RoomService();
        var created = rooms.CreateRoom(Players[0]);
        foreach (var player in Players.Skip(1)) rooms.Join(created.Room.Id, player);
        rooms.Start(created.Room.Id, Players[0]);
        Session = GameSessionService.StartFromRoom(
            rooms, created.Room.Id, _config.Mode,
            movement: _config.Movement);

        foreach (var player in Players)
        {
            var fleet = new[]
            {
                new ShipUnit(new ShipId("S1"), "medium", 80, 40),
                new ShipUnit(new ShipId("S2"), "light", 50, 20),
                new ShipUnit(new ShipId("S3"), "scout", 30, 10),
            };
            Session.SetFleet(player, fleet);
        }
        foreach (var player in Players)
            Session.ConfirmFleet(player);

        CurrentPlayerIndex = 0;
        CurrentPlayer = Players[CurrentPlayerIndex];
        SelectedShip = null;
        TickNumber = 0;
    }

    public void SwitchPlayer()
    {
        CurrentPlayerIndex = (CurrentPlayerIndex + 1) % Players.Length;
        CurrentPlayer = Players[CurrentPlayerIndex];
        SelectedShip = null;
    }

    public bool IsOver => Session.IsOver;

    public void SelectShip(ShipId ship)
    {
        if (IsOver) return;
        SelectedShip = ship;
    }

    public void SetDestination(ShipPosition point)
    {
        if (IsOver || SelectedShip is not { } ship) return;
        Session.SetPath(CurrentPlayer, ship, [new Waypoint(point)]);
    }

    public void Tick(TimeSpan elapsed)
    {
        if (Session.IsOver) return;
        Session.Tick(elapsed);
        TickNumber++;
        if (Session.IsOver) SelectedShip = null;
    }

    public void Concede()
    {
        Session.Concede(CurrentPlayer);
        if (Session.IsOver) SelectedShip = null;
    }
}
