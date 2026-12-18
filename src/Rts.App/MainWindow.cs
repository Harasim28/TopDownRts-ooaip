using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Rts.Config;
using Rts.Domain;

namespace Rts.App;

internal sealed class MainWindow : Window
{
    private readonly GameClient _client;
    private readonly MapView _map;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 18 };
    private readonly ListBox _ships = new() { MinHeight = 100, FontSize = 16 };
    private readonly TextBlock _cursor = new() { Text = "Координаты: —", FontSize = 16 };
    private readonly TextBlock _battleLog = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14 };
    private readonly StackPanel _lobby = new() { Spacing = 6 };
    private readonly Dictionary<string, int> _fleetCounts = new() { ["medium"] = 1, ["light"] = 1, ["scout"] = 1 };
    private readonly Dictionary<string, TextBlock> _fleetLabels = new();
    private string? _interactionError;
    private readonly DispatcherTimer _timer;
    private bool _paused;
    private Button? _switchPlayer;
    private Button? _pause;
    private Button? _concede;

    public MainWindow()
    {
        Title = "TopDown RTS — управление мышью";
        Width = 1600;
        Height = 1000;
        MinWidth = 1100;
        MinHeight = 700;
        RulesConfig config;
        try
        {
            var configPath = Path.Combine(AppContext.BaseDirectory, "rules.example.json");
            config = File.Exists(configPath) ? RulesConfig.Load(configPath) : new RulesConfig();
        }
        catch (Exception exception)
        {
            config = new RulesConfig();
            _interactionError = $"Конфиг правил: {exception.Message}";
        }
        _client = new GameClient(config);
        try { _client.NewMatch(); }
        catch (Exception exception) { _interactionError = exception.Message; }
        _map = new MapView(_client, _client.Movement);
        _map.CursorChanged += position => _cursor.Text = position is { } p
            ? $"Координаты: {p.X:0}, {p.Y:0}" : "Координаты: —";
        _map.Changed += () => { _interactionError = null; RefreshPanel(); };
        _map.InteractionFailed += message => { _interactionError = message; RefreshPanel(); };

        _switchPlayer = new Button { Content = "Игрок: команда A-1 (F)", FontSize = 16 };
        _switchPlayer.Click += (_, _) => RunInteraction(() => { _client.SwitchPlayer(); UpdateSwitchLabel(); });
        _pause = new Button { Content = "Пауза (Space)", FontSize = 16 };
        _pause.Click += (_, _) => TogglePause();
        _concede = new Button { Content = "Капитуляция", FontSize = 16 };
        _concede.Click += (_, _) => RunInteraction(_client.Concede);
        var newMatch = new Button { Content = "Новый матч", FontSize = 16 };
        newMatch.Click += (_, _) => RunInteraction(() =>
        {
            _client.NewMatch();
            _paused = false;
            if (_pause is not null) _pause.Content = "Пауза (Space)";
            _fleetCounts["medium"] = _fleetCounts["light"] = _fleetCounts["scout"] = 1;
            UpdateSwitchLabel();
        });

        BuildLobby();
        var sidebar = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
        sidebar.Children.Add(new TextBlock { Text = "TopDown RTS", FontSize = 28, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_status);
        sidebar.Children.Add(_switchPlayer);
        sidebar.Children.Add(_lobby);
        sidebar.Children.Add(new TextBlock { Text = "Корабли текущего игрока", FontSize = 18, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_ships);
        sidebar.Children.Add(_cursor);
        sidebar.Children.Add(new TextBlock
        {
            Text = "ЛКМ по кораблю: выбор · ЛКМ по карте: маршрут\nShift+ЛКМ или ПКМ: маршрут с форсажем (расход топлива)\nF: сменить игрока · Space: пауза · F11: полный экран",
            FontSize = 15, TextWrapping = TextWrapping.Wrap
        });
        sidebar.Children.Add(_pause);
        sidebar.Children.Add(_concede);
        sidebar.Children.Add(newMatch);
        sidebar.Children.Add(new TextBlock { Text = "Журнал боя", FontSize = 18, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_battleLog);

        var sidebarScroll = new ScrollViewer { Width = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sidebar };
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,340") };
        layout.Children.Add(_map);
        Grid.SetColumn(sidebarScroll, 1);
        layout.Children.Add(sidebarScroll);
        Content = layout;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F) RunInteraction(() => { _client.SwitchPlayer(); UpdateSwitchLabel(); });
            else if (e.Key == Key.Space) TogglePause();
            // F11 — для показа на проекторе без рамки и панели тайлинга.
            else if (e.Key == Key.F11)
                WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => RunInteraction(() => { if (!_paused) _client.Tick(_timer.Interval); _map.InvalidateVisual(); }, clearError: false);
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        RefreshPanel();
    }

    private void BuildLobby()
    {
        _lobby.Children.Add(new TextBlock { Text = "Лобби: выберите флот", FontSize = 18, FontWeight = FontWeight.Bold });
        foreach (var shipClass in new[] { "medium", "light", "scout" })
        {
            var label = new TextBlock { Width = 82, VerticalAlignment = VerticalAlignment.Center };
            _fleetLabels[shipClass] = label;
            var minus = new Button { Content = "−", Width = 36 };
            minus.Click += (_, _) => ChangeFleet(shipClass, -1);
            var plus = new Button { Content = "+", Width = 36 };
            plus.Click += (_, _) => ChangeFleet(shipClass, 1);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(label);
            row.Children.Add(minus);
            row.Children.Add(plus);
            _lobby.Children.Add(row);
        }
        var start = new Button { Content = "В бой", FontSize = 16 };
        start.Click += (_, _) => RunInteraction(() => _client.StartBattle(_fleetCounts));
        _lobby.Children.Add(start);
        UpdateFleetLabels();
    }

    private void ChangeFleet(string shipClass, int delta)
    {
        var changed = Math.Clamp(_fleetCounts[shipClass] + delta, 1, 6);
        if (changed != _fleetCounts[shipClass] && _fleetCounts.Sum(pair => pair.Key == shipClass ? changed : pair.Value) <= 12)
            _fleetCounts[shipClass] = changed;
        UpdateFleetLabels();
    }

    private void UpdateFleetLabels()
    {
        foreach (var (shipClass, count) in _fleetCounts)
            _fleetLabels[shipClass].Text = $"{shipClass}: {count}";
    }

    private void TogglePause()
    {
        _paused = !_paused;
        if (_pause is not null) _pause.Content = _paused ? "Продолжить (Space)" : "Пауза (Space)";
    }

    private void UpdateSwitchLabel()
    {
        if (_switchPlayer is not null) _switchPlayer.Content = $"Игрок: {_client.CurrentPlayer.Value} (F)";
    }

    private void RunInteraction(Action action, bool clearError = true)
    {
        try
        {
            action();
            if (clearError) _interactionError = null;
        }
        catch (Exception exception)
        {
            _interactionError = exception.Message;
        }
        RefreshPanel();
    }

    private void RefreshPanel()
    {
        try
        {
            var state = _client.State;
            var alive = state.Ships.Where(s => s.Alive).ToList();
            var score = $"Счёт A {Math.Round(state.ScoreTeamA):0} : {Math.Round(state.ScoreTeamB):0} B";
            var outcome = state.Outcome switch
            {
                SessionOutcome.TeamAWon => "победа команды A",
                SessionOutcome.TeamBWon => "победа команды B",
                SessionOutcome.Draw => "ничья",
                _ => state.Outcome.ToString(),
            };
            var status = _client.LobbyActive
                ? $"Лобби до матча\n{score}\nИгрок: {_client.CurrentPlayer.Value}\nВсего кораблей: {_fleetCounts.Values.Sum()} / 12"
                : state.IsOver
                    ? $"Матч завершён: {outcome}\n{score}\nИгрок: {_client.CurrentPlayer.Value}"
                    : $"Тик: {_client.TickNumber}\n{score}\nИгрок: {_client.CurrentPlayer.Value}\nИсход: {state.Outcome}";
            _status.Text = _interactionError is null ? status : $"{status}\nОшибка действия: {_interactionError}";
            _ships.ItemsSource = alive.Where(s => s.Player == _client.CurrentPlayer)
                .Select(s => $"{s.Ship.Value} · {s.Class}\nКорпус: {s.Hull} · топливо: {s.Fuel:0}").ToArray();
            _lobby.IsVisible = _client.LobbyActive;
            if (_switchPlayer is not null) _switchPlayer.IsVisible = !_client.LobbyActive;
            if (_concede is not null) _concede.IsEnabled = !_client.LobbyActive;
            _battleLog.Text = _client.Events.Count == 0 ? "Событий пока нет" : string.Join("\n", _client.Events);
            UpdateFleetLabels();
        }
        catch (Exception exception)
        {
            _interactionError = exception.Message;
            _status.Text = $"Ошибка состояния: {exception.Message}";
        }
    }
}

internal sealed class MapView : Control
{
    private readonly GameClient _client;
    private readonly MovementConfig _map;
    private ShipPosition? _cursor;
    private const double BaseRadius = 42;

    public MapView(GameClient client, MovementConfig? map = null)
    {
        _client = client;
        _map = map ?? MovementConfig.Default();
        ClipToBounds = true;
        PointerMoved += (_, e) => { _cursor = ToMap(e.GetPosition(this)); CursorChanged?.Invoke(_cursor); InvalidateVisual(); };
        PointerExited += (_, _) => { _cursor = null; CursorChanged?.Invoke(null); InvalidateVisual(); };
        PointerPressed += OnPointerPressed;
    }

    public event Action<ShipPosition?>? CursorChanged;
    public event Action? Changed;
    public event Action<string>? InteractionFailed;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        var right = properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed;
        var left = properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed;
        if (!left && !right) return;
        try
        {
            if (_client.IsOver || _client.LobbyActive) { Changed?.Invoke(); return; }
            var afterburner = right || (left && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            var point = ToMap(e.GetPosition(this));
            if (!afterburner)
            {
                var ship = _client.State.Ships.FirstOrDefault(s => s.Alive && s.Player == _client.CurrentPlayer && s.Position.DistanceTo(point) < 48);
                if (ship is not null) _client.SelectShip(ship.Ship);
                else _client.SetDestination(point);
            }
            else
            {
                _client.SetDestination(point, afterburner: true);
            }
            Changed?.Invoke();
            InvalidateVisual();
        }
        catch (Exception exception)
        {
            InteractionFailed?.Invoke(exception.Message);
        }
    }

    private ShipPosition ToMap(Point point) => new(
        Math.Clamp(point.X / Math.Max(Bounds.Width, 1) * _map.MapWidth, 0, _map.MapWidth),
        Math.Clamp(point.Y / Math.Max(Bounds.Height, 1) * _map.MapHeight, 0, _map.MapHeight));

    private Point ToScreen(ShipPosition point) => new(
        point.X / _map.MapWidth * Bounds.Width,
        point.Y / _map.MapHeight * Bounds.Height);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#111820")), Bounds);
        try
        {
            var state = _client.State;
            foreach (var (baseId, position) in _map.BasePoints)
            {
                var p = ToScreen(position);
                var baseState = state.Bases.FirstOrDefault(b => b.Base == baseId);
                var baseColor = baseState?.Owner is { } owner
                    ? owner.Index == 0 ? Color.Parse("#42B7FF") : Color.Parse("#F06B6B")
                    : Color.Parse("#89939E");
                var xRadius = BaseRadius * Bounds.Width / _map.MapWidth;
                var yRadius = BaseRadius * Bounds.Height / _map.MapHeight;
                var fillColor = Color.FromArgb(70, baseColor.R, baseColor.G, baseColor.B);
                context.DrawEllipse(new SolidColorBrush(fillColor), new Pen(new SolidColorBrush(baseColor), 2), p, xRadius, yRadius);
                context.DrawEllipse(new SolidColorBrush(baseColor), null, p, 6, 6);
                if (baseState?.Capturing is { } capturing)
                {
                    var fraction = Math.Clamp(baseState.CaptureProgressSeconds / Math.Max(1, _client.CaptureSeconds), 0, 1);
                    DrawProgressArc(context, p, xRadius + 7, yRadius + 7, fraction, new SolidColorBrush(capturing.Index == 0 ? Color.Parse("#42B7FF") : Color.Parse("#F06B6B")));
                }
                var ownerLabel = baseState?.Owner is { } team ? $" · команда {(team.Index == 0 ? "A" : "B")}" : " · нейтральная";
                var captureLabel = baseState?.Capturing is { } taking ? $"\nзахват: команда {(taking.Index == 0 ? "A" : "B")} · {baseState.CaptureProgressSeconds:0}/{_client.CaptureSeconds}с" : "";
                var label = new FormattedText($"{baseId}{ownerLabel}{captureLabel}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 13, Brushes.LightGray);
                var labelX = Math.Clamp(p.X + 7, 4, Math.Max(4, Bounds.Width - label.Width - 4));
                context.DrawText(label, new Point(labelX, p.Y + 6));
            }
            foreach (var meteor in state.StaticMeteors ?? Array.Empty<StaticMeteor>())
                context.DrawEllipse(Brushes.Gray, null, ToScreen(meteor.Position), meteor.Radius / _map.MapWidth * Bounds.Width, meteor.Radius / _map.MapHeight * Bounds.Height);
            foreach (var meteor in state.FlyingMeteors ?? Array.Empty<MeteorState>())
                context.DrawEllipse(Brushes.DarkOrange, null, ToScreen(meteor.Position), Math.Max(5, meteor.Radius / _map.MapWidth * Bounds.Width), Math.Max(5, meteor.Radius / _map.MapHeight * Bounds.Height));

            foreach (var ship in state.Ships.Where(s => s.Alive))
            {
                var p = ToScreen(ship.Position);
                var color = ship.Team.Index == 0 ? Color.Parse("#42B7FF") : Color.Parse("#F06B6B");
                if (_client.SelectedShip == ship.Ship && ship.Player == _client.CurrentPlayer)
                {
                    context.DrawEllipse(null, new Pen(Brushes.Yellow, 3), p, 19, 19);
                    if (_cursor is { } cursor) context.DrawLine(new Pen(Brushes.Yellow, 1), p, ToScreen(cursor));
                }
                context.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 2), p, 13, 13);
            }
        }
        catch (Exception exception)
        {
            InteractionFailed?.Invoke(exception.Message);
        }
    }

    private static void DrawProgressArc(DrawingContext context, Point center, double radiusX, double radiusY, double fraction, IBrush brush)
    {
        if (fraction <= 0) return;
        var segments = Math.Max(1, (int)Math.Ceiling(48 * fraction));
        var previous = new Point(center.X, center.Y - radiusY);
        for (var i = 1; i <= segments; i++)
        {
            var angle = -Math.PI / 2 + Math.PI * 2 * fraction * i / segments;
            var next = new Point(center.X + Math.Cos(angle) * radiusX, center.Y + Math.Sin(angle) * radiusY);
            context.DrawLine(new Pen(brush, 4), previous, next);
            previous = next;
        }
    }
}
