namespace Rts.Domain;

public enum StaticMeteorType { Rocky }

/// <summary>Неподвижное препятствие на карте.</summary>
public sealed record StaticMeteor(ShipPosition Position, double Radius, StaticMeteorType Type);

/// <summary>Проходящий по карте метеорит. HitShips обеспечивает ровно один контакт на корабль.</summary>
public sealed class FlyingMeteor
{
    private readonly HashSet<MoveKey> _hitShips = new();
    public FlyingMeteor(long id, ShipPosition position, double radius, ShipPosition velocity, double damage)
    { Id = id; Position = position; InitialPosition = position; Radius = radius; Velocity = velocity; Damage = damage; }
    public long Id { get; }
    public ShipPosition Position { get; private set; }
    internal ShipPosition InitialPosition { get; }
    public double Radius { get; }
    public ShipPosition Velocity { get; }
    public double Damage { get; }
    internal bool HasHit(MoveKey key) => _hitShips.Contains(key);
    internal void MarkHit(MoveKey key) => _hitShips.Add(key);
    internal void Advance(double seconds) => Position += Velocity.Scaled(seconds);
}

public sealed record MeteorState(long Id, ShipPosition Position, double Radius);

/// <summary>Посевная генерация статичных метеоритов и выпуск пролетающих за краем карты.</summary>
public sealed class MeteorField
{
    private readonly MovementConfig _config;
    private Random _random;
    private List<StaticMeteor> _static;
    private readonly List<FlyingMeteor> _flying = new();
    private double _untilSpawn;
    private long _nextId;

    public MeteorField(MovementConfig config, IEnumerable<ShipPosition>? startPositions = null)
    {
        Validate(config);
        _config = config;
        _random = new Random(config.MeteorSeed);
        _static = Generate(config, startPositions ?? Array.Empty<ShipPosition>(), _random);
        _untilSpawn = config.MeteorSpawnIntervalSeconds;
    }

    public MeteorField(MovementConfig config, IReadOnlyList<StaticMeteor> staticMeteors, IEnumerable<ShipPosition>? startPositions = null)
    {
        Validate(config);
        _config = config;
        _random = new Random(config.MeteorSeed);
        _static = staticMeteors.ToList();
        _untilSpawn = config.MeteorSpawnIntervalSeconds;
    }

    public IReadOnlyList<StaticMeteor> StaticMeteors => _static;
    public IReadOnlyList<FlyingMeteor> FlyingMeteors => _flying;
    public void AddFlying(FlyingMeteor meteor) => _flying.Add(meteor);

    public void RegenerateStaticMeteors(IEnumerable<ShipPosition> startPositions)
    {
        _random = new Random(_config.MeteorSeed);
        _static = Generate(_config, startPositions, _random);
    }

