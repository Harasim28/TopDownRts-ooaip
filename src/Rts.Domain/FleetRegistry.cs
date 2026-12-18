namespace Rts.Domain;

/// <summary>
/// Реестр флотов in-memory: состав можно менять до подтверждения.
/// Кадр 3b (P6): закупка ограничена капой PurchaseCapPoints НА КАЖДОГО ИГРОКА отдельно,
/// стоимость корабля — Cost профиля его класса из конфига (неизвестный класс — дефолтный профиль).
/// </summary>
public class FleetRegistry : IFleetRegistry
{
    private readonly BalanceConfig _config;
    private readonly Dictionary<(MatchId Match, PlayerId Player), Fleet> _fleets = new();
    private readonly HashSet<(MatchId Match, PlayerId Player)> _confirmed = new();

    public FleetRegistry() : this(new BalanceConfig()) { }

    public FleetRegistry(BalanceConfig config)
    {
        _config = config;
    }

    public void SetFleet(MatchId match, PlayerId player, IReadOnlyList<ShipUnit> ships)
    {
        ArgumentNullException.ThrowIfNull(ships);
        if (ships.Count == 0)
        {
            throw new ArgumentException("Флот должен содержать хотя бы один корабль", nameof(ships));
        }

        if (ships.Any(ship => ship is null || string.IsNullOrWhiteSpace(ship.Id.Value)))
        {
            throw new ArgumentException("Все корабли флота должны иметь корректный ShipId", nameof(ships));
        }

        if (ships.Select(ship => ship.Id).Distinct().Count() != ships.Count)
        {
            throw new ArgumentException("Идентификаторы кораблей во флоте должны быть уникальны", nameof(ships));
        }

        foreach (var ship in ships)
        {
            var profile = ProfileFor(ship.Class);
            if (ship.MaxHull != profile.Hull || ship.MaxShield != profile.Shield)
            {
                throw new ArgumentException(
                    $"Корабль класса {ship.Class} должен иметь корпус {profile.Hull} и щит {profile.Shield}",
                    nameof(ships));
            }
        }

        if (ships.Count > _config.MaxShipsPerFleet)
        {
            throw new InvalidOperationException($"Флот содержит {ships.Count} кораблей; максимум {_config.MaxShipsPerFleet}");
        }

        var classCounts = ships.GroupBy(ship => ship.Class, StringComparer.Ordinal).ToArray();
        var tooMany = classCounts.FirstOrDefault(group => group.Count() > _config.MaxShipsPerClass);
        if (tooMany is not null)
        {
            throw new InvalidOperationException($"Кораблей класса {tooMany.Key}: {tooMany.Count()}; максимум {_config.MaxShipsPerClass}");
        }

        var key = (match, player);
        var cost = ships.Sum(s => ProfileFor(s.Class).Cost);
        if (cost > _config.PurchaseCapPoints)
        {
            // отказ ДО всякой мутации: прежний состав и подтверждение не тронуты
            throw new InvalidOperationException(
                $"Состав флота стоит {cost} очков закупа; капа на игрока {_config.PurchaseCapPoints} превышена");
        }

        _fleets[key] = new Fleet(player, _fleets.TryGetValue(key, out var old) ? old.Team : new Team(0), ships.ToArray());
        _confirmed.Remove(key); // новая правка состава требует повторного подтверждения
    }

    public void ConfirmFleet(MatchId match, PlayerId player)
    {
        var key = (match, player);
        if (!_fleets.ContainsKey(key))
        {
            throw new InvalidOperationException("Состав флота ещё не выставлен");
        }

        _confirmed.Add(key);
    }

    public bool IsConfirmed(MatchId match, PlayerId player) => _confirmed.Contains((match, player));

    /// <summary>
    /// Подтверждённый состав выдаётся КОПИЕЙ списка кораблей: приведение Ships к массиву и правка
    /// его элементов не должна задевать состав, хранящийся в реестре (ShipUnit сам по себе
    /// неизменяем из публичного API, поэтому вектор — только подмена элементов коллекции).
    /// </summary>
    public Fleet? TryGetFleet(MatchId match, PlayerId player) =>
        _fleets.TryGetValue((match, player), out var fleet)
            ? new Fleet(fleet.Owner, fleet.Team, fleet.Ships.ToArray())
            : null;

    /// <summary>Профиль класса: известный — из спецификации конфига, неизвестный (старые составы) — дефолтный.</summary>
    private ShipClassProfile ProfileFor(string @class) =>
        _config.ShipClasses.TryGetValue(@class, out var profile) ? profile : _config.UnknownClassProfile;
}
