namespace CrestCreates.Domain.Shared.Attributes
{
    /// <summary>
    /// #197 P4a S-A4: the authored CRUD exposure of an entity. Only <see cref="Full"/> grants the
    /// semantic qualification for a generated CRUD surface, and it still requires an explicit
    /// <c>[GenerateCrudService(typeof(T))]</c> request; either half missing means no surface.
    /// <see cref="None"/> never blocks persistence, materialization, repository generation or explicit
    /// capabilities/business queries — it only closes the automatic CRUD surface.
    /// </summary>
    public enum CrudExposure
    {
        None = 0,
        Full = 1,
    }
}
