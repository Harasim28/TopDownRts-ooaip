namespace Rts.Domain;

/// <summary>
/// Реализация фасада полного хода 2v2 (базовая рабочая версия, все решения — дефолтные,
/// см. README §5): участники комнаты в порядке очередности делятся пополам (2 A + 2 B);
/// лобби-матчи собираются крест-накрест по порядку A(0)↔B(0), A(1)↔B(1); оба матча прикреплены
/// к существующему<IMatchOrchestrator>, все четверо Ready; SetFleet/ConfirmFleet делегируются
/// оркестратору (капа закупа — внутри IFleetRegistry). MatchStarted лэйна = сессия стартует его
/// бой: корабли спавнятся у HomeA (команда A) и HomeB (команда B) с дефолтной рассадкой.
/// Тик: движение всех живых → присутствие в зонах всех живых → такт BaseControlService →
/// такт боя каждого лэйна, когда живые корабли его сторон сблизились ближе WeaponRange
/// (базы не воюют) → проверка исхода. Исходы: сторона уничтожена — победа другой; обе стороны
/// уничтожены в один тик или все лэйны доиграны при живых сторонах (счёт лэйнов 1:1 —
/// «одинаковое уничтожение») — ничья; победа по базам (таймер всех баз/порог очков). После
/// решённого исхода — рейтинг (по записи на пару победитель↔проигравший) и замерзание.
/// </summary>
public sealed class GameSessionService : IGameSession
{
    private sealed class Lane
    {
        public required Match Match;
        public Battle? Battle; // бой лэйна; ненулевой — лэйн стартовал (MatchReceived)
        public PlayerId PlayerA => Match.A;
        public PlayerId PlayerB => Match.B;
    }

    private static readonly Team TeamA = new(0);
    private static readonly Team TeamB = new(1);

    private readonly IMatchOrchestrator _orchestrator;
    private readonly IFleetRegistry _fleets;
    private readonly ICombatService _combat;
    private readonly IBaseControlService _bases;
    private readonly IFleetMovementService _movement;
    private readonly MeteorField _meteors;
    private readonly IBaseMap _map;
    private readonly GameSessionTuning _tuning;
    // Репозиторий рейтинговой политики; null — плоская схема. Владелец хранилища — точка сборки:
    // подготовленный внешний репозиторий разделяется между сессиями (результаты накапливаются),
    // а формула (IRatingPolicy) и способ хранения независимы — смена политики хранилище не навязывает.
    private readonly IPolicyRatingRepository? _policyRatings;
    private readonly IClassRolesPolicy? _classRoles;          // спец-роли классов; null — дефолт выключено
    private readonly MovementConfig _movementConfig;          // числа движения (бак — в снапшоте аур)
    private readonly BalanceConfig _fleetRules;
    private readonly List<Lane> _lanes = new();
    private readonly Dictionary<MoveKey, (ShipUnit Ship, PlayerId Player)> _spawned = new();
    private readonly Dictionary<PlayerId, bool> _isTeamAByPlayer = new();
    private List<PlayerId> _teamAPlayers = new();
    private List<PlayerId> _teamBPlayers = new();
    private SessionOutcome _outcome = SessionOutcome.None;
    private Team? _winner;

