namespace Rts.Domain.Tests;

/// <summary>
/// Проверка ревизии «Состояние боя»: реализация ICombatService возвращает НОВЫЕ экземпляры
/// кораблей (контрактные права) — снимок сессии (GetState) обязан читать актуальный бой тика:
/// корабли проигравшей стороны не «воскресают», корпуса и живость соответствуют реальности.
/// </summary>
public class GameSessionCombatAdoptionTests
{
    private static readonly PlayerId P1 = new("p1");
    private static readonly PlayerId P2 = new("p2");
    private static readonly PlayerId P3 = new("p3");
    private static readonly PlayerId P4 = new("p4");
    private static readonly Team TeamA = new(0);

    private static ShipUnit Ship(string id, string @class)
    {
        var profile = TestBalance.Balance.ShipClasses[@class];
        return new ShipUnit(new ShipId(id), @class, profile.Hull, profile.Shield);
    }

    /// <summary>Подставной бой: каждый тик возвращает НОВЫЕ экземпляры живых кораблей
    /// (клон = новый ShipUnit с текущими корпусом/щитом), volley — как у штатного CombatService
    /// (урон по корпусу после гашения щитом; мёртвые корабли не поднимаются).</summary>
    private sealed class CloningCombatService : ICombatService
    {
        private const int DamagePerAttacker = 10;
        private const int ShieldAbsorbsPerTick = 6;

        public Battle Start(MatchId match, Fleet teamA, Fleet teamB) => new(match, teamA, teamB);

        public BattleTickResult Tick(Battle battle)
        {
            if (battle.IsOver)
            {
                return new BattleTickResult(battle, 0, 0);
            }

            var newTeamA = Refresh(battle.TeamA);
            var newTeamB = Refresh(battle.TeamB);
            var volleyA = Volley(newTeamA, newTeamB); // живые A бьют первый живой B
            var volleyB = Volley(newTeamB, newTeamA);
            return new BattleTickResult(new Battle(battle.Match, newTeamA, newTeamB), volleyA, volleyB);
        }

        private static Fleet Refresh(Fleet fleet) =>
            new(fleet.Owner, fleet.Team, fleet.Ships.Select(Clone).ToArray());

        // клон: НОВЫЙ экземпляр с тем же состоянием (MaxHull := Hull, мёртвых клонировать нельзя)
        private static ShipUnit Clone(ShipUnit ship) =>
            ship.Destroyed
                ? ship
                : new ShipUnit(ship.Id, ship.Class, ship.Hull, ship.Shield);

        private static int Volley(Fleet attackers, Fleet defenders)
        {
            if (attackers.Ships.All(s => s.Destroyed) || defenders.Ships.All(s => s.Destroyed))
            {
                return 0;
            }

            var damage = attackers.Ships.Count(s => !s.Destroyed) * DamagePerAttacker;
            var target = defenders.Ships.First(s => !s.Destroyed);
            var absorbed = Math.Min(ShieldAbsorbsPerTick, damage);
            target.ApplyDamage(damage, Math.Min(absorbed, Math.Max(0, target.Shield)));
            return damage - absorbed;
        }
    }

    private sealed class CloningDomainFactory : IDomainFactory
    {
        private readonly InMemoryDomainFactory _inner = new();

        public IMatchmakingService CreateLobby(BalanceConfig config) => _inner.CreateLobby(config);
        public IFleetRegistry CreateFleetRegistry() => _inner.CreateFleetRegistry();
        public IFleetRegistry CreateFleetRegistry(BalanceConfig config) => _inner.CreateFleetRegistry(config);
        public ICombatService CreateCombat(BalanceConfig config) => _inner.CreateCombat(config);
        public IRatingRepository CreateRating(BalanceConfig config) => _inner.CreateRating(config);
        public IMatchOrchestrator CreateOrchestrator(IMatchmakingService lobby, IFleetRegistry fleets, ICombatService combat) =>
            _inner.CreateOrchestrator(lobby, fleets, combat);

        public ICombatService CreateCombat(BalanceConfig config, IShotDamageModifier? shotModifier) =>
            new CloningCombatService();
    }

    private static GameSessionService NewSession()
    {
        var rooms = new RoomService();
        var created = rooms.CreateRoom(P1);
        rooms.Join(created.Room.Id, P2);
        rooms.Join(created.Room.Id, P3);
        rooms.Join(created.Room.Id, P4);
        // триггер дальности раскрыт: бой тикается сразу, чтобы не зависеть от движения
        return GameSessionService.StartFromRoom(
            rooms, created.Room.Id, HostRuleSet.Default(),
            tuning: new GameSessionTuning { WeaponRange = 100000 },
            factory: new CloningDomainFactory());
    }

    [Fact]
    public void Снимок_читает_актуальный_бой_победа_объявлена_а_корабли_проигравших_погибли()
    {
        var session = NewSession();
        session.SetFleet(P1, [Ship("h1", "heavy")]);
        session.SetFleet(P2, [Ship("h2", "heavy")]);
        session.SetFleet(P3, [Ship("sc", "scout")]);
        session.SetFleet(P4, [Ship("su", "supply")]);
        foreach (var player in new[] { P1, P2, P3, P4 })
        {
            _ = session.ConfirmFleet(player); // пары стартуют по мере подтверждений
        }

        // P3 (30 hp) гибнет к 3-му тику, P4 (60 hp) — к 6-му; сторона B без живых → победа A
        var outcome = SessionOutcome.None;
        for (var i = 0; i < 40 && (outcome = session.Outcome) == SessionOutcome.None; i++)
        {
            session.Tick(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(SessionOutcome.TeamAWon, session.Outcome);
        Assert.Equal(TeamA, session.Winner);

        // снимок после тика: корабли проигравшей стороны погибли, а НЕ живые (до фиксы их
        // объекты устарели — это и есть «снапшот показал корабли проигравшей стороны живыми»)
        var state = session.GetState();
        Assert.False(state.Ships.Single(s => s.Player == P3).Alive);
        Assert.Equal(0, state.Ships.Single(s => s.Player == P3).Hull);
        Assert.False(state.Ships.Single(s => s.Player == P4).Alive);
        Assert.Equal(0, state.Ships.Single(s => s.Player == P4).Hull);

        // а живые: щит профиля heavy погасил 8 урона, из оставшихся 20 корпус потерял 12
        Assert.True(state.Ships.Single(s => s.Player == P1).Alive);
        Assert.Equal(138, state.Ships.Single(s => s.Player == P1).Hull);
    }
}
