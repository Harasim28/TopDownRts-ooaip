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
    private readonly ListBox _ships = new() { MinHeight = 170, FontSize = 16 };
    private readonly TextBlock _cursor = new() { Text = "Координаты: —", FontSize = 16 };
    private string? _interactionError;
    private readonly DispatcherTimer _timer;
    private bool _paused;

    public MainWindow()
    {
        Title = "TopDown RTS — управление мышью";
        Width = 1600;
        Height = 1000;
        MinWidth = 1100;
        MinHeight = 700;
        var configPath = Path.Combine(AppContext.BaseDirectory, "rules.example.json");
        _client = new GameClient(File.Exists(configPath) ? RulesConfig.Load(configPath) : new RulesConfig());
        _client.NewMatch();
        _map = new MapView(_client, _client.Movement);
        _map.CursorChanged += position => _cursor.Text = position is { } p
            ? $"Координаты: {p.X:0}, {p.Y:0}" : "Координаты: —";
        _map.Changed += () => { _interactionError = null; RefreshPanel(); };
        _map.InteractionFailed += message => { _interactionError = message; RefreshPanel(); };

        var switchPlayer = new Button { Content = "Игрок: команда A-1 (F)", FontSize = 16 };
        switchPlayer.Click += (_, _) => RunInteraction(() =>
        {
            _client.SwitchPlayer();
            switchPlayer.Content = $"Игрок: {_client.CurrentPlayer.Value} (F)";
        });
        var pause = new Button { Content = "Пауза (Space)", FontSize = 16 };
        pause.Click += (_, _) => { _paused = !_paused; pause.Content = _paused ? "Продолжить (Space)" : "Пауза (Space)"; };
        var concede = new Button { Content = "Капитуляция", FontSize = 16 };
        concede.Click += (_, _) => RunInteraction(_client.Concede);
        var newMatch = new Button { Content = "Новый матч", FontSize = 16 };
        newMatch.Click += (_, _) => RunInteraction(() => { _client.NewMatch(); _paused = false; });

        var sidebar = new StackPanel { Spacing = 14, Margin = new Thickness(18) };
        sidebar.Children.Add(new TextBlock { Text = "TopDown RTS", FontSize = 28, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_status);
        sidebar.Children.Add(switchPlayer);
        sidebar.Children.Add(new TextBlock { Text = "Корабли текущего игрока", FontSize = 18, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_ships);
        sidebar.Children.Add(_cursor);
        sidebar.Children.Add(new TextBlock { Text = "ЛКМ: корабль → точка маршрута\nF: сменить игрока · Space: пауза · F11: полный экран", FontSize = 16, TextWrapping = TextWrapping.Wrap });
        sidebar.Children.Add(pause);
        sidebar.Children.Add(concede);
        sidebar.Children.Add(newMatch);

        var sidebarScroll = new ScrollViewer { Width = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sidebar };
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,340") };
        layout.Children.Add(_map);
        Grid.SetColumn(sidebarScroll, 1);
        layout.Children.Add(sidebarScroll);
        Content = layout;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F) RunInteraction(() =>
            {
                _client.SwitchPlayer();
                switchPlayer.Content = $"Игрок: {_client.CurrentPlayer.Value} (F)";
            });
            else if (e.Key == Key.Space) { _paused = !_paused; pause.Content = _paused ? "Продолжить (Space)" : "Пауза (Space)"; }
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
        var status = state.IsOver
            ? $"Матч завершён: {outcome}\n{score}\nИгрок: {_client.CurrentPlayer.Value}"
            : $"Тик: {_client.TickNumber}\n{score}\nИгрок: {_client.CurrentPlayer.Value}\nИсход: {state.Outcome}";
        _status.Text = _interactionError is null ? status : $"{status}\nОшибка действия: {_interactionError}";
        _ships.ItemsSource = alive.Where(s => s.Player == _client.CurrentPlayer)
            .Select(s => $"{s.Ship.Value} · {s.Class}\nКорпус: {s.Hull} · топливо: {s.Fuel:0}").ToArray();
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
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        if (_client.IsOver)
        {
            Changed?.Invoke();
            return;
        }

        try
        {
            var point = ToMap(e.GetPosition(this));
            var ship = _client.State.Ships.FirstOrDefault(s => s.Alive && s.Player == _client.CurrentPlayer && s.Position.DistanceTo(point) < 48);
            if (ship is not null) _client.SelectShip(ship.Ship);
            else _client.SetDestination(point);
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
        var state = _client.State;
        var basePoints = _map.BasePoints;
        foreach (var (baseId, position) in basePoints)
        {
            var p = ToScreen(position);
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#74849A")), 1), p, BaseRadius * Bounds.Width / _map.MapWidth, BaseRadius * Bounds.Height / _map.MapHeight);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#25384A")), null, p, 6, 6);
            var label = new FormattedText(baseId.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 15, Brushes.LightGray);
            // Держим подпись внутри карты: у краёв (Home A слева) иначе обрежется.
            var labelX = Math.Clamp(p.X + 7, 4, Math.Max(4, Bounds.Width - label.Width - 4));
            context.DrawText(label, new Point(labelX, p.Y + 6));
        }
        foreach (var meteor in _client.StaticMeteors)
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

    public IReadOnlyList<StaticMeteor> StaticMeteors => _client.StaticMeteors;
}
