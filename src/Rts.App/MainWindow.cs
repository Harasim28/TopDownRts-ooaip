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
    private readonly Dictionary<PlayerId, Dictionary<string, int>> _fleetCounts = new();
    private readonly Dictionary<(PlayerId Player, string Class), TextBlock> _fleetLabels = new();
    private readonly Dictionary<PlayerId, TextBlock> _fleetBudgets = new();
    private TextBlock _selectionHint = new() { Text = "Выберите корабль из списка или на карте", TextWrapping = TextWrapping.Wrap };
    private string? _interactionError;
    private readonly DispatcherTimer _timer;
    private bool _paused;
    private Button? _switchPlayer;
    private Button? _pause;
    private Button? _concede;
    private Button? _newMatch;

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
        foreach (var player in _client.AllPlayers)
            _fleetCounts[player] = new Dictionary<string, int> { ["medium"] = 1, ["light"] = 1, ["scout"] = 1 };
        _map = new MapView(_client, _client.Movement);
        _map.CursorChanged += position => _cursor.Text = position is { } p
            ? $"Координаты: {p.X:0}, {p.Y:0}" : "Координаты: —";
        _map.Changed += () => { _interactionError = null; RefreshPanel(); };
        _map.ShipSelected += ship => _selectionHint.Text = $"Выбран {ship.Ship.Value}; кликните цель на карте";
        _map.InteractionFailed += message => { _interactionError = message; RefreshPanel(); };

        _switchPlayer = new Button { Content = "Игрок: команда A-1 (F)", FontSize = 16 };
        _switchPlayer.Click += (_, _) => RunInteraction(() => { _client.SwitchPlayer(); UpdateSwitchLabel(); UpdateShipList(); _selectionHint.Text = "Выберите корабль из списка или на карте"; });
        _pause = new Button { Content = "Пауза (Space)", FontSize = 16 };
        _pause.Click += (_, _) => TogglePause();
        _concede = new Button { Content = "Капитуляция", FontSize = 16 };
        _concede.Click += (_, _) => RunInteraction(_client.Concede);
        _newMatch = new Button { Content = "Новый матч", FontSize = 16 };
        _newMatch.Click += (_, _) => RunInteraction(() =>
        {
            _client.NewMatch();
            _paused = false;
            if (_pause is not null) _pause.Content = "Пауза (Space)";
            foreach (var player in _client.AllPlayers)
                _fleetCounts[player] = new Dictionary<string, int> { ["medium"] = 1, ["light"] = 1, ["scout"] = 1 };
            RebuildLobby();
            UpdateSwitchLabel();
        });

        BuildLobby();
        var sidebar = new StackPanel { Spacing = 12, Margin = new Thickness(18) };
        sidebar.Children.Add(new TextBlock { Text = "TopDown RTS", FontSize = 28, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_status);
        sidebar.Children.Add(_switchPlayer);
        sidebar.Children.Add(_lobby);
        sidebar.Children.Add(new TextBlock { Text = "Флот", FontSize = 20, FontWeight = FontWeight.Bold });
        sidebar.Children.Add(_selectionHint);
        // Единственная подписка выбора корабля из списка: раньше перецеплялась при каждом
        // обновлении из UpdateShipList, после первого фикса исчезла совсем — клики молчали.
        _ships.SelectionChanged += OnShipListSelectionChanged;
        sidebar.Children.Add(_ships);
        sidebar.Children.Add(_cursor);
        sidebar.Children.Add(new TextBlock
        {
            Text = "Корабль: клик в списке/на карте · Esc: снять выбор\nМаршрут: ЛКМ · Форсаж: Shift+ЛКМ или ПКМ\n1–9: корабль · F: игрок · Space: пауза · F11: экран",
            FontSize = 15, TextWrapping = TextWrapping.Wrap
        });
        sidebar.Children.Add(_pause);
        sidebar.Children.Add(_concede);
        sidebar.Children.Add(_newMatch);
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
            if (e.Key == Key.Escape) { _client.ClearSelection(); _ships.SelectedIndex = -1; _selectionHint.Text = "Выбор снят"; _map.InvalidateVisual(); RefreshPanel(); }
            else if (e.Key >= Key.D1 && e.Key <= Key.D9) SelectShipByIndex((int)e.Key - (int)Key.D1);
            else if (e.Key == Key.F) RunInteraction(() => { _client.SwitchPlayer(); UpdateSwitchLabel(); UpdateShipList(); _selectionHint.Text = "Выберите корабль из списка или на карте"; });
            else if (e.Key == Key.Space) TogglePause();
            // F11 — для показа на проекторе без рамки и панели тайлинга.
            else if (e.Key == Key.F11)
                WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_client.TickIntervalMilliseconds) };
        _timer.Tick += (_, _) => RunInteraction(() => { if (!_paused) _client.Tick(_timer.Interval); _map.InvalidateVisual(); }, clearError: false);
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        RefreshPanel();
    }

    private void RebuildLobby()
    {
        _lobby.Children.Clear();
        _fleetLabels.Clear();
        _fleetBudgets.Clear();
        BuildLobby();
    }

    private void BuildLobby()
    {
        _lobby.Children.Add(new TextBlock { Text = "Флот", FontSize = 18, FontWeight = FontWeight.Bold });
        // Команды идут друг под другом: в тайловом окне боковая панель узкая,
        // и две колонки не помещаются по ширине (правая секция обрезалась).
        var columns = new StackPanel { Orientation = Orientation.Vertical, Spacing = 6 };
        foreach (var team in _client.LobbyTeams.Select((players, index) => (Players: players, Team: index == 0 ? "Команда A" : "Команда B")))
        {
            var teamSection = new StackPanel { Spacing = 4, Margin = new Thickness(0, 5, 0, 8) };
            teamSection.Children.Add(new TextBlock { Text = team.Team, FontSize = 17, FontWeight = FontWeight.Bold });
            foreach (var player in team.Players)
            {
                var section = new StackPanel { Spacing = 4, Margin = new Thickness(0, 5, 0, 8) };
                section.Children.Add(new TextBlock { Text = player.Value, FontSize = 16, FontWeight = FontWeight.Bold });
                var budget = new TextBlock();
                _fleetBudgets[player] = budget;
                section.Children.Add(budget);
                foreach (var shipClass in new[] { "medium", "light", "scout" })
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                    var label = new TextBlock { Width = 150, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
                    _fleetLabels[(player, shipClass)] = label;
                    var minus = new Button { Content = "−", Width = 32 };
                    minus.Click += (_, _) => ChangeFleet(player, shipClass, -1);
                    var plus = new Button { Content = "+", Width = 32 };
                    plus.Click += (_, _) => ChangeFleet(player, shipClass, 1);
                    row.Children.Add(label);
                    row.Children.Add(minus);
                    row.Children.Add(plus);
                    section.Children.Add(row);
                }
                teamSection.Children.Add(section);
            }
            columns.Children.Add(teamSection);
        }
        _lobby.Children.Add(columns);
        var startBattle = new Button { Content = "Начать матч", FontSize = 16 };
        startBattle.Click += (_, _) => RunInteraction(() => _client.StartBattle(
            _fleetCounts.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, int>)pair.Value)));
        _lobby.Children.Add(startBattle);
        UpdateFleetLabels();
    }

    private void ChangeFleet(PlayerId player, string shipClass, int delta)
    {
        var counts = _fleetCounts[player];
        var costs = _client.Session.FleetRules;
        var changed = Math.Clamp(counts[shipClass] + delta, 0, costs.MaxShipsPerClass);
        var total = counts.Values.Sum() + (changed - counts[shipClass]);
        var price = costs.ShipClasses[shipClass].Cost;
        var spent = counts.Sum(pair => pair.Value * costs.ShipClasses[pair.Key].Cost);
        var proposed = spent + (changed - counts[shipClass]) * price;
        if (changed == counts[shipClass] && delta > 0) _interactionError = "Достигнут лимит этого класса";
        else if (delta > 0 && total > costs.MaxShipsPerFleet) _interactionError = $"Достигнут лимит {costs.MaxShipsPerFleet} кораблей";
        else if (delta > 0 && proposed > costs.PurchaseCapPoints) _interactionError = "Недостаточно закупочных очков";
        else { counts[shipClass] = changed; _interactionError = null; }
        UpdateFleetLabels();
        RefreshPanel();
    }

    private void UpdateFleetLabels()
    {
        var config = _client.Session.FleetRules;
        foreach (var player in _client.AllPlayers)
        {
            var counts = _fleetCounts[player];
            var spent = counts.Sum(pair => pair.Value * config.ShipClasses[pair.Key].Cost);
            _fleetBudgets[player].Text = $"Потрачено {spent} / {config.PurchaseCapPoints} · остаток {config.PurchaseCapPoints - spent} · {counts.Values.Sum()}/{config.MaxShipsPerFleet}";
            foreach (var shipClass in new[] { "medium", "light", "scout" })
                _fleetLabels[(player, shipClass)].Text = $"{shipClass} · {config.ShipClasses[shipClass].Cost} очков: {counts[shipClass]}";
        }
    }

    private bool _updatingShipList;
    private string[] _shipListItems = [];

    private void SelectShipByIndex(int index)
    {
        if (_updatingShipList) return;
        var ships = _client.State.Ships.Where(ship => ship.Alive && ship.Player == _client.CurrentPlayer).ToArray();
        if (index < 0 || index >= ships.Length) return;
        _client.SelectShip(ships[index].Ship);
        _selectionHint.Text = $"Выбран {ships[index].Ship.Value}; кликните цель на карте";
        _map.InvalidateVisual();
        RefreshPanel();
    }

    private void UpdateShipList(IReadOnlyList<SessionShipState>? ships = null)
    {
        ships ??= _client.State.Ships.Where(ship => ship.Alive && ship.Player == _client.CurrentPlayer).ToArray();
        // Состав строк не содержит быстро меняющихся полей (корпус/топливо), поэтому
        // ItemsSource пересоздаётся только при смене состава: иначе каждое обновление
        // сбрасывало выборку и клик по списку не успевал её удержать.
        var items = ships.Select((ship, index) => $"{index + 1}. {ship.Ship.Value} · {ship.Class}").ToArray();
        _updatingShipList = true;
        try
        {
            if (!items.SequenceEqual(_shipListItems))
            {
                _shipListItems = items;
                _ships.ItemsSource = items;
            }
            var selected = _client.SelectedShip is { } current
                ? Array.FindIndex(ships.ToArray(), ship => ship.Ship == current && ship.Alive)
                : -1;
            _ships.SelectedIndex = selected;
        }
        finally
        {
            _updatingShipList = false;
        }
    }

    private void OnShipListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingShipList) return;
        if (_ships.SelectedIndex >= 0) SelectShipByIndex(_ships.SelectedIndex);
    }

    private void UpdateCommandVisibility()
    {
        if (_switchPlayer is not null) _switchPlayer.IsVisible = !_client.LobbyActive;
        if (_concede is not null) _concede.IsVisible = !_client.LobbyActive;
        if (_newMatch is not null) _newMatch.IsVisible = !_client.LobbyActive || _client.IsOver;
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
                ? $"Лобби до матча\n{score}\nВыберите флот для каждого из {_client.AllPlayers.Count} игроков"
                : state.IsOver
                    ? $"Матч завершён: {outcome}\n{score}\nИгрок: {_client.CurrentPlayer.Value}"
                    : $"Тик: {_client.TickNumber}\n{score}\nИгрок: {_client.CurrentPlayer.Value}\nИсход: {state.Outcome}";
            _status.Text = _interactionError is null ? status : $"{status}\nОшибка действия: {_interactionError}";
            UpdateShipList(alive.Where(s => s.Player == _client.CurrentPlayer).ToArray());
            _lobby.IsVisible = _client.LobbyActive;
            UpdateCommandVisibility();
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
        Cursor = new Cursor(StandardCursorType.Hand);
        PointerMoved += (_, e) => { _cursor = ToMap(e.GetPosition(this)); CursorChanged?.Invoke(_cursor); InvalidateVisual(); };
        PointerExited += (_, _) => { _cursor = null; CursorChanged?.Invoke(null); InvalidateVisual(); };
        PointerPressed += OnPointerPressed;
    }

    public event Action<ShipPosition?>? CursorChanged;
    public event Action? Changed;
    public event Action<SessionShipState>? ShipSelected;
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
                if (ship is not null)
                {
                    _client.SelectShip(ship.Ship);
                    ShipSelected?.Invoke(ship);
                }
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
                var label = new FormattedText($"{ship.Player.Value} · {ship.Class}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White);
                context.DrawText(label, new Point(Math.Clamp(p.X + 15, 2, Math.Max(2, Bounds.Width - label.Width - 2)), p.Y - 7));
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
