namespace RealtimeDebugger.Governance;

/// <summary>Role of a domain-layer type (layer-policies.md「役割の語彙」). Attached with <see cref="DomainRoleAttribute"/>.</summary>
internal enum DomainRole
{
    /// <summary>Aggregate root.</summary>
    AggregateRoot,

    /// <summary>Entity.</summary>
    Entity,

    /// <summary>VO.</summary>
    ValueObject,

    /// <summary>Repository.</summary>
    Repository,

    /// <summary>Domain service.</summary>
    DomainService,

    /// <summary>Exception.</summary>
    DomainException,

    /// <summary>Inside of an aggregate (part of an aggregate).</summary>
    AggregatePart,
}
