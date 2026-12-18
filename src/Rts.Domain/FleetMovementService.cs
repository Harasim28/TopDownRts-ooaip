namespace Rts.Domain;

/// <summary>Карта баз по MovementConfig: точки из конфига, зоны — круги радиуса BaseZoneRadius.</summary>
public sealed class BattleMap : IBaseMap
{
    private readonly IReadOnlyDictionary<BaseId, ShipPosition> _points;

    public BattleMap(MovementConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _points = config.BasePoints;
        ZoneRadius = config.BaseZoneRadius;
    }

    public IReadOnlyDictionary<BaseId, ShipPosition> BasePoints => _points;

    public double ZoneRadius { get; }

    public ShipPosition CenterOf(BaseId baseId) =>
        _points.TryGetValue(baseId, out var point)
            ? point
            : throw new ArgumentOutOfRangeException(nameof(baseId), baseId, "Неизвестная база карты");

    public BaseId? TryZoneOf(ShipPosition point)
    {
        foreach (var (baseId, center) in _points)
        {
            if (point.DistanceTo(center) <= ZoneRadius)
            {
                return baseId;
            }
        }

        return null;
    }
}

/// <summary>
/// Реестр движений in-memory (кадр 4a). Скорость = базовая × множитель класса × (форсаж? x2 : 1).
/// Топливо: форсаж жжёт AfterburnerFuelPerSecond за секунду форсажа; в обычном ходу (едем без форсажа
/// или стоим) топливо регенерирует FuelRegenPerSecond, выше ёмкости бака — не переливается.
/// Дефолт-трактовки (не подтверждены владельцем):
/// — решение о форсаже принимается на участке, где бак не пуст в начале отрезка тика;
///   если бак опустел посреди участка — до конца этого участка скорость падает к базовой,
///   форсаж на нём же не включается снова (следующий участок решает заново);
/// — позиции не ограничиваются краями карты (края — забота клиента);
/// — «доехал до точки — стоит» с продолжающейся регенерацией топлива.
/// </summary>
public sealed class FleetMovementService : IFleetMovementService
{
    private sealed class Unit
    {
        public required string ShipClass;
        public ShipPosition Position;
        public double Fuel;
        public ShipPosition? BlockedAt;
        public double ClassMultiplier;
        public Queue<Waypoint> Path = new();
        public IReadOnlyList<StaticMeteor> Obstacles = Array.Empty<StaticMeteor>();
    }

    private readonly MovementConfig _config;
    private readonly Dictionary<MoveKey, Unit> _units = new();
    private IReadOnlyList<StaticMeteor> _obstacles = Array.Empty<StaticMeteor>();

    public FleetMovementService(MovementConfig? config = null, IReadOnlyList<StaticMeteor>? obstacles = null)
    {
        _config = config ?? MovementConfig.Default();
        _obstacles = obstacles ?? Array.Empty<StaticMeteor>();
        ValidateConfig(_config);
    }

