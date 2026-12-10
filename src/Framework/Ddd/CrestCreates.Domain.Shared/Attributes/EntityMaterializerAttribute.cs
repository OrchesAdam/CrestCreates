using System;

namespace CrestCreates.Domain.Shared.Attributes
{
    /// <summary>
    /// #197 P4a S-A6: marks the one static factory a persistence adapter must use to materialize the
    /// entity when no public parameterless constructor / public setters exist. The factory must be
    /// public, static, non-generic, return the entity type and accept exactly one by-value parameter
    /// per persisted member (CLR type and nullability must match the property declaration).
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class EntityMaterializerAttribute : Attribute
    {
    }
}
