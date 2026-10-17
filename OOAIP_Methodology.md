# Методичка: Объектно-ориентированный анализ и проектирование (ООАиП)
## На примере учебного проекта RTS «Космические корабли»

---

## 1. Введение в ООАиП

**Объектно-ориентированный анализ и проектирование (ООАиП)** — это методология разработки программного обеспечения, основанная на представлении системы в виде взаимодействующих объектов, каждый из которых инкапсулирует данные и поведение.

### Ключевые концепции:
- **Объект** — экземпляр класса с конкретным состоянием
- **Класс** — шаблон для создания объектов
- **Интерфейс** — контракт поведения без реализации
- **Компонент** — независимый модуль системы

---

## 2. Четыре столпа ООП

### 2.1 Абстракция (Abstraction)

**Определение:** Выделение существенных характеристик объекта, игнорирование несущественных деталей.

**Пример из проекта — класс `ShipUnit`:**

```csharp
public sealed class ShipUnit
{
    public ShipId Id { get; }           // Идентификатор
    public string Class { get; }        // Тип корабля
    public int MaxHull { get; }         // Макс. корпус
    public int MaxShield { get; }       // Макс. щит
    public int Hull { get; private set; }    // Текущий корпус
    public int Shield { get; private set; }  // Текущий щит
    public bool Destroyed => Hull == 0;  // Абстракция состояния

    public int ReceiveDamage(int damage, int shieldAbsorption)
    {
        // Реализация логики получения урона
    }
}
```

**Что абстрагировано:**
- Корабль представлен как единая сущность с характеристиками
- Сложная логика урона скрыта за методом `ReceiveDamage`
- Состояние «уничтожен» вычисляется, а не хранится отдельно

---

### 2.2 Инкапсуляция (Encapsulation)

**Определение:** Сокрытие внутреннего состояния объекта и предоставление доступа только через контролируемый интерфейс.

**Пример 1 — защита состояния `ShipUnit`:**

```csharp
public sealed class ShipUnit
{
    // Только чтение снаружи
    public int Hull { get; private set; }
    public int Shield { get; private set; }

    // Изменение только через метод
    public int ReceiveDamage(int damage, int shieldAbsorption)
    {
        var absorbed = Math.Min(Math.Min(shieldAbsorption, Shield), damage);
        Shield -= absorbed;  // Модификация внутри класса
        var hullDamage = Math.Min(damage - absorbed, Hull);
        Hull = Math.Max(0, Hull - hullDamage);
        return hullDamage;
    }
}
```

**Пример 2 — инварианты в конструкторе:**

```csharp
public ShipUnit(ShipId id, string @class, int maxHull, int maxShield)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(@class);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHull);
    ArgumentOutOfRangeException.ThrowIfNegative(maxShield);
    // Инициализация только после проверки
}
```

**Преимущества:**
- Невозможно создать корабль с отрицательной живучестью
- Невозможно напрямую изменить `Hull` извне
- Логика урона централизована и тестируема

---

### 2.3 Наследование (Inheritance)

**Определение:** Создание новых классов на основе существующих с возможностью расширения или переопределения поведения.

**В проекте:** Наследование используется ограниченно — вместо него применяется **композиция**.

```csharp
// НЕ используется: ShipUnit : Entity
// Вместо этого — композиция:
public sealed class Fleet
{
    private readonly List<ShipUnit> _ships;  // Композиция
    public IReadOnlyList<ShipUnit> Ships => _ships;
}
```

**Почему композиция лучше наследования здесь:**
- Флот «содержит» корабли, а не «является» кораблём
- Гибкость: можно менять состав флота динамически
- Тестируемость: легче заменить зависимости

---

### 2.4 Полиморфизм (Polymorphism)

**Определение:** Способность объектов разных классов реагировать на одни и те же сообщения различным образом.

**Пример из проекта — интерфейсы:**

```csharp
// Контракт, не зависящий от реализации
public interface ICombatService
{
    Battle Start(MatchId match, Fleet teamA, Fleet teamB);
    BattleTickResult Tick(Battle battle);
}

// Реализация может быть разной
public sealed class CombatService : ICombatService { ... }
// Возможна: MockCombatService : ICombatService для тестов
```

**Преимущество:** Код, использующий `ICombatService`, не зависит от конкретной реализации.

---

## 3. Принципы SOLID

### 3.1 S — Single Responsibility Principle (Принцип единственной ответственности)

**Каждый класс должен иметь одну причину для изменения.**

| Класс | Ответственность |
|-------|-----------------|
| `ShipUnit` | Состояние и поведение отдельного корабля |
| `Fleet` | Управление группой кораблей |
| `LobbyService` | Оркестрация подбора матчей |
| `CombatService` | Оркестрация боевых тиков |
| `BalanceConfig` | Хранение игровых констант |

**Антипример, которого избегали:**
```csharp
// Плохо: один класс делает всё
public class GameManager  // НЕ используется в проекте
{
    void JoinQueue() { ... }
    void CalculateDamage() { ... }
    void UpdateRating() { ... }
}
```

