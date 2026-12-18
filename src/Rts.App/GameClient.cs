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
    private readonly List<string> _events = [];
    private GameSessionState? _previousState;

    public GameClient(RulesConfig? config = null) => _config = config ?? new RulesConfig();
    public MovementConfig Movement => _config.Movement;
    public int TickIntervalMilliseconds => _config.Movement.TickIntervalMilliseconds;
    public BalanceConfig FleetRules => _config.Fleet;
    public int CaptureSeconds => _config.Mode.CaptureSeconds;
    public IReadOnlyList<string> Events => _events.ToArray();
    public bool LobbyActive { get; private set; } = true;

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
            balance: _config.Fleet,
            movement: _config.Movement);
        CurrentPlayerIndex = 0;
        CurrentPlayer = Players[CurrentPlayerIndex];
        SelectedShip = null;
        TickNumber = 0;
        LobbyActive = true;
        _events.Clear();
        _previousState = Session.GetState();
    }

    public IReadOnlyList<PlayerId> AllPlayers => Players;
    public IReadOnlyList<IReadOnlyList<PlayerId>> LobbyTeams => new IReadOnlyList<PlayerId>[] { Session.TeamAPlayers, Session.TeamBPlayers };


    public void StartBattle(IReadOnlyDictionary<string, int> counts)
    {
        var perPlayer = Players.ToDictionary(player => player, _ => counts);
        StartBattle(perPlayer);
    }

    public void StartBattle(IReadOnlyDictionary<PlayerId, IReadOnlyDictionary<string, int>> fleets)
    {
        if (!LobbyActive) return;
        var classes = new[] { "medium", "light", "scout" };
        foreach (var player in Players)
        {
            if (!fleets.TryGetValue(player, out var counts))
                throw new InvalidOperationException($"Не задан состав игрока {player.Value}");
            if (counts.Keys.Any(key => !classes.Contains(key, StringComparer.Ordinal)))
                throw new InvalidOperationException($"Неизвестный класс флота игрока {player.Value}");
            var total = counts.Values.Sum();
            var maxPerClass = _config.Fleet.MaxShipsPerClass;
            var maxPerFleet = _config.Fleet.MaxShipsPerFleet;
            if (classes.Any(c => !counts.TryGetValue(c, out var count) || count < 0 || count > maxPerClass) || total < 1 || total > maxPerFleet)
                throw new InvalidOperationException($"Флот игрока {player.Value}: от 1 до {maxPerClass} кораблей каждого класса, всего не больше {maxPerFleet}");
            var cost = counts.Sum(pair => pair.Value * _config.Fleet.ShipClasses[pair.Key].Cost);
            if (cost > _config.Fleet.PurchaseCapPoints)
                throw new InvalidOperationException($"Флот игрока {player.Value} стоит {cost}, бюджет {_config.Fleet.PurchaseCapPoints}");
        }

        foreach (var player in Players)
        {
            var counts = fleets[player];
            var fleet = new List<ShipUnit>();
            foreach (var shipClass in classes)
            {
                var profile = _config.Fleet.ShipClasses[shipClass];
                for (var i = 1; i <= counts[shipClass]; i++)
                    fleet.Add(new ShipUnit(new ShipId($"{player.Value}-{shipClass}-{i}"), shipClass, profile.Hull, profile.Shield));
            }
            Session.SetFleet(player, fleet);
        }
        foreach (var player in Players) Session.ConfirmFleet(player);
        LobbyActive = false;
        SelectedShip = null;
        ObserveState(Session.GetState());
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
        if (IsOver || LobbyActive) return;
        SelectedShip = ship;
    }

    public void ClearSelection() => SelectedShip = null;

    public void SetDestination(ShipPosition point, bool afterburner = false)
    {
        if (LobbyActive) throw new InvalidOperationException("Сначала выберите флот и нажмите «В бой»");
        if (IsOver || SelectedShip is not { } ship) return;
        var selected = State.Ships.FirstOrDefault(s => s.Player == CurrentPlayer && s.Ship == ship && s.Alive);
        if (selected is null) return;
        if (afterburner && selected.Fuel <= 0)
            throw new InvalidOperationException("Нельзя включить форсаж: топливо закончилось");
        Session.SetPath(CurrentPlayer, ship, [new Waypoint(point, afterburner)]);
    }

    public void Tick(TimeSpan elapsed)
    {
        if (LobbyActive || Session.IsOver) return;
        Session.Tick(elapsed);
        TickNumber++;
        if (Session.IsOver) SelectedShip = null;
        ObserveState(Session.GetState());
    }

    public void Concede()
    {
        if (LobbyActive) throw new InvalidOperationException("Матч ещё не начался");
        Session.Concede(CurrentPlayer);
        if (Session.IsOver) SelectedShip = null;
        ObserveState(Session.GetState());
    }

    private void ObserveState(GameSessionState current)
    {
        if (_previousState is { } previous)
        {
            if (!previous.BattleStarted && current.BattleStarted) AddEvent("Бой начался");
            if (!previous.IsOver && current.IsOver)
            {
                var result = current.Outcome switch
                {
                    SessionOutcome.TeamAWon => "победа команды A",
                    SessionOutcome.TeamBWon => "победа команды B",
                    SessionOutcome.Draw => "ничья",
                    _ => current.Outcome.ToString(),
                };
                AddEvent($"Бой завершён: {result}");
            }

            foreach (var ship in current.Ships)
            {
                var old = previous.Ships.FirstOrDefault(s => s.Player == ship.Player && s.Ship == ship.Ship);
                if (old is null) continue;
                if (old.Alive && !ship.Alive)
                    AddEvent($"Уничтожен корабль {ship.Ship.Value} ({ship.Player.Value})");
                else if (ship.Hull < old.Hull && IsNearMeteor(old.Position, ship.Position, previous.FlyingMeteors, current.FlyingMeteors))
                    // Точный источник урона домен не сообщает: близость к метеориту — только догадка,
                    // поэтому запись не утверждает попадание и не приписывает количеству урона причину.
                    AddEvent($"{ship.Player.Value}, {ship.Ship.Value}: корпус −{old.Hull - ship.Hull} (рядом метеорит?)");
                else if (ship.Hull < old.Hull)
                    AddEvent($"{ship.Player.Value}, {ship.Ship.Value}: корпус −{old.Hull - ship.Hull}");
            }
            foreach (var old in previous.Ships.Where(s => s.Alive && current.Ships.All(n => n.Player != s.Player || n.Ship != s.Ship)))
                AddEvent($"Исчез корабль {old.Ship.Value} ({old.Player.Value})");

            foreach (var baseState in current.Bases)
            {
                var old = previous.Bases.FirstOrDefault(b => b.Base == baseState.Base);
                if (old is not null && old.Owner != baseState.Owner && baseState.Owner is { } owner)
                    AddEvent($"База {baseState.Base}: захвачена командой {(owner.Index == 0 ? "A" : "B")}");
            }
        }
        _previousState = current;
    }

    private bool IsNearMeteor(ShipPosition oldShip, ShipPosition ship, IReadOnlyList<MeteorState>? oldMeteors, IReadOnlyList<MeteorState>? meteors)
    {
        var before = oldMeteors ?? Array.Empty<MeteorState>();
        var after = meteors ?? Array.Empty<MeteorState>();
        foreach (var oldMeteor in before)
        {
            var newMeteor = after.FirstOrDefault(m => m.Id == oldMeteor.Id);
            var end = newMeteor?.Position ?? oldMeteor.Position;
            if (DistanceBetweenSegments(oldMeteor.Position, end, oldShip, ship) <= oldMeteor.Radius + _config.Movement.MeteorLogClearanceRadius) return true;
        }
        return after.Any(m => m.Position.DistanceTo(ship) <= m.Radius + _config.Movement.MeteorLogClearanceRadius || m.Position.DistanceTo(oldShip) <= m.Radius + _config.Movement.MeteorLogClearanceRadius);
    }

    private static double DistanceBetweenSegments(ShipPosition a, ShipPosition b, ShipPosition c, ShipPosition d)
    {
        // Conservative segment sampling is sufficient for event attribution in the UI snapshot log.
        var minimum = double.MaxValue;
        for (var i = 0; i <= 10; i++)
        {
            var p = a + (b - a).Scaled(i / 10d);
            for (var j = 0; j <= 10; j++)
            {
                var q = c + (d - c).Scaled(j / 10d);
                minimum = Math.Min(minimum, p.DistanceTo(q));
            }
        }
        return minimum;
    }

    private void AddEvent(string message)
    {
        _events.Insert(0, message);
        if (_events.Count > 8) _events.RemoveAt(_events.Count - 1);
    }
}
