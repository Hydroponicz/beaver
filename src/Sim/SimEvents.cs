namespace Beaver.Sim;

/// <summary>
/// Something that happened in the simulation. The presentation layer reacts to these
/// (UI updates, sounds, effects). In co-op they will be replicated to clients.
/// </summary>
public abstract record SimEvent;

public sealed record MoneyChanged(double Previous, double Current, string Reason) : SimEvent;

public sealed record ResourceChanged(string Id, double Previous, double Current, string Reason) : SimEvent;

public sealed record StateLoaded : SimEvent;