    public GameSessionService(
        RoomId room,
        IReadOnlyList<PlayerId> participants,
        HostRuleSet rules,
        BalanceConfig? balance = null,
        MovementConfig? movement = null,
        GameSessionTuning? tuning = null,
        IDomainFactory? factory = null,
        IRatingPolicy? ratingPolicy = null,
        IClassRolesPolicy? classRoles = null,
        DamageFalloffConfig? damageFalloff = null,
        IPolicyRatingRepository? policyRatings = null,
        IFleetMovementService? movementService = null)
    {
        Room = room;
        Rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _tuning = tuning ?? GameSessionTuning.Default();
        balance ??= new BalanceConfig();
        _fleetRules = balance;
        factory ??= new InMemoryDomainFactory();
        _classRoles = classRoles; // спец-роли; null — дефолт выключено
        // Внешний репозиторий — приоритет: сессия не создаёт приватное хранилище, а использует
        // подготовленное точкой сборки (одно на несколько сессий — накопление результатов).
        _policyRatings = policyRatings
            ?? (ratingPolicy is null
                ? null // дефолт: плоская схема «как есть» (±points из IRatingRepository)
                : new EloRatingRepository(ratingPolicy));

        // дефолт-сплит по порядку: первые двое — команда A, вторые двое — команда B (не подтверждено)
        if (participants is null || participants.Count != 4)
        {
            throw new InvalidOperationException("Полный ход 2v2 требует ровно четырёх участников комнаты");
        }

        if (participants.Distinct().Count() != participants.Count)
        {
            throw new InvalidOperationException("Состав сессии должен содержать четырёх разных участников");
        }

        _teamAPlayers = new List<PlayerId> { participants[0], participants[1] };
        _teamBPlayers = new List<PlayerId> { participants[2], participants[3] };
        foreach (var player in _teamAPlayers)
        {
            _isTeamAByPlayer[player] = true;
        }

        foreach (var player in _teamBPlayers)
        {
            _isTeamAByPlayer[player] = false;
        }

        Lobby = factory.CreateLobby(balance);
        Ratings = _policyRatings ?? factory.CreateRating(balance); // политика? хранилище политики : плоская схема
        var movementConfig = movement ?? MovementConfig.Default();
        if (movementConfig.TickIntervalMilliseconds is < 1 or > MovementConfig.MaximumTickIntervalMilliseconds)
        {
            throw new ArgumentOutOfRangeException(nameof(movement), "Интервал игрового тика должен быть в диапазоне 1..5000 мс");
        }
        _movementConfig = movementConfig;
        _meteors = new MeteorField(movementConfig, StartPositions(movementConfig, participants, _tuning));
        _movement = movementService ?? new FleetMovementService(movementConfig);
        _map = new BattleMap(movementConfig);

        // Точка сборки получает полный набор политик урона выстрела.
        var shotModifiers = new List<IShotDamageModifier>();
        if (classRoles is IShotDamageModifier evasion)
        {
            shotModifiers.Add(evasion);
        }

        if (damageFalloff is not null)
        {
            shotModifiers.Add(new DamageFalloffPolicy(_movement.PositionOf, _tuning.WeaponRange, damageFalloff));
        }

        _combat = factory.CreateCombat(balance, AggregateShotModifier.Combine(shotModifiers));
        if (_combat is ICombatPositionTuning positionTuning)
        {
            positionTuning.SetPositionProvider(key => _spawned.ContainsKey(key) ? _movement.PositionOf(key) : ShipPosition.Zero);
            positionTuning.SetWeaponRange(_tuning.WeaponRange);
        }
        var fleets = factory.CreateFleetRegistry(balance);
        _fleets = fleets;
        _orchestrator = factory.CreateOrchestrator(Lobby, fleets, _combat);
        _bases = new BaseControlService(Rules);

        // дефолт-спаривание крест-накрест: очередь лобби соберёт пары A(0)↔B(0), A(1)↔B(1)
        _lanes.Add(BuildLane(TeamAPlayers[0], TeamBPlayers[0]));
        _lanes.Add(BuildLane(TeamAPlayers[1], TeamBPlayers[1]));
    }

