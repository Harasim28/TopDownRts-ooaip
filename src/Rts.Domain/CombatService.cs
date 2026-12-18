namespace Rts.Domain;

/// <summary>
/// Тактовая механика боя: каждый живой корабль команды стреляет,
/// суммарный урон тика = число живых кораблей × BaseDamagePerTick.
/// Цель — первый живой корабль противоположной команды; щит гасит
/// min(absorb, damage, щит) урона, остаток идёт в корпус.
/// Аддитивно (позже P11/уклонение): подключаемый IShotDamageModifier
/// перемножает множители по каждому выстрелу до суммирования; без него поведение как раньше.
/// </summary>
public class CombatService : ICombatService, ICombatShotTuning
{
    private readonly BalanceConfig _config;
    private IShotDamageModifier? _shotModifier; // аддитивный крючок (P11-спад, уклонение scout); null — прежнее поведение

    public CombatService(BalanceConfig config) => _config = config;

    /// <summary>Подключить модификатор урона выстрела (P11-спад, уклонение scout); null — прежнее поведение.</summary>
    public void SetShotModifier(IShotDamageModifier? modifier) => _shotModifier = modifier;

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

    private sealed record Volley(ShipUnit Target, int Damage);

    /// <summary>Снимок залпа по первому живому кораблю противника на начало тика.</summary>
    private Volley? CalculateVolley(Fleet attacker, Fleet defender)
    {
        if (attacker.IsWiped || defender.IsWiped)
        {
            return null;
        }

        var target = defender.Ships.First(s => !s.Destroyed);
        var damage = attacker.Ships.Count(s => !s.Destroyed) * _config.BaseDamagePerTick;
        if (_shotModifier is not null)
        {
            damage = (int)Math.Round(
                attacker.Ships.Where(s => !s.Destroyed)
                    .Sum(ship => _config.BaseDamagePerTick * _shotModifier.ShotMultiplierOf(attacker.Owner, ship, defender.Owner, target)),
                MidpointRounding.AwayFromZero);
        }

        return new Volley(target, damage);
    }

    /// <summary>Применить рассчитанный залп и вернуть фактический урон по корпусу.</summary>
    private int ApplyVolley(Volley? volley)
    {
        if (volley is null)
        {
            return 0;
        }

        var absorbed = Math.Min(Math.Min(_config.ShieldAbsorbsPerTick, volley.Damage), Math.Max(0, volley.Target.Shield));
        var damageToHull = Math.Min(volley.Damage - absorbed, Math.Max(0, volley.Target.Hull));
        volley.Target.ApplyDamage(volley.Damage, absorbed);
        return damageToHull;
    }
}