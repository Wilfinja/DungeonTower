namespace DungeonTower.Core
{
    /// <summary>
    /// The footprint an ability's damage lands in around the tile the
    /// player aims at. Single needs only the impact tile. Blast is a
    /// radius around the impact tile. Line and Cone also need the
    /// caster's position, to know which direction to extend in from.
    /// Ring and Cross are variations on Blast (see AreaOfEffect). Chain
    /// isn't tile geometry at all — it depends on where living units
    /// currently stand, so it's resolved by BattleController.PerformChain
    /// instead of AreaOfEffect. The player picks each target in turn
    /// (enemies take the nearest), and it is an empty/no-op shape to
    /// anything that only asks AreaOfEffect for a footprint.
    /// APPEND-ONLY — serialized by value on every AbilitySO asset.
    /// </summary>
    public enum AttackShape
    {
        Single,
        Blast,
        Line,
        Cone,
        Ring,
        Cross,
        Chain,
        Sweep
    }
}