    /// <summary>Открыть сессию полного хода по комнате: участники в порядке очередности → 2 A + 2 B.
    /// ratingPolicy (по умолчанию null — прежняя плоская схема) выбирает схему рейтинга после исхода.</summary>
    public static GameSessionService StartFromRoom(
        IRoomService rooms,
        RoomId room,
        HostRuleSet rules,
        BalanceConfig? balance = null,
        MovementConfig? movement = null,
        GameSessionTuning? tuning = null,
        IDomainFactory? factory = null,
        IRatingPolicy? ratingPolicy = null,
        IClassRolesPolicy? classRoles = null,
        DamageFalloffConfig? damageFalloff = null,
        IPolicyRatingRepository? policyRatings = null,
        IFleetMovementService? movementService = null)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        var snapshot = rooms.TryGetRoom(room)
            ?? throw new InvalidOperationException($"Комната {room.Value} не найдена");
        return new GameSessionService(room, snapshot.Participants, rules, balance, movement, tuning, factory, ratingPolicy, classRoles, damageFalloff, policyRatings, movementService);
    }

    public RoomId Room { get; }

    public HostRuleSet Rules { get; }

    public IReadOnlyList<PlayerId> TeamAPlayers => _teamAPlayers.AsReadOnly();

    public IReadOnlyList<PlayerId> TeamBPlayers => _teamBPlayers.AsReadOnly();

    public IMatchmakingService Lobby { get; }

    public IRatingRepository Ratings { get; }

    public bool IsOver => _outcome != SessionOutcome.None;

    public SessionOutcome Outcome => _outcome;

    public Team? Winner => _winner;

    public BalanceConfig FleetRules => _fleetRules;

    public Fleet? GetFleet(PlayerId player) => _fleets.TryGetFleet(LaneOf(player).Match.Id, player);

    public void SetFleet(PlayerId player, IReadOnlyList<ShipUnit> ships)
    {
        ThrowIfFrozen();
        var lane = LaneOf(player);
        _orchestrator.SetFleet(lane.Match.Id, player, ships);
    }

    public MatchStarted? ConfirmFleet(PlayerId player)
    {
        ThrowIfFrozen();
        var lane = LaneOf(player);
        var started = _orchestrator.ConfirmFleet(lane.Match.Id, player);
        if (started is null)
        {
            return null; // пара ещё не дозакупилась
        }

        lane.Battle = started.Battle; // MatchStarted = сессия начинает бой лэйна
        SpawnSide(started.PlayerA, started.Battle.TeamA, homeSide: BaseId.HomeA);
        SpawnSide(started.PlayerB, started.Battle.TeamB, homeSide: BaseId.HomeB);
        return started;
    }

    public void SetPath(PlayerId player, ShipId ship, IReadOnlyList<Waypoint> path)
    {
        ThrowIfFrozen();
        var key = new MoveKey(player, ship);
        if (_spawned.ContainsKey(key))
        {
            _movement.SetPath(key, path);
            return;
        }

        throw new InvalidOperationException(
            $"Корабль {ship.Value} игрока {player.Value} не спавнился: лейн ещё не стартовал (нет MatchStarted)");
    }

    public void Tick(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(span), span, "Тик не может быть отрицательным");
        }

        if (IsOver)
        {
            return; // после исхода сессия замерзает
        }

        if (_lanes.All(lane => lane.Battle is null))
        {
            return; // бой не начинался: в лобби закуп, тикать нечего
        }

        // 1) движение всех зарегистрированных кораблей (погибших — пути сняты ниже)
        var previousPositions = _spawned.ToDictionary(kv => kv.Key, kv => _movement.PositionOf(kv.Key));
        _movement.Tick(span, _meteors.StaticMeteors);
        var meteorShips = _spawned.ToDictionary(kv => kv.Key, kv => (kv.Value.Ship, _movement.PositionOf(kv.Key)));
        _meteors.Tick(span, meteorShips, previousPositions);

        // 1b) ауры спец-ролей (после движения): лечат/дозаправляют живых союзников —
        //     только при подключённой политике (дефолт null — шаг ничего не делает)
        ApplyClassRoles(span);

        // 2) присутствие: живые корабли в зонах баз → 3) такт режима (захват/очки/таймер)
        var presence = new List<BasePresence>();
        foreach (var (key, (ship, player)) in _spawned)
        {
            if (!ship.Destroyed && _map.TryZoneOf(_movement.PositionOf(key)) is { } zone)
            {
                presence.Add(new BasePresence(zone, TeamOf(player), 1));
            }
        }

        _bases.SetPresence(presence);
        _bases.Tick(span);

        // 4) такт боя лэйнов: только когда живые корабли сторон сблизились (базы не воюют)
        foreach (var lane in _lanes)
        {
            TickLane(lane);
        }

        foreach (var dead in _spawned.Where(kv => kv.Value.Ship.Destroyed))
        {
            _movement.SetPath(dead.Key, []); // погибший корабль движение прекращает
        }

        // 5) проверка исхода
        EvaluateEnd();
    }

    /// <summary>
    /// Ауры спец-ролей (шаг 1b): снапшот спавненных кораблей после движения → политика считает
    /// лечение корпуса и дозаправку; эффекты возвращаются в домен (ApplyHeal / AddFuel — вне
    /// бак-регена MovementConfig, капа по MaxHull/ёмкости бака; мёртвые не поднимаются).
    /// </summary>
    private void ApplyClassRoles(TimeSpan span)
    {
        if (_classRoles is null)
        {
            return; // дефолт: спец-роли выключены — старое поведение целиком
        }

        var units = _spawned
            .Select(kv => new ClassRolesUnit(
                kv.Value.Player,
                TeamOf(kv.Value.Player),
                kv.Key.Ship,
                kv.Value.Ship.Class,
                _movement.PositionOf(kv.Key),
                Alive: !kv.Value.Ship.Destroyed,
                Hull: kv.Value.Ship.Hull,
                MaxHull: kv.Value.Ship.MaxHull,
                Fuel: _movement.FuelOf(kv.Key),
                FuelCapacity: _movementConfig.FuelCapacity))
            .ToList();

        foreach (var delta in _classRoles.Tick(new ClassRolesTick(span, units)).Applied)
        {
            var key = new MoveKey(delta.Player, delta.Ship);
            if (!_spawned.TryGetValue(key, out var entry))
            {
                continue; // рассинхрон снимка — эффекта для такого корабля уже нет
            }

            if (delta.HullHealed > 0)
            {
                entry.Ship.ApplyHeal(delta.HullHealed); // корпус до MaxHull включительно
            }

            if (delta.FuelAdded > 0)
            {
                _movement.AddFuel(key, delta.FuelAdded); // сверх регена, не выше бака
            }
        }
    }

    public GameSessionState GetState()
    {
        var ships = _spawned
            .Select(kv =>
            {
                var (ship, player) = kv.Value;
                var key = kv.Key;
                return new SessionShipState(
                    player,
                    TeamOf(player),
                    key.Ship,
                    ship.Class,
                    _movement.PositionOf(key),
                    _movement.FuelOf(key),
                    !ship.Destroyed,
                    ship.Hull);
            })
            .ToList();

        var bases = new List<SessionBaseState>();
        foreach (BaseId baseId in new[] { BaseId.HomeA, BaseId.Central, BaseId.HomeB })
        {
            bases.Add(new SessionBaseState(
                baseId,
                _bases.OwnerOf(baseId),
                _bases.CapturingTeamOf(baseId),
                _bases.CaptureProgressSeconds(baseId)));
        }

        return new GameSessionState(
            _outcome,
            IsOver,
            BattleStarted: _spawned.Count > 0,
            Winner: _winner,
            Ships: ships,
            Bases: bases,
            ScoreTeamA: _bases.ScoreOf(TeamA),
            ScoreTeamB: _bases.ScoreOf(TeamB),
            HoldAllSecondsTeamA: _bases.HoldAllSecondsOf(TeamA),
            HoldAllSecondsTeamB: _bases.HoldAllSecondsOf(TeamB))
        {
            StaticMeteors = _meteors.StaticMeteors,
            FlyingMeteors = _meteors.FlyingSnapshot(),
        };
    }

    private Lane BuildLane(PlayerId playerA, PlayerId playerB)
    {
        Lobby.Join(playerA);
        var match = Lobby.Join(playerB)
            ?? throw new InvalidOperationException("Лобби не собрал пару из четырёх игроков");
        if (match.A != playerA || match.B != playerB)
        {
            throw new InvalidOperationException("Лобби собрал пару не в порядке очередности");
        }

        Lobby.Ready(match.A);
        Lobby.Ready(match.B);
        _orchestrator.Attach(match);
        return new Lane { Match = match };
    }

    private static IEnumerable<ShipPosition> StartPositions(MovementConfig config, IReadOnlyList<PlayerId> participants, GameSessionTuning tuning)
    {
        foreach (var player in participants.Select((id, index) => (id, index)))
        {
            var isTeamA = player.index < 2;
            var slot = player.index % 2;
            var center = config.BasePoints[isTeamA ? BaseId.HomeA : BaseId.HomeB];
            var offset = (slot - 0.5) * 2 * tuning.SpawnOffsetPerPlayer;
            yield return center + new ShipPosition(offset, 0);
        }
    }

    private void SpawnSide(PlayerId player, Fleet fleet, BaseId homeSide)
    {
        var center = _map.CenterOf(homeSide);
        var slot = (TeamOf(player) == TeamA ? TeamAPlayers : TeamBPlayers).ToList().IndexOf(player);
        var playerOffset = (slot - 0.5) * 2 * _tuning.SpawnOffsetPerPlayer; // дефолт-рассадка
        for (var i = 0; i < fleet.Ships.Count; i++)
        {
            var ship = fleet.Ships[i];
            var key = new MoveKey(player, ship.Id);
            var shipSpread = (i - (fleet.Ships.Count - 1) / 2.0) * _tuning.SpawnSpreadPerShip;
            _spawned.Add(key, (ship, player)); // дубликат ShipId у игрока — ошибка тут же
            _movement.RegisterShip(key, ship.Class, center + new ShipPosition(playerOffset, shipSpread));
        }

        // Fleet layout is known only after registration; rebuild against actual spread ship positions.
        var actualStartPositions = _spawned.Keys.Select(_movement.PositionOf).ToArray();
        _meteors.RegenerateStaticMeteors(actualStartPositions);
    }

    private void TickLane(Lane lane)
    {
        if (lane.Battle is null)
        {
            return; // пара ещё не стартовала
        }

        var battle = lane.Battle;
        if (battle.IsOver || !AnySideInRange(lane))
        {
            return; // триггер дальности: вне WeaponRange такт боя пуст
        }

        lane.Battle = _combat.Tick(battle).Battle;
        AdoptLaneShips(lane, lane.Battle); // снапшот читает актуальный бой тика, не прежние объекты
    }

    /// <summary>
    /// Сессия принимает результат тика: по контракту ICombatService.Tick вызывающий обязан
    /// использовать возвращённое состояние — реализация может вернуть НОВЫЕ экземпляры кораблей,
    /// и тогда прежние объекты в _spawned устарели (GetState показал бы корабли из до-тикового
    /// боя). Струя (игрок, ShipId) — идентичность корабля, обновляем по нему.
    /// </summary>
    private void AdoptLaneShips(Lane lane, Battle battle)
    {
        Adopt(lane.Match.A, battle.TeamA);
        Adopt(lane.Match.B, battle.TeamB);

        void Adopt(PlayerId owner, Fleet fleet)
        {
            foreach (var ship in fleet.Ships)
            {
                var key = new MoveKey(owner, ship.Id);
                if (_spawned.ContainsKey(key))
                {
                    _spawned[key] = (ship, owner);
                }
            }
        }
    }

    private bool AnySideInRange(Lane lane)
    {
        var sideA = AlivePositions(lane.PlayerA);
        var sideB = AlivePositions(lane.PlayerB);
        return sideA.Any(positionA =>
            sideB.Any(positionB => positionA.DistanceTo(positionB) <= _tuning.WeaponRange));
    }

    private IEnumerable<ShipPosition> AlivePositions(PlayerId owner) =>
        _spawned
            .Where(kv => kv.Value.Player == owner && !kv.Value.Ship.Destroyed)
            .Select(kv => _movement.PositionOf(kv.Key));

    /// <summary>
    /// Исходы: обе стороны уничтожены в один тик → ничья; одна сторона уничтожена → победа другой;
    /// победа по базам (таймер/очки); все лэйны доиграны при живых сторонах: счёт лэйнов 1:1 —
    /// «одинаковое уничтожение» → ничья. Исход фиксируется один раз, далее — замерзание.
    /// </summary>
    private void EvaluateEnd()
    {
        if (_lanes.Any(lane => lane.Battle is null))
        {
            return; // исходы считаем только когда оба лэйна стартовали
        }

        var spawnedA = SpawnedCount(isTeamA: true);
        var spawnedB = SpawnedCount(isTeamA: false);
        if (spawnedA == 0 || spawnedB == 0)
        {
            return; // сторона без спавна: исход не считаем (нечестный матч)
        }

        var aliveA = AliveCount(isTeamA: true);
        var aliveB = AliveCount(isTeamA: false);
        if (aliveA == 0 && aliveB == 0)
        {
            Finish(SessionOutcome.Draw); // обе стороны уничтожены в один тик
            return;
        }

        if (aliveA == 0)
        {
            Finish(SessionOutcome.TeamBWon);
            return;
        }

        if (aliveB == 0)
        {
            Finish(SessionOutcome.TeamAWon);
            return;
        }

        if (_bases.IsOver)
        {
            Finish(_bases.Winner == TeamA ? SessionOutcome.TeamAWon : SessionOutcome.TeamBWon);
            return;
        }

        // все лэйны доиграны при живых обеих сторонах: счёт лэйнов 1:1 — «одинаковое уничтожение» → ничья
        var decided = _lanes.Where(lane => lane.Battle!.IsOver).ToList();
        if (decided.Count < _lanes.Count)
        {
            return; // хотя бы один лэйн ещё дерётся — исхода нет
        }

        var laneWinsA = decided.Count(lane => !lane.Battle!.TeamA.IsWiped);
        Finish(laneWinsA switch
        {
            0 => SessionOutcome.TeamBWon,
            1 => SessionOutcome.Draw,
            _ => SessionOutcome.TeamAWon,
        });
    }

    private void Finish(SessionOutcome outcome)
    {
        if (IsOver)
        {
            return; // исход один раз
        }

        _outcome = outcome;
        _winner = outcome switch
        {
            SessionOutcome.TeamAWon => TeamA,
            SessionOutcome.TeamBWon => TeamB,
            _ => null, // ничья — победителя нет
        };

        RecordRatings(outcome);
    }

    /// <summary>
    /// Рейтинг после решённого исхода. Победа стороны: по умолчанию — прежняя плоская схема
    /// IRatingRepository, одна запись на пару победитель↔проигравший (у каждого игрока ровно
    /// один +15/−10 и один счётчик); при подключённой IRatingPolicy — политика считает рейтинги
    /// ВСЕХ игроков по составам сторон. Ничья: при подключённой политике — пишется (обе пары
    /// получают S = EloConfig.DrawScore, дефолт 0.5); плоская схема — как раньше, не пишется.
    /// </summary>
    private void RecordRatings(SessionOutcome outcome)
    {
        if (outcome is not (SessionOutcome.TeamAWon or SessionOutcome.TeamBWon))
        {
            if (outcome == SessionOutcome.Draw && _policyRatings is not null)
            {
                // rated-ничья: обе пары получают S = 0.5 (DrawScore), обновления пишутся
                _policyRatings.Apply(new RatingGameResult(_teamAPlayers, _teamBPlayers, RatingGameWinner.Draw));
            }

            return;
        }

        var winners = outcome == SessionOutcome.TeamAWon ? _teamAPlayers : _teamBPlayers;
        var losers = outcome == SessionOutcome.TeamAWon ? _teamBPlayers : _teamAPlayers;
        if (_policyRatings is not null)
        {
            // политике уходят НАСТОЯЩИЕ стороны (TeamA/TeamB по порядку очередности) и флаг победы —
            // она сама считает средний рейтинг противников; списки «победители/проигравшие» здесь не годятся
            var winnerSide = outcome == SessionOutcome.TeamAWon ? RatingGameWinner.TeamA : RatingGameWinner.TeamB;
            _policyRatings.Apply(new RatingGameResult(_teamAPlayers, _teamBPlayers, winnerSide));
            return;
        }

        for (var i = 0; i < Math.Min(winners.Count, losers.Count); i++)
        {
            Ratings.RecordOutcome(new BattleOutcome(winners[i], losers[i]));
        }
    }

    private Lane LaneOf(PlayerId player) =>
        _lanes.FirstOrDefault(lane => lane.PlayerA == player || lane.PlayerB == player)
            ?? throw new InvalidOperationException($"Игрок {player.Value} не участник этой сессии");

    private Team TeamOf(PlayerId player) => _isTeamAByPlayer[player] ? TeamA : TeamB;

    private int SpawnedCount(bool isTeamA) =>
        _spawned.Count(kv => _isTeamAByPlayer[kv.Value.Player] == isTeamA);

    private int AliveCount(bool isTeamA) =>
        _spawned.Count(kv => _isTeamAByPlayer[kv.Value.Player] == isTeamA && !kv.Value.Ship.Destroyed);

    private void ThrowIfFrozen()
    {
        if (IsOver)
        {
            throw new InvalidOperationException("Сессия завершена: команды после исхода не принимаются");
        }
    }

    /// <summary>
    /// Concede: капитан — ПЕРВЫЙ из пары своей стороны (по порядку очередности) — сдается, его
    /// сторона немедленно проигрывает (Finish → рейтинг как при обычном поражении). Не-капитану и
    /// не-участнику — отказ; после исхода (повторный Concede) — ничего: сессия заморожена.
    /// </summary>
    public void Concede(PlayerId player)
    {
        if (IsOver)
        {
            return; // исход уже есть — повторная сдача ничего не меняет
        }

        if (!_isTeamAByPlayer.TryGetValue(player, out var isTeamA))
        {
            throw new InvalidOperationException($"Игрок {player.Value} не участник этой сессии");
        }

        var captain = isTeamA ? _teamAPlayers[0] : _teamBPlayers[0];
        if (player != captain)
        {
            throw new InvalidOperationException(
                $"Сдаться может только капитан — первый из пары ({captain.Value}), а не {player.Value}");
        }

        Finish(isTeamA ? SessionOutcome.TeamBWon : SessionOutcome.TeamAWon);
    }
}