---

### 3.2 O — Open/Closed Principle (Принцип открытости/закрытости)

**Сущности открыты для расширения, закрыты для модификации.**

**Пример:** `BalanceConfig` позволяет менять правила без изменения кода сервисов.

```csharp
public sealed record BalanceConfig
{
    public int BaseDamagePerTick { get; }
    public int ShieldAbsorbsPerTick { get; }
    // Новая конфигурация = новый объект, новое поведение
}

// Сервис принимает конфигурацию
public CombatService(BalanceConfig config) { ... }
```

---

### 3.3 L — Liskov Substitution Principle (Принцип подстановки Барбары Лисков)

**Объекты подклассов должны быть взаимозаменяемы с объектами базовых классов.**

**В проекте:** Использование `record` для неизменяемых данных.

```csharp
public sealed record PlayerRating(PlayerId Player, int Points, int Wins, int Losses)
{
    // Создаёт НОВЫЙ объект вместо изменения существующего
    public PlayerRating Win(int points) => 
        this with { Points = Points + points, Wins = Wins + 1 };
}
```

**Преимущество:** Нет риска случайного изменения рейтинга — всегда создаётся новое состояние.

---

### 3.4 I — Interface Segregation Principle (Принцип разделения интерфейсов)

**Клиенты не должны зависеть от методов, которые они не используют.**

**Пример из проекта:**

```csharp
// Разделённые интерфейсы вместо одного большого
public interface IMatchmakingService { ... }
public interface IFleetRegistry { ... }
public interface ICombatService { ... }
public interface IRatingRepository { ... }

// НЕ используется: один "God interface"
// public interface IGameService { Join(); Fight(); Rate(); ... }
```

---

### 3.5 D — Dependency Inversion Principle (Принцип инверсии зависимостей)

**Зависимость от абстракций, а не от конкретных реализаций.**

**Пример:**

```csharp
// Сервис зависит от абстракции
public sealed class LobbyService : IMatchmakingService
{
    private readonly BalanceConfig _config;  // Абстракция конфигурации
    ...
}

// Фабрика создаёт зависимости
public interface IDomainFactory
{
    IMatchmakingService CreateLobby(BalanceConfig config);
    ICombatService CreateCombat(BalanceConfig config);
}
```

---

## 4. Паттерны проектирования

### 4.1 Фабричный метод (Factory Method)

**Назначение:** Централизованное создание объектов с валидацией.

```csharp
public sealed record BalanceConfig
{
    public static BalanceConfig Default => new();
    
    public BalanceConfig(TimeSpan? readyTimeout = null, ...)
    {
        // Валидация при создании
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(...);
    }
}
```

---

### 4.2 Репозиторий (Repository)

**Назначение:** Абстракция над хранением данных.

```csharp
public interface IRatingRepository
{
    PlayerRating GetOrCreate(PlayerId player);
    (PlayerRating Winner, PlayerRating Loser) RecordOutcome(BattleOutcome outcome);
}

// Реализация: InMemoryRatingRepository
// Возможна: SqlRatingRepository, RedisRatingRepository
```

---

### 4.3 Сервисный слой (Service Layer)

**Назначение:** Оркестрация операций между доменными объектами.

```csharp
public sealed class CombatService : ICombatService
{
    public BattleTickResult Tick(Battle battle)
    {
        // Сервис координирует, но не содержит бизнес-правил
        var damageToB = battle.TeamA.FireAt(...);
        var damageToA = battle.TeamB.FireAt(...);
        return new BattleTickResult(battle, damageToA, damageToB);
    }
}
```

**Разделение ответственностей:**
- `ShipUnit` знает, как получать урон
- `Fleet` знает, как выбирать цель и формировать залп
- `CombatService` знает, когда вызывать эти операции

---

### 4.4 Команда (Command)

**Назначение:** Инкапсуляция запроса как объекта.

```csharp
// Команды выражены методами доменных объектов
public sealed class Fleet
{
    public int FireAt(Fleet defender, int damagePerShip, int shieldAbsorption)
    {
        var target = defender._ships.First(s => !s.Destroyed);
        var volley = _ships.Count(s => !s.Destroyed) * damagePerShip;
        return target.ReceiveDamage(volley, shieldAbsorption);
    }
}

// Использование
battle.TeamA.FireAt(battle.TeamB, config.BaseDamagePerTick, ...);
```

---

## 5. Доменно-ориентированное проектирование (DDD)

### 5.1 Сущности (Entities)

**Определение:** Объекты с идентичностью, которая сохраняется во времени.

```csharp
public sealed class Fleet  // Сущность: уникальна по Owner + Match
{
    public PlayerId Owner { get; }  // Часть идентичности
    public Team Team { get; }     // Часть идентичности
}
```

### 5.2 Объекты-значения (Value Objects)

**Определение:** Объекты без идентичности, определяемые своими атрибутами.

