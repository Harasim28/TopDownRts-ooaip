namespace Rts.Domain.Tests;

/// <summary>Числа лобби — свой конфиг (дефолты завтрашних правок не трогают тесты).</summary>
internal static class TestBalance
{
    public static readonly BalanceConfig Balance = new()
    {
        ReadyTimeout = TimeSpan.FromSeconds(30),
        BaseDamagePerTick = 10,
        ShieldAbsorbsPerTick = 6,
        RatingWinPoints = 15,
        RatingLosePoints = 10,
        // --- кадр 3b: классы кораблей и капа закупа (фиксация владельца 05.11: 6 классов;
        //     ЧИСЛА ниже — дефолты, НЕ подтверждены владельцем, правки меняют только эти строки) ---
        PurchaseCapPoints = 100,
        MediumShipPrice = 30,
        LightShipPrice = 20,
        ScoutShipPrice = 10,
        ShipClasses = new Dictionary<string, ShipClassProfile>
        {
            ["light"]   = new(Cost: 20, Hull: 50,  Shield: 20),
            ["medium"]  = new(Cost: 30, Hull: 80,  Shield: 40),
            ["heavy"]   = new(Cost: 12, Hull: 150, Shield: 80),
            ["support"] = new(Cost: 10, Hull: 70,  Shield: 50),
            ["scout"]   = new(Cost: 10, Hull: 30,  Shield: 10),
            ["supply"]  = new(Cost: 9,  Hull: 60,  Shield: 30),
        },
        UnknownClassProfile = new ShipClassProfile(Cost: 10, Hull: 100, Shield: 50),
    };
}

internal static class TestDomain
{
    public static readonly IDomainFactory Factory = new InMemoryDomainFactory();
}

public class LobbyTests
{
    private static Match JoinPair(IMatchmakingService lobby)
    {
        lobby.Join(new PlayerId("a"));
        var match = lobby.Join(new PlayerId("b"));
        Assert.NotNull(match);
        return match!;
    }

    [Fact]
    public void Двое_в_очереди_собирают_матч()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);

        var match = JoinPair(lobby);

        Assert.Equal(ReadyState.WaitingReady, match.State);
        Assert.Same(match, lobby.TryGetMatch(new PlayerId("a")));
        Assert.Same(match, lobby.TryGetMatch(new PlayerId("b")));
    }

    [Fact]
    public void Повторный_вход_в_очередь_отклоняется_и_не_создаёт_матч_сам_с_собой()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);
        var player = new PlayerId("a");

        Assert.Null(lobby.Join(player));
        Assert.Throws<InvalidOperationException>(() => lobby.Join(player));
        var match = lobby.Join(new PlayerId("b"));
        Assert.NotNull(match);
        Assert.Equal(player, match!.A);
        Assert.Equal(new PlayerId("b"), match.B);
        Assert.NotEqual(match.A, match.B);
    }

    [Fact]
    public void Отрицательное_время_лобби_отклоняется()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);
        Assert.Throws<ArgumentOutOfRangeException>(() => lobby.Tick(TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public void Обычный_одиночный_вход_без_матча()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);

        var match = lobby.Join(new PlayerId("a"));

        Assert.Null(match);
        Assert.Null(lobby.TryGetMatch(new PlayerId("a")));
    }

    [Fact]
    public void Оба_Ready_у_матча()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);
        var match = JoinPair(lobby);

        lobby.Ready(match.A);
        lobby.Ready(match.B);

        Assert.Equal(ReadyState.BothReady, lobby.TryGetMatch(match.B)!.State);
    }

    [Fact]
    public void Таймаут_Ready_сбрасывает_лобби_и_очередь()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);
        var match = JoinPair(lobby);

        lobby.Ready(match.A);
        var timedOut = lobby.Tick(TestBalance.Balance.ReadyTimeout + TimeSpan.FromSeconds(1));

        var entry = Assert.Single(timedOut);
        Assert.Equal(match.Id, entry.Id); // сброшен именнно этот матч
        Assert.Equal(ReadyState.TimedOut, entry.State);
        Assert.Null(lobby.TryGetMatch(match.A));
        Assert.Null(lobby.TryGetMatch(match.B));
    }

    [Fact]
    public void Готовый_матч_таймаутом_не_сбрасывается()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);
        var match = JoinPair(lobby);
        lobby.Ready(match.A);
        lobby.Ready(match.B);

        var timedOut = lobby.Tick(TestBalance.Balance.ReadyTimeout + TimeSpan.FromSeconds(1));

        Assert.Empty(timedOut);
        Assert.Equal(ReadyState.BothReady, lobby.TryGetMatch(match.A)!.State);
    }

    [Fact]
    public void Отказ_одного_освобождает_обоих()
    {
        var lobby = TestDomain.Factory.CreateLobby(TestBalance.Balance);
        var match = JoinPair(lobby);

        lobby.Decline(match.B);

        Assert.Null(lobby.TryGetMatch(match.A));
        Assert.Null(lobby.TryGetMatch(match.B));
    }
}