namespace Rts.Domain;

/// <summary>
/// Тактовая механика боя: каждый живой корабль команды стреляет в ближайшую цель;
/// Щит гасит min(absorb, damage, щит) урона, остаток идёт в корпус.
/// IShotDamageModifier применяется отдельно к каждому выстрелу.
/// </summary>
public interface ICombatPositionTuning
{
    void SetPositionProvider(Func<MoveKey, ShipPosition> positionOf);
    void SetWeaponRange(double weaponRange);
}

public class CombatService : ICombatService, ICombatShotTuning, ICombatPositionTuning
{
    private readonly BalanceConfig _config;
    private Func<MoveKey, ShipPosition>? _positionOf;
    private double _weaponRange = double.PositiveInfinity;
    private bool _weaponRangeConfigured;
    private IShotDamageModifier? _shotModifier; // аддитивный крючок (P11-спад, уклонение scout); null — базовый урон

    public CombatService(BalanceConfig config) => _config = config;

    /// <summary>Подключить модификатор урона выстрела (P11-спад, уклонение scout); null — прежнее поведение.</summary>
    public void SetShotModifier(IShotDamageModifier? modifier) => _shotModifier = modifier;

    public void SetPositionProvider(Func<MoveKey, ShipPosition> positionOf) =>
        _positionOf = positionOf ?? throw new ArgumentNullException(nameof(positionOf));

    public void SetWeaponRange(double weaponRange)
    {
        if (!double.IsFinite(weaponRange) || weaponRange <= 0) throw new ArgumentOutOfRangeException(nameof(weaponRange));
        _weaponRange = weaponRange;
        _weaponRangeConfigured = true;
    }

    public Battle Start(MatchId match, Fleet teamA, Fleet teamB) => new(match, teamA, teamB);

    public BattleTickResult Tick(Battle battle)
    {
        if (battle.IsOver)
        {
            return new BattleTickResult(battle, 0, 0);
        }

        var volleyFromA = CalculateVolley(battle.TeamA, battle.TeamB);
        var volleyFromB = CalculateVolley(battle.TeamB, battle.TeamA);
        var damageToB = ApplyVolley(volleyFromA);
        var damageToA = ApplyVolley(volleyFromB);

        return new BattleTickResult(battle, damageToA, damageToB);
    }

    private sealed record Volley(IReadOnlyList<(ShipUnit Target, int Damage)> Shots);

    /// <summary>Снимок выстрелов каждого атакующего по ближайшему живому противнику на начало тика.</summary>
    private Volley? CalculateVolley(Fleet attacker, Fleet defender)
    {
        if (attacker.IsWiped || defender.IsWiped)
        {
            return null;
        }

        var shots = new List<(ShipUnit Target, int Damage)>();
        foreach (var ship in attacker.Ships.Where(s => !s.Destroyed))
        {
            var target = defender.Ships.Where(s => !s.Destroyed)
                .Select(candidate => (Ship: candidate, Distance: DistanceBetween(attacker.Owner, ship, defender.Owner, candidate)))
                .OrderBy(candidate => candidate.Distance)
                .ThenBy(candidate => candidate.Ship.Id.Value, StringComparer.Ordinal)
                .Select(candidate => candidate.Ship)
                .FirstOrDefault();
            if (target is null)
            {
                continue;
            }

            var multiplier = _shotModifier?.ShotMultiplierOf(attacker.Owner, ship, defender.Owner, target) ?? 1.0;
            var distance = DistanceBetween(attacker.Owner, ship, defender.Owner, target);
            var outOfRange = distance > _weaponRange;
            if (distance > 0 && !_weaponRangeConfigured)
            {
                outOfRange = false;
            }
            var damage = outOfRange ? 0 : (int)Math.Round(_config.BaseDamagePerTick * multiplier, MidpointRounding.AwayFromZero);
            shots.Add((target, damage));
        }

        return shots.Count == 0 ? null : new Volley(shots);
    }

    private double DistanceBetween(PlayerId attacker, ShipUnit attackerShip, PlayerId target, ShipUnit targetShip)
    {
        if (_positionOf is null)
        {
            // Direct callers without a movement provider get a deterministic fallback position
            // based on stable fleet ordering; session combat always has actual positions.
            return 0;
        }

        return _positionOf(new MoveKey(attacker, attackerShip.Id))
            .DistanceTo(_positionOf(new MoveKey(target, targetShip.Id)));
    }

    /// <summary>Применить рассчитанные выстрелы и вернуть фактический урон по корпусу.</summary>
    private int ApplyVolley(Volley? volley)
    {
        if (volley is null)
        {
            return 0;
        }

        var damageToHull = 0;
        foreach (var targetVolley in volley.Shots.GroupBy(shot => shot.Target))
        {
            var target = targetVolley.Key;
            var damage = targetVolley.Sum(shot => shot.Damage);
            var absorbed = Math.Min(Math.Min(_config.ShieldAbsorbsPerTick, damage), Math.Max(0, target.Shield));
            damageToHull += Math.Min(damage - absorbed, Math.Max(0, target.Hull));
            target.ApplyDamage(damage, absorbed);
        }

        return damageToHull;
    }
}