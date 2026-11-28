namespace Rts.Domain;

/// <summary>Фабрика домен-сервисов in-memory: сервисы зависят только от своего конфига и абстракций.</summary>
public class InMemoryDomainFactory : IDomainFactory
{
    public IMatchmakingService CreateLobby(BalanceConfig config) => new LobbyService(config);

    public IFleetRegistry CreateFleetRegistry() => new FleetRegistry();

    public IFleetRegistry CreateFleetRegistry(BalanceConfig config) => new FleetRegistry(config);

    public ICombatService CreateCombat(BalanceConfig config) => new CombatService(config);

    public ICombatService CreateCombat(BalanceConfig config, IShotDamageModifier? shotModifier)
    {
        var combat = new CombatService(config);
        if (shotModifier is not null)
        {
            combat.SetShotModifier(shotModifier);
        }

        return combat;
    }

    public IRatingRepository CreateRating(BalanceConfig config) => new RatingRepository(config);

    public IMatchOrchestrator CreateOrchestrator(IMatchmakingService lobby, IFleetRegistry fleets, ICombatService combat) =>
        new MatchOrchestrator(lobby, fleets, combat);
}