    private static void ValidateConfig(MovementConfig config)
    {
        RequireFinitePositive(config.MapWidth, nameof(config.MapWidth));
        RequireFinitePositive(config.MapHeight, nameof(config.MapHeight));
        RequireFinitePositive(config.BaseZoneRadius, nameof(config.BaseZoneRadius));
        RequireFinitePositive(config.BaseSpeedUnitsPerSecond, nameof(config.BaseSpeedUnitsPerSecond));
        if (config.BaseZoneRadius > Math.Min(config.MapWidth, config.MapHeight) / 2)
        {
            throw new ArgumentOutOfRangeException(nameof(config.BaseZoneRadius), "Радиус зоны не может превышать половину размера карты");
        }
        RequireFinitePositive(config.UnknownClassSpeedMultiplier, nameof(config.UnknownClassSpeedMultiplier));
        RequireFinitePositive(config.AfterburnerSpeedMultiplier, nameof(config.AfterburnerSpeedMultiplier));
        RequireFinitePositive(config.AfterburnerFuelPerSecond, nameof(config.AfterburnerFuelPerSecond));
        RequireFinitePositive(config.FuelCapacity, nameof(config.FuelCapacity));
        if (!double.IsFinite(config.FuelRegenPerSecond) || config.FuelRegenPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(config.FuelRegenPerSecond));
        }
        if (!double.IsFinite(config.ShipClearanceRadius) || config.ShipClearanceRadius < 0 || config.ShipClearanceRadius > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(config.ShipClearanceRadius));
        }

        ArgumentNullException.ThrowIfNull(config.BasePoints);
        ArgumentNullException.ThrowIfNull(config.ClassSpeedMultipliers);
        foreach (var (shipClass, multiplier) in config.ClassSpeedMultipliers)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(shipClass);
            RequireFinitePositive(multiplier, nameof(config.ClassSpeedMultipliers));
        }
        foreach (var (baseId, point) in config.BasePoints)
        {
            if (!Enum.IsDefined(baseId) || !double.IsFinite(point.X) || !double.IsFinite(point.Y)
                || point.X < 0 || point.X > config.MapWidth || point.Y < 0 || point.Y > config.MapHeight)
            {
                throw new ArgumentOutOfRangeException(nameof(config.BasePoints), "Базы должны лежать внутри конечной карты");
            }
        }
    }

    private static void RequireFinitePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "Значение должно быть конечным и положительным");
        }
    }

    public void RegisterShip(MoveKey key, string shipClass, ShipPosition at)
    {
        if (!IsFinite(at))
        {
            throw new ArgumentException("Начальная позиция должна иметь конечные координаты", nameof(at));
        }

        if (_units.ContainsKey(key))
        {
            throw new InvalidOperationException($"Корабль {key} уже зарегистрирован на карте");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(shipClass);
        _units[key] = new Unit
        {
            ShipClass = shipClass,
            Position = at,
            Fuel = _config.FuelCapacity, // спавн с полным баком (дефолт)
            ClassMultiplier = _config.SpeedMultiplierOf(shipClass),
        };
    }

    public void SetPath(MoveKey key, IReadOnlyList<Waypoint> path)
    {
        var unit = Require(key);
        ArgumentNullException.ThrowIfNull(path);
        // Validate the full route before changing path or cached obstacle state.
        foreach (var waypoint in path)
        {
            if (!IsFinite(waypoint.Point))
            {
                throw new ArgumentException("Координаты каждой точки маршрута должны быть конечными", nameof(path));
            }
        }

        // Direct service clients commonly pass obstacles only to Tick; remember them so later
        // click-issued paths are clipped against the same static map.
        if (_obstacles.Count == 0 && unit.Obstacles.Count > 0) _obstacles = unit.Obstacles;
        var clipped = new Queue<Waypoint>();
        var cursor = unit.Position;
        foreach (var waypoint in path)
        {
            var hit = _obstacles
                .Select(candidate => (Meteor: candidate, Hit: FirstCircleIntersection(cursor, waypoint.Point, candidate, _config.ShipClearanceRadius)))
                .Where(candidate => candidate.Hit is not null)
                .OrderBy(candidate => candidate.Hit!.Value.Parameter)
                .FirstOrDefault();

            if (hit.Hit is { } intersection)
            {
                clipped.Enqueue(waypoint with { Point = intersection.Position });
                break;
            }

            var point = ClipToMap(waypoint.Point);
            clipped.Enqueue(waypoint with { Point = point });
            cursor = point;
        }

        unit.Path = clipped;
    }

    public void Tick(TimeSpan span) => Tick(span, null);

    public void Tick(TimeSpan span, IReadOnlyList<StaticMeteor>? obstacles)
    {
        if (span < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(span), span, "Тик не может быть отрицательным");
        }

        if (span == TimeSpan.Zero)
        {
            return;
        }

        if (obstacles is not null)
        {
            _obstacles = obstacles;
            foreach (var unit in _units.Values) unit.Obstacles = obstacles;
        }

        var seconds = span.TotalSeconds;
        foreach (var unit in _units.Values)
        {
            MoveUnit(unit, seconds);
        }
    }

    public ShipPosition PositionOf(MoveKey key) => Require(key).Position;

    public double FuelOf(MoveKey key) => Require(key).Fuel;

    /// <summary>
    /// Дозаправка вне обычного регена (спец-роль supply): добавляет топливо, но не выше бака
    /// (FuelCapacity). Вызывается сессией по дельтам политики; дефолт-контур движения её не касается.
    /// </summary>
    public void AddFuel(MoveKey key, double amount)
    {
        if (!double.IsFinite(amount) || amount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Количество топлива должно быть конечным и неотрицательным");
        }
        var unit = Require(key);
        unit.Fuel = Math.Min(_config.FuelCapacity, unit.Fuel + amount);
    }

    public bool IsMoving(MoveKey key) => Require(key).Path.Count > 0;

    private void MoveUnit(Unit unit, double seconds)
    {
        if (PushOutOfObstacles(unit))
        {
            unit.Path.Clear();
            unit.BlockedAt = null;
            unit.Fuel = Math.Min(_config.FuelCapacity, unit.Fuel + _config.FuelRegenPerSecond * seconds);
            return;
        }

        var remaining = seconds;
        double boostedTime = 0; // время на форсаже (жжёт топливо, без регена)
        double plainTime = 0;   // время в обычном ходу (регенерация)
        var burnedOut = false;  // бак опустел на текущем участке — форсаж до его конца выключен

        while (remaining > 0 && unit.Path.Count > 0)
        {
            var waypoint = unit.Path.Peek();
            var boost = waypoint.Afterburner && !burnedOut && unit.Fuel > 0;
            var speed = _config.BaseSpeedUnitsPerSecond
                        * unit.ClassMultiplier
                        * (boost ? _config.AfterburnerSpeedMultiplier : 1.0);
            var distance = unit.Position.DistanceTo(waypoint.Point);
            var obstacleHit = _obstacles
                .Select(obstacle => FirstCircleIntersection(unit.Position, waypoint.Point, obstacle, _config.ShipClearanceRadius))
                .Where(hit => hit is { Parameter: > 0 and < 1 })
                .OrderBy(hit => hit!.Value.Parameter)
                .FirstOrDefault();
            if (obstacleHit is { } hit)
            {
                distance = Math.Min(distance, hit.Position.DistanceTo(unit.Position));
                unit.BlockedAt = hit.Position;
            }
            var availableTravelTime = boost
                ? Math.Min(remaining, unit.Fuel / _config.AfterburnerFuelPerSecond)
                : remaining;
            var travel = Math.Min(speed * availableTravelTime, distance);
            var spent = speed > 0 ? travel / speed : 0;

            if (travel > 0)
            {
                if (obstacleHit is { } collision && collision.Parameter < 1
                    && unit.Position.DistanceTo(collision.Position) <= travel + 1e-8)
                {
                    unit.Position = collision.Position;
                    unit.Path.Clear();
                    unit.BlockedAt = null;
                    remaining = 0;
                }
                else
                {
                    unit.Position = unit.Position.StepToward(waypoint.Point, travel);
                }
                remaining -= spent;
                if (boost)
                {
                    boostedTime += spent;
                    unit.Fuel = Math.Max(0, unit.Fuel - _config.AfterburnerFuelPerSecond * spent);
                    if (unit.Fuel <= 0)
                    {
                        burnedOut = true; // топливо кончилось — до конца участка скорость к базовой
                    }
                }
                else
                {
                    plainTime += spent;
                }
            }

            if (unit.BlockedAt is { } blocked && unit.Position.DistanceTo(blocked) < 1e-5)
            {
                unit.Path.Clear(); // уткнулся в препятствие: маршрут прекращается, без повторного while
                unit.BlockedAt = null;
                plainTime += remaining;
                remaining = 0;
            }
            else if (unit.Position == waypoint.Point)
            {
                if (unit.Path.Count > 0) unit.Path.Dequeue(); // доехали до точки — снимаем её (дальше стоит)
            }
        }

        if (remaining > 0 && unit.Path.Count == 0)
        {
            plainTime += remaining; // стоит после участка (или с пустым путём): обычный ход — регенерация
        }

        if (plainTime > 0)
        {
            unit.Fuel = Math.Min(_config.FuelCapacity, unit.Fuel + _config.FuelRegenPerSecond * plainTime);
        }

        // boostedTime/plainTime намеренно не сохраняются: состояние корабля — позиция и бак
    }


    private bool PushOutOfObstacles(Unit unit)
    {
        var pushed = false;
        foreach (var obstacle in _obstacles)
        {
            var radius = obstacle.Radius + _config.ShipClearanceRadius;
            var offset = unit.Position - obstacle.Position;
            var distance = offset.Length();
            if (distance >= radius)
            {
                continue;
            }

            var direction = distance > 1e-12 ? offset.Scaled(1 / distance) : new ShipPosition(1, 0);
            unit.Position = obstacle.Position + direction.Scaled(radius + 1e-8);
            pushed = true;
        }

        return pushed;
    }

    private static (ShipPosition Position, double Parameter)? FirstCircleIntersection(
        ShipPosition start, ShipPosition target, StaticMeteor obstacle, double clearance)
    {
        var segment = target - start;
        var lengthSquared = segment.X * segment.X + segment.Y * segment.Y;
        if (lengthSquared <= 1e-20)
        {
            return null;
        }

        var radius = obstacle.Radius + clearance;
        var relative = start - obstacle.Position;
        var a = lengthSquared;
        var b = 2 * (relative.X * segment.X + relative.Y * segment.Y);
        var c = relative.X * relative.X + relative.Y * relative.Y - radius * radius;
        if (c <= 0)
        {
            var distance = relative.Length();
            var direction = distance > 1e-12 ? relative.Scaled(1 / distance) : new ShipPosition(1, 0);
            return (obstacle.Position + direction.Scaled(radius + 1e-8), 0);
        }

        var discriminant = b * b - 4 * a * c;
        if (discriminant < 0)
        {
            return null;
        }

        var t = (-b - Math.Sqrt(discriminant)) / (2 * a);
        if (t < 0 || t > 1)
        {
            return null;
        }

        return (start + segment.Scaled(t), t);
    }

    private static bool IsFinite(ShipPosition point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y);

    private ShipPosition ClipToMap(ShipPosition point) => new(
        Math.Clamp(point.X, 0, _config.MapWidth),
        Math.Clamp(point.Y, 0, _config.MapHeight));

    private Unit Require(MoveKey key) =>
        _units.TryGetValue(key, out var unit)
            ? unit
            : throw new InvalidOperationException($"Корабль {key} не зарегистрирован на карте");
}
