using System;
using System.Collections.Generic;
using System.Linq;
using CrestCreates.Tooling.CrudGeneration;
using Microsoft.CodeAnalysis;

namespace CrestCreates.JsonContracts.BuildTasks.Crud;

/// <summary>
/// #197 P4a S-A6: one consumer-side entity selection for the external PalORM mapping declaration.
/// The type may live in the current compilation or in a referenced assembly; the table name is a
/// storage concern of the consuming host, so it is authored per project instead of on the entity.
/// </summary>
public sealed record PalOrmMappingRequest(string TypeName, string TableName);

/// <summary>
/// Resolves the requested entity types from real Roslyn symbols and turns each
/// <see cref="EntityCompilationModel"/> into the crest.4 external mapping declaration
/// (<c>*.palorm-mapping.json</c>, schemaVersion 1). The declaration travels as an AdditionalFile to
/// the PalORM source generator in the same CoreCompile, so the mapping never depends on a
/// same-round generator-to-generator output (§3.5).
/// </summary>
public static class PalOrmMappingPrecompile
{
    public static (string Json, IReadOnlyList<CrudToolDiagnostic> Diagnostics) Run(
        Compilation compilation,
        IReadOnlyList<PalOrmMappingRequest> requests)
    {
        var diagnostics = new List<CrudToolDiagnostic>();
        var declarations = new List<PalOrmExternalMappingDeclaration>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var request in requests.OrderBy(item => item.TypeName, StringComparer.Ordinal))
        {
            var type = string.IsNullOrWhiteSpace(request.TypeName)
                ? null
                : compilation.GetTypeByMetadataName(request.TypeName);
            if (type is null)
            {
                diagnostics.Add(Diagnostic(
                    $"CrestPalOrmMapping type '{request.TypeName}' was not found in the compilation "
                    + "(source or references); the declaration needs a resolvable entity type.", null));
                continue;
            }

            if (!seen.Add(request.TypeName))
            {
                diagnostics.Add(Diagnostic(
                    $"CrestPalOrmMapping repeats entity type '{request.TypeName}'.", type));
                continue;
            }

            if (type.TypeKind != TypeKind.Class
                || type.IsStatic
                || type.IsAbstract
                || type.IsGenericType
                || type.ContainingType is not null)
            {
                diagnostics.Add(Diagnostic(
                    $"CrestPalOrmMapping type '{request.TypeName}' must be a non-generic, non-nested, "
                    + "non-abstract, non-static class.", type));
                continue;
            }

            var entity = EntityModelReader.Read(type);
            var (declaration, issues) = PalOrmExternalMappingContract.CreateDeclaration(
                entity,
                request.TableName,
                ToLocation(type),
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly));
            foreach (var issue in issues)
            {
                diagnostics.Add(new CrudToolDiagnostic(
                    issue.Id,
                    issue.Message,
                    issue.Location?.Path,
                    issue.Location?.Line ?? 0,
                    issue.Location?.Column ?? 0));
            }

            if (declaration is not null)
            {
                declarations.Add(declaration);
            }
        }

        if (diagnostics.Count > 0)
        {
            return (string.Empty, diagnostics);
        }

        return (PalOrmExternalMappingDeclaration.ToJson(declarations), diagnostics);
    }

    private static CrudToolDiagnostic Diagnostic(string message, INamedTypeSymbol? type)
    {
        var location = type is null ? null : ToLocation(type);
        return new CrudToolDiagnostic(
            CrudDiagnosticIds.ExternalMappingInvalid,
            message,
            location?.Path,
            location?.Line ?? 0,
            location?.Column ?? 0);
    }

    private static CrudSourceLocation ToLocation(INamedTypeSymbol type)
    {
        var reference = type.DeclaringSyntaxReferences.FirstOrDefault();
        if (reference is null)
        {
            return new CrudSourceLocation("<unknown>", 0, 0);
        }

        var line = reference.SyntaxTree.GetLineSpan(reference.Span);
        return new CrudSourceLocation(
            reference.SyntaxTree.FilePath,
            line.StartLinePosition.Line + 1,
            line.StartLinePosition.Character + 1);
    }
}