    private static void Validate(MovementConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.MeteorStaticCount < 0 || config.MeteorStaticCount > MovementConfig.MaximumMeteorStaticCount) throw new ArgumentOutOfRangeException(nameof(config.MeteorStaticCount));
        RequirePositive(config.MeteorRadius, nameof(config.MeteorRadius));
        RequireNonNegative(config.MeteorDamage, nameof(config.MeteorDamage));
        RequirePositive(config.MeteorSpeed, nameof(config.MeteorSpeed));
        RequireRange(config.MeteorMinSpeed, config.MeteorMaxSpeed,
            MovementConfig.MinimumMeteorFlightSpeed, MovementConfig.MaximumMeteorFlightSpeed,
            nameof(config.MeteorMinSpeed), nameof(config.MeteorMaxSpeed));
        RequireRange(config.MeteorMinFlightRadius, config.MeteorMaxFlightRadius,
            MovementConfig.MinimumMeteorFlightRadius, MovementConfig.MaximumMeteorFlightRadius,
            nameof(config.MeteorMinFlightRadius), nameof(config.MeteorMaxFlightRadius));
        if (!double.IsFinite(config.MeteorSpawnIntervalSeconds) || config.MeteorSpawnIntervalSeconds < MovementConfig.MinimumMeteorSpawnIntervalSeconds) throw new ArgumentOutOfRangeException(nameof(config.MeteorSpawnIntervalSeconds));
        RequireNonNegative(config.MeteorFlightRadius, nameof(config.MeteorFlightRadius));
    }

    private static void RequirePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(name);
    }

    private static void RequireNonNegative(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(name);
    }

    private static void RequireRange(double min, double max, double lowerBound, double upperBound, string minName, string maxName)
    {
        if (!double.IsFinite(min) || min < lowerBound || min > upperBound) throw new ArgumentOutOfRangeException(minName);
        if (!double.IsFinite(max) || max < min || max > upperBound) throw new ArgumentOutOfRangeException(maxName);
    }

    public static IReadOnlyList<StaticMeteor> Generate(MovementConfig config, IEnumerable<ShipPosition> startPositions)
    {
        ArgumentNullException.ThrowIfNull(config);
        Validate(config);
        return Generate(config, startPositions, new Random(config.MeteorSeed));
    }

    private static List<StaticMeteor> Generate(MovementConfig config, IEnumerable<ShipPosition> startPositions, Random random)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.MeteorStaticCount < 0 || config.MeteorStaticCount > MovementConfig.MaximumMeteorStaticCount)
            throw new ArgumentOutOfRangeException(nameof(config.MeteorStaticCount));
        var starts = startPositions.ToArray();
        var bases = config.BasePoints.OrderBy(p => (int)p.Key).Select(p => p.Value).ToArray();
        var placed = new List<StaticMeteor>();
        // Ограниченный поиск: сложная карта уменьшает итоговое количество вместо зависания.
        var attemptBudget = Math.Min(100_000L, Math.Max(100L, (long)config.MeteorStaticCount * 200L));
        for (long i = 0; i < attemptBudget && placed.Count < config.MeteorStaticCount; i++)
        {
            var point = new ShipPosition(random.NextDouble() * config.MapWidth, random.NextDouble() * config.MapHeight);
            if (bases.Any(b => point.DistanceTo(b) <= config.BaseZoneRadius + config.MeteorRadius)
                || starts.Any(p => point.DistanceTo(p) <= config.MeteorRadius)
                || placed.Any(m => point.DistanceTo(m.Position) <= config.MeteorRadius * 2)) continue;
            placed.Add(new StaticMeteor(point, config.MeteorRadius, StaticMeteorType.Rocky));
        }
        return placed;
    }

    public void Tick(TimeSpan elapsed, IReadOnlyDictionary<MoveKey, (ShipUnit Ship, ShipPosition Position)> ships,
        IReadOnlyDictionary<MoveKey, ShipPosition>? previousShipPositions = null)
    {
        var seconds = elapsed.TotalSeconds;
        foreach (var meteor in _flying.ToArray())
        {
            var previous = meteor.Position;
            meteor.Advance(seconds);
            foreach (var (key, (ship, position)) in ships.OrderBy(p => p.Key.Owner.Value, StringComparer.Ordinal).ThenBy(p => p.Key.Ship.Value, StringComparer.Ordinal))
            {
                var previousShip = previousShipPositions is not null && previousShipPositions.TryGetValue(key, out var oldPosition) ? oldPosition : position;
                var relativeStart = previous - previousShip;
                var relativeEnd = meteor.Position - position;
                if (ship.Destroyed || meteor.HasHit(key) || DistanceToSegment(ShipPosition.Zero, relativeStart, relativeEnd) > meteor.Radius + 1) continue;
                ship.ApplyDamage((int)Math.Ceiling(meteor.Damage), 0);
                meteor.MarkHit(key);
            }
        }
        var cleanupMargin = _config.MeteorMaxFlightRadius;
        _flying.RemoveAll(m => m.Position.X < -cleanupMargin || m.Position.X > _config.MapWidth + cleanupMargin
            || m.Position.Y < -cleanupMargin || m.Position.Y > _config.MapHeight + cleanupMargin);
        _untilSpawn -= seconds;
        var spawned = 0;
        while (_untilSpawn <= 0 && spawned < MovementConfig.MaximumMeteorSpawnsPerTick)
        {
            Spawn();
            spawned++;
            _untilSpawn += _config.MeteorSpawnIntervalSeconds;
        }
        // Excess backlog is intentionally dropped so every subsequent tick starts with bounded work.
        if (_untilSpawn <= 0)
        {
            _untilSpawn = _config.MeteorSpawnIntervalSeconds;
        }
    }

    public IReadOnlyList<MeteorState> FlyingSnapshot() => _flying.Select(m => new MeteorState(m.Id, m.Position, m.Radius)).ToArray();

    private void Spawn()
    {
        var radius = Between(_config.MeteorMinFlightRadius, _config.MeteorMaxFlightRadius);
        var speed = Between(_config.MeteorMinSpeed, _config.MeteorMaxSpeed);
        var edge = _random.NextDouble();
        var side = _random.Next(4);
        var margin = radius + 1;
        var (position, inward) = side switch
        {
            0 => (new ShipPosition(-margin, edge * _config.MapHeight), new ShipPosition(1, 0)),
            1 => (new ShipPosition(_config.MapWidth + margin, edge * _config.MapHeight), new ShipPosition(-1, 0)),
            2 => (new ShipPosition(edge * _config.MapWidth, -margin), new ShipPosition(0, 1)),
            _ => (new ShipPosition(edge * _config.MapWidth, _config.MapHeight + margin), new ShipPosition(0, -1))
        };
        var angle = (_random.NextDouble() - 0.5) * Math.PI;
        var direction = new ShipPosition(
            inward.X * Math.Cos(angle) - inward.Y * Math.Sin(angle),
            inward.X * Math.Sin(angle) + inward.Y * Math.Cos(angle));
        // Base damage scales linearly with radius relative to the reference radius.
        // Опорный радиус — legacy meteorFlightRadius (валидация требует > 0); страховка на случай
        // конфигурации, собранной в обход валидатора, — делить на ноль нельзя.
        var referenceRadius = _config.MeteorFlightRadius > 0
            ? _config.MeteorFlightRadius
            : Math.Max(_config.MeteorMinFlightRadius, _config.MeteorMaxFlightRadius);
        var damage = referenceRadius > 0
            ? _config.MeteorDamage * (radius / referenceRadius)
            : _config.MeteorDamage;
        _flying.Add(new FlyingMeteor(++_nextId, position, radius, direction.Scaled(speed), damage));
    }

    private double Between(double min, double max) => min + _random.NextDouble() * (max - min);

    private static double DistanceToSegment(ShipPosition point, ShipPosition start, ShipPosition end)
    {
        var segment = end - start; var lengthSquared = segment.X * segment.X + segment.Y * segment.Y;
        if (lengthSquared == 0) return point.DistanceTo(start);
        var t = Math.Clamp(((point.X-start.X)*segment.X+(point.Y-start.Y)*segment.Y)/lengthSquared, 0, 1);
        return point.DistanceTo(start + segment.Scaled(t));
    }
}
