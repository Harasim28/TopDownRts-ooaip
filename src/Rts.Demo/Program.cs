using System.Globalization;
using System.Text;
using Rts.Config;
using Rts.Domain;

namespace Rts.Demo;

internal static class Program
{
    private static volatile bool InputClosed;

    private static readonly PlayerId[] Players =
    {
        new("Команда-A1"), new("Команда-A2"), new("Команда-B1"), new("Команда-B2")
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 1 && args[0] == "--help")
        {
            Console.WriteLine("Использование: Rts.Demo [--selftest [число-тиков]]");
            Console.WriteLine("Интерактивно: player <1-4>, ship <S1|S2|S3>, move <X> <Y> [burn], concede, status, help, quit.");
            return 0;
        }
        var selfTestTicks = ParseSelfTest(args);
        if (selfTestTicks < 0)
        {
            Console.Error.WriteLine("Использование: Rts.Demo [--selftest [число-тиков]]");
            return 2;
        }

        try
        {
            var config = LoadRules();
            var (session, ratings) = CreateGame(config);
            if (selfTestTicks > 0)
            {
                for (var i = 0; i < selfTestTicks && !session.IsOver; i++)
                    session.Tick(TimeSpan.FromMilliseconds(config.Movement.TickIntervalMilliseconds));
                PrintState(session.GetState(), config.Movement, selfTestTicks, new Dictionary<(PlayerId, ShipId), ShipPosition>(), clear: false);
                if (session.IsOver) PrintResult(session.GetState(), ratings);
                else Console.WriteLine($"Партия продолжается после {selfTestTicks} тестовых тиков.");
                return 0;
            }

            RunInteractive(session, config.Movement, ratings);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Не удалось запустить демо: {FriendlyError(ex)}");
            return 1;
        }
    }

    private static int ParseSelfTest(string[] args)
    {
        if (args.Length == 0) return 0;
        if (args[0] != "--selftest" || args.Length > 2) return -1;
        if (args.Length == 1) return 6;
        return int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks > 0
            ? ticks
            : -1;
    }

    private static RulesConfig LoadRules()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "rules.example.json"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/rules.example.json")),
            Path.Combine(Directory.GetCurrentDirectory(), "docs", "rules.example.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "docs", "rules.example.json"),
        };
        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
        {
            Console.WriteLine("Файл правил не найден — используются правила по умолчанию.");
            return new RulesConfig();
        }

        try
        {
            var rules = RulesConfig.Load(path);
            Console.WriteLine($"Правила загружены: {path}");
            return rules;
        }
        catch (RulesConfigException ex)
        {
            Console.WriteLine($"Не удалось прочитать правила ({ex.Message}); используются правила по умолчанию.");
            return new RulesConfig();
        }
    }

    private static (IGameSession Session, IRatingRepository Ratings) CreateGame(RulesConfig config)
    {
        var balance = new BalanceConfig();
        var ratingPolicy = new EloPolicy(config.Rating);
        var ratings = new EloRatingRepository(ratingPolicy);
        var rooms = new RoomService();
        var created = rooms.CreateRoom(Players[0]);
        foreach (var player in Players.Skip(1)) rooms.Join(created.Room.Id, player);

        var session = GameSessionService.StartFromRoom(
            rooms, created.Room.Id, config.Mode, balance, config.Movement,
            ratingPolicy: ratingPolicy, policyRatings: ratings);

        // Стандартные флоты укладываются в 100 закупочных очков на игрока.
        foreach (var player in Players)
        {
            var fleet = new[]
            {
                new ShipUnit(new ShipId("S1"), "medium", 80, 40),
                new ShipUnit(new ShipId("S2"), "light", 50, 20),
                new ShipUnit(new ShipId("S3"), "scout", 30, 10),
            };
            session.SetFleet(player, fleet);
            session.ConfirmFleet(player);
        }

        Console.WriteLine("Комната создана: 4 локальных игрока, составы выставлены и подтверждены.");
        Console.WriteLine("Игроки: 1=A1 (капитан), 2=A2, 3=B1 (капитан), 4=B2.");
        return (session, ratings);
    }

    private static void RunInteractive(IGameSession session, MovementConfig movement, IRatingRepository ratings)
    {
        var tickLength = TimeSpan.FromMilliseconds(movement.TickIntervalMilliseconds);
        var selectedPlayer = Players[0];
        var selectedShip = new ShipId("S1");
        var commandLine = new StringBuilder();
        var routes = new Dictionary<(PlayerId Player, ShipId Ship), ShipPosition>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var nextTick = clock.Elapsed;
        // Минус одна секунда вместо TimeSpan.MinValue: вычитание из MinValue переполняет TimeSpan.
        var lastRender = TimeSpan.FromSeconds(-1);
        var inputEnded = false;
        var requestedExit = false;
        var currentTick = 0;

        // При перенаправлённом вводе (сценарий, пайп) читаем строки в фоне, чтобы проверить демо без клавиатуры.
        var commandQueue = new System.Collections.Concurrent.ConcurrentQueue<string>();
        // volatile: флаг пишет поток-читатель, читает игровой цикл.
        InputClosed = false;
        if (Console.IsInputRedirected)
        {
            var reader = new System.Threading.Thread(() =>
            {
                string? line;
                while ((line = Console.In.ReadLine()) is not null) commandQueue.Enqueue(line);
                InputClosed = true;
            })
            { IsBackground = true };
            reader.Start();
        }

        Console.WriteLine($"Введите 'help' для списка команд. Симуляция идёт с шагом {movement.TickIntervalMilliseconds} мс; ввод не останавливает время.");
        while (!session.IsOver && !requestedExit)
        {
            while (!inputEnded && !Console.IsInputRedirected && Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();
                    ExecuteCommand(commandLine, session, ref selectedPlayer, ref selectedShip, movement, routes, currentTick, ref requestedExit);
                    lastRender = TimeSpan.FromSeconds(-1);
                }
                else if (key.Key == ConsoleKey.Backspace)
                {
                    if (commandLine.Length > 0)
                    {
                        commandLine.Length--;
                        Console.Write("\b \b");
                    }
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    Console.Write(key.KeyChar);
                    commandLine.Append(key.KeyChar);
                }
            }

            if (Console.IsInputRedirected)
            {
                while (commandQueue.TryDequeue(out var queued))
                {
                    ExecuteCommand(new StringBuilder(queued), session, ref selectedPlayer, ref selectedShip, movement, routes, currentTick, ref requestedExit);
                    lastRender = TimeSpan.FromSeconds(-1);
                }

                if (InputClosed && !inputEnded)                {
                    inputEnded = true;
                    Console.WriteLine("\nВвод завершён; игра продолжается до исхода (Ctrl+C для выхода).");
                }
            }

            var now = clock.Elapsed;
            // Ограничение догоняющих тиков: после подвисания не догоняем пачкой, а начинаем от текущего момента.
            var catchUp = 0;
            while (now >= nextTick && !session.IsOver && catchUp++ < 10)
            {
                session.Tick(tickLength);
                currentTick++;
                nextTick += tickLength;
            }

            // Если отставание осталось — не копим долг, догоняем от текущего момента.
            if (now >= nextTick) nextTick = now + tickLength;

            if (now - lastRender >= TimeSpan.FromSeconds(1))
            {
                PrintState(session.GetState(), movement, currentTick, routes, clear: true);
                Console.Write($"Команда> {commandLine}");
                lastRender = now;
            }
            Thread.Sleep(25);
        }

        PrintState(session.GetState(), movement, currentTick, routes, clear: false);
        if (session.IsOver) PrintResult(session.GetState(), ratings);
        else Console.WriteLine("Демо остановлено по команде quit.");
    }

    private static void ExecuteCommand(StringBuilder input, IGameSession session, ref PlayerId selectedPlayer,
        ref ShipId selectedShip, MovementConfig movement, Dictionary<(PlayerId Player, ShipId Ship), ShipPosition> routes,
        int currentTick, ref bool requestedExit)
    {
        // Командная строка накапливается посимвольно без блокирующего Console.ReadLine.
        var line = input.ToString().Trim();
        input.Clear();
        if (line.Length == 0) return;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        try
        {
            switch (parts[0].ToLowerInvariant())
            {
                case "help": case "?":
                    Console.WriteLine("Команды: player <1-4> | ship <S1|S2|S3> | move <X> <Y> [burn] | concede | status | help | quit");
                    Console.WriteLine("Пример: ship S2, затем move 1000 1000; координаты — игровые единицы, burn включает форсаж.");
                    break;
                case "player" when parts.Length == 2 && int.TryParse(parts[1], out var number) && number is >= 1 and <= 4:
                    selectedPlayer = Players[number - 1];
                    Console.WriteLine($"Выбран игрок {number}: {selectedPlayer.Value}.");
                    break;
                case "ship" when parts.Length == 2:
                    if (parts[1] is not ("S1" or "S2" or "S3"))
                    {
                        Console.WriteLine("В демонстрационном составе доступны S1, S2 и S3.");
                        break;
                    }
                    selectedShip = new ShipId(parts[1]);
                    Console.WriteLine($"Выбран корабль {selectedShip.Value} игрока {selectedPlayer.Value}.");
                    break;
                case "move" when parts.Length is 3 or 4:
                    if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                        !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                        !double.IsFinite(x) || !double.IsFinite(y) ||
                        (parts.Length == 4 && !parts[3].Equals("burn", StringComparison.OrdinalIgnoreCase)))
                    {
                        Console.WriteLine("Введите move <X> <Y> [burn], например: move 1000 1000.");
                        break;
                    }
                    if (x < 0 || y < 0 || x > movement.MapWidth || y > movement.MapHeight)
                    {
                        Console.WriteLine($"Точка вне карты: X от 0 до {movement.MapWidth:0}, Y от 0 до {movement.MapHeight:0}.");
                        break;
                    }
                    var target = new ShipPosition(x, y);
                    session.SetPath(selectedPlayer, selectedShip, new[] { new Waypoint(target, parts.Length == 4) });
                    routes[(selectedPlayer, selectedShip)] = target;
                    Console.WriteLine($"Маршрут {selectedShip.Value} игрока {selectedPlayer.Value} установлен на ({x:0}, {y:0}).");
                    break;
                case "concede" when parts.Length == 1:
                    session.Concede(selectedPlayer);
                    Console.WriteLine($"Игрок {selectedPlayer.Value} сдался.");
                    break;
                case "status" when parts.Length == 1:
                    PrintState(session.GetState(), movement, currentTick, routes, clear: false);
                    break;
                case "quit" when parts.Length == 1:
                    requestedExit = true;
                    break;
                default:
                    Console.WriteLine("Неизвестная команда или аргументы. Введите help.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Команда не выполнена: {FriendlyError(ex)}");
        }
    }

    private static void PrintState(GameSessionState state, MovementConfig movement, int tick,
        IReadOnlyDictionary<(PlayerId Player, ShipId Ship), ShipPosition> routes, bool clear)
    {
        if (clear && !Console.IsOutputRedirected) Console.Clear();
        Console.WriteLine($"Тик {tick} | Исход: {state.Outcome} | Очки A {state.ScoreTeamA:0.0} — B {state.ScoreTeamB:0.0}");
        const int width = 61, height = 13;
        var canvas = Enumerable.Range(0, height).Select(_ => Enumerable.Repeat(' ', width).ToArray()).ToArray();
        void Put(double x, double y, char symbol)
        {
            var col = (int)Math.Round(Math.Clamp(x / movement.MapWidth, 0, 1) * (width - 1));
            var row = (int)Math.Round(Math.Clamp(y / movement.MapHeight, 0, 1) * (height - 1));
            canvas[row][col] = symbol;
        }

        foreach (var baseState in state.Bases)
        {
            var point = movement.BasePoints[baseState.Base];
            Put(point.X, point.Y, baseState.Base switch { BaseId.HomeA => 'A', BaseId.HomeB => 'B', _ => 'C' });
        }
        foreach (var ship in state.Ships)
        {
            if (routes.TryGetValue((ship.Player, ship.Ship), out var target))
            {
                var steps = 24;
                for (var i = 0; i <= steps; i++)
                {
                    var ratio = (double)i / steps;
                    var x = ship.Position.X + (target.X - ship.Position.X) * ratio;
                    var y = ship.Position.Y + (target.Y - ship.Position.Y) * ratio;
                    Put(x, y, '-');
                }
            }
            if (ship.Alive) Put(ship.Position.X, ship.Position.Y, ship.Team.Index == 0 ? 'a' : 'b');
        }
        foreach (var row in canvas) Console.WriteLine("|" + new string(row) + "|");
        Console.WriteLine("Базы: A=дом A, C=центр, B=дом B; корабли: a=команда A, b=команда B; маршруты: -.");
        Console.WriteLine("Маршрутные цели: " + (routes.Count == 0 ? "нет" : string.Join("; ", routes.Select(r => $"{r.Key.Player.Value}/{r.Key.Ship.Value}→({r.Value.X:0},{r.Value.Y:0})"))));
        foreach (var team in new byte[] { 0, 1 })
        {
            Console.WriteLine($"Команда {(team == 0 ? "A" : "B")}: контроль баз {string.Join(", ", state.Bases.Select(b => $"{b.Base}={CaptureText(b)}"))}");
            foreach (var ship in state.Ships.Where(s => s.Team.Index == team))
                Console.WriteLine($"  {ship.Player.Value}/{ship.Ship.Value} {ship.Class}: ({ship.Position.X:0},{ship.Position.Y:0}) топливо {ship.Fuel:0.0}, корпус {ship.Hull}, {(ship.Alive ? "боеспособен" : "уничтожен")}");
        }
    }

    private static string CaptureText(SessionBaseState state)
    {
        var owner = state.Owner is null ? "нейтр." : state.Owner.Value.Index == 0 ? "A" : "B";
        var capture = state.Capturing is null ? "нет захвата" : $"захват {(state.Capturing.Value.Index == 0 ? "A" : "B")} {state.CaptureProgressSeconds:0.0}с";
        return $"владелец {owner}, {capture}";
    }

    private static void PrintResult(GameSessionState state, IRatingRepository ratings)
    {
        var winner = state.Winner is null ? state.Outcome == SessionOutcome.Draw ? "нет (ничья)" : "не определён" : state.Winner.Value.Index == 0 ? "команда A" : "команда B";
        Console.WriteLine($"ИТОГ: {state.Outcome}; победитель: {winner}");
        foreach (var player in Players)
        {
            var rating = ratings.GetOrCreate(player);
            Console.WriteLine($"Рейтинг {player.Value}: {rating.Points} очков, побед {rating.Wins}, поражений {rating.Losses}.");
        }
    }

    private static string FriendlyError(Exception ex) => ex switch
    {
        ArgumentException => ex.Message,
        InvalidOperationException => ex.Message,
        _ => ex.Message
    };
}