```csharp
public sealed record Battle(  // Value Object: идентичен, если поля равны
    MatchId Match, 
    Fleet TeamA, 
    Fleet TeamB)
{
    public bool IsOver => TeamA.IsWiped || TeamB.IsWiped;
}

public sealed record BattleTickResult(Battle Battle, int HullDamageToTeamA, int HullDamageToTeamB);
```

### 5.3 Агрегаты (Aggregates)

**Определение:** Группа связанных объектов, рассматриваемая как единое целое.

```csharp
// Fleet — агрегат корня
public sealed class Fleet
{
    private readonly List<ShipUnit> _ships;  // Внутренние объекты
    
    // Доступ только через методы агрегата
    public int FireAt(Fleet defender, ...) { ... }
    public bool IsWiped => _ships.All(s => s.Destroyed);
}
```

### 5.4 Инварианты (Invariants)

**Определение:** Бизнес-правила, которые всегда должны выполняться.

```csharp
// Инвариант: флот не может быть пустым
public Fleet(PlayerId owner, Team team, IEnumerable<ShipUnit> ships)
{
    if (_ships.Count == 0) 
        throw new ArgumentException("Флот должен содержать хотя бы один корабль");
}

// Инвариант: победитель и проигравший различны
public BattleOutcome(PlayerId winner, PlayerId loser)
{
    if (winner == loser) 
        throw new ArgumentException("Победитель и проигравший должны различаться");
}
```

---

## 6. Event Storming → Код

### Связь с нотацией Event Storming:

| Элемент Event Storming | Реализация в коде | Пример |
|------------------------|-------------------|--------|
| **Команда (Command)** | Метод сервиса/сущности | `Lobby.Ready(player)` |
| **Событие (Event)** | Результат операции | `Match` с новым `ReadyState` |
| **Агрегат (Aggregate)** | Класс с инвариантами | `Fleet`, `Lobby` |
| **Политика (Policy)** | Правила в сервисе | `CombatService.Tick()` |
| **Чтение (Read Model)** | DTO/record | `BattleTickResult` |

---

## 7. Практические рекомендации

### 7.1 Проектирование классов

1. **Начинайте с поведения, не с данных:**
   ```csharp
   // Плохо: просто контейнер данных
   public class ShipData { public int Hull; public int Shield; }
   
   // Хорошо: инкапсулированное поведение
   public sealed class ShipUnit { ... public int ReceiveDamage(...) ... }
   ```

2. **Используйте `sealed` по умолчанию:**
   ```csharp
   public sealed class Fleet { ... }  // Запрещает наследование
   ```

3. **Предпочитайте `record` для неизменяемых данных:**
   ```csharp
   public sealed record PlayerRating(...);  // Value object
   ```

### 7.2 Тестирование

Тесты — это поведенческая документация:

```csharp
[Fact]
public void Ship_WithZeroHull_IsDestroyed()
{
    var ship = new ShipUnit(new ShipId("s1"), "Fighter", 10, 5);
    ship.ReceiveDamage(100, 0);  // Больше, чем максимум
    
    Assert.True(ship.Destroyed);
    Assert.Equal(0, ship.Hull);
}
```

### 7.3 Контракты

Всегда проверяйте аргументы:

```csharp
public int ReceiveDamage(int damage, int shieldAbsorption)
{
    ArgumentOutOfRangeException.ThrowIfNegative(damage);
    ArgumentOutOfRangeException.ThrowIfNegative(shieldAbsorption);
    // ...
}
```

---

## 8. Итоговая архитектура

```
┌─────────────────────────────────────────────────────────┐
│                    Domain Layer                          │
│  ┌──────────┐  ┌──────────┐  ┌──────────┐  ┌─────────┐ │
│  │ ShipUnit   │  │ Fleet    │  │ Lobby    │  │ Battle  │ │
│  │ (Entity)   │  │(Aggregate)│  │(Aggregate)│  │(Value)  │ │
│  └─────┬──────┘  └─────┬──────┘  └─────┬──────┘  └─────┬───┘ │
│        └─────────────────┴─────────────────┴───────────────┘
│                           │
│  ┌────────────────────────┴────────────────────────┐
│  │              Domain Services                      │
│  │  ┌─────────────┐ ┌─────────────┐ ┌────────────┐ │
│  │  │ LobbyService│ │CombatService│ │RatingRepository│
│  │  └─────────────┘ └─────────────┘ └────────────┘ │
│  └─────────────────────────────────────────────────┘
│                           │
│                    ┌────────┴────────┐
│                    │  BalanceConfig  │
│                    │  (Configuration)│
│                    └─────────────────┘
└─────────────────────────────────────────────────────────┘
```

---

## Список литературы

1. Эванс Э. «Предметно-ориентированное проектирование (DDD)»
2. Мартин Р. «Чистый код» (главы об ООП)
3. Фаулер М. «Архитектура корпоративных приложений»
4. Event Storming — https://www.eventstorming.com/
5. Принципы SOLID — https://ru.wikipedia.org/wiki/SOLID

---

*Сгенерировано автоматически на основе кода проекта TopDownRts v2*
