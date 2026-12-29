#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CrestCreates.Tooling.HttpProjection;

/// <summary>
/// Issue #129 S2: builds <see cref="AppServiceHttpProjectionModel"/> from a real declaration. The
/// anchor carries <c>[CapabilityCompatibilityProjection(ContractType = ...)]</c>. With an interface
/// contract only that contract and its inherited interfaces contribute actions. With a self-contract
/// (ContractType is the anchor class) only public instance methods explicitly marked with
/// [AppServiceHttpAction] contribute; helpers are never exposed. Diagnostics are the frozen
/// CCHTTP001/003/008 family; nothing here falls back to reflection or unscoped public-method scanning.
/// </summary>
public static class AppServiceHttpProjectionModelBuilder
{
    private const string ProjectionAttributeName =
        "CrestCreates.Domain.Shared.Attributes.CapabilityCompatibilityProjectionAttribute";

    private const string ActionAttributeName =
        "CrestCreates.Domain.Shared.Attributes.AppServiceHttpActionAttribute";

    private static readonly SymbolDisplayFormat Display = SymbolDisplayFormat.FullyQualifiedFormat;

    public static AppServiceHttpProjectionBuildResult Build(CSharpCompilation compilation, INamedTypeSymbol anchor)
    {
        var diagnostics = new List<AppServiceHttpProjectionDiagnostic>();
        var projection = FindAttribute(anchor, ProjectionAttributeName);
        if (projection is null)
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                "the projection anchor must carry [CapabilityCompatibilityProjection]", anchor);
        }

        var registrationMode = ReadEnum(projection, "RegistrationMode", 0) == 1
            ? AppServiceHttpRegistrationMode.LegacyStatic
            : AppServiceHttpRegistrationMode.ExplicitHost;

        if (registrationMode == AppServiceHttpRegistrationMode.LegacyStatic)
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                "RegistrationMode.LegacyStatic is retired; formal projections must select "
                + "HttpProjectionRegistrationMode.ExplicitHost.",
                anchor);
        }

        var contractType = ReadType(projection, "ContractType");
        if (contractType is null)
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                "an explicit-host projection must declare ContractType; the anchor's own methods are never scanned",
                anchor);
        }

        if (contractType is not INamedTypeSymbol contractSymbol
            || contractSymbol.IsUnboundGenericType)
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"ContractType '{contractType.ToDisplayString()}' must be a closed interface or the anchor class itself",
                anchor);
        }

        // Self-contract mode: the declaration class is its own contract, and only its public
        // instance methods carrying [AppServiceHttpAction] are exposed (explicit scope). This is
        // the migration path for existing class-only compatibility projections (Asset/Procurement).
        var isSelfContract = contractSymbol.TypeKind == TypeKind.Class
            && SymbolEqualityComparer.Default.Equals(contractSymbol, anchor);
        if (contractSymbol.TypeKind != TypeKind.Interface && !isSelfContract)
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"ContractType '{contractType.ToDisplayString()}' must be a closed interface or the anchor class itself",
                anchor);
        }

        if (isSelfContract && anchor.IsStatic)
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                "a self-contract projection must be an instantiable service class, not a static anchor", anchor);
        }

        if (!compilation.IsSymbolAccessibleWithin(contractType, compilation.Assembly))
        {
            return Failed(diagnostics, AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"ContractType '{contractType.ToDisplayString()}' is not accessible from the HTTP owner assembly", anchor);
        }

        var contract = contractSymbol;
        var serviceName = AppServiceHttpWireConvention.ServiceName(contract.Name);
        var routePrefix = (ReadString(projection, "RoutePrefix") ?? AppServiceHttpWireConvention.ToKebabCase(serviceName))
            .Trim('/');
        var explicitCapabilityPrefix = ReadString(projection, "CapabilityIdPrefix")?.TrimEnd('.');
        var ownerAssembly = compilation.AssemblyName ?? string.Empty;
        var contractFullName = contract.ToDisplayString(Display).Replace("global::", string.Empty);
        var actions = new List<AppServiceHttpActionModel>();
        var rootSymbols = new List<AppServiceHttpRootSymbol>();
        var referenced = new List<AppServiceHttpReferenceIdentity>();
        AddReference(referenced, contract, ownerAssembly, isContract: true);

        var contractMethods = isSelfContract
            ? EnumerateSelfContractMethods(contract)
            : EnumerateContractMethods(contract);
        foreach (var contractMethod in contractMethods)
        {
            var action = BuildAction(
                compilation, contract, anchor, contractMethod, ownerAssembly, contractFullName,
                explicitCapabilityPrefix, diagnostics, referenced, rootSymbols);
            if (action is not null)
            {
                actions.Add(action);
            }
        }

        if (actions.Count == 0)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                "the contract exposes no ordinary methods to project",
                AppServiceHttpDiagnosticSeverity.Error,
                anchor.ToDisplayString()));
        }

        foreach (var duplicate in actions
                     .GroupBy(action => action.HttpMethod + " " + action.RoutePattern, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.OwnerRouteActionConflict,
                $"two actions publish the same method/route '{duplicate.Key}'",
                AppServiceHttpDiagnosticSeverity.Error,
                anchor.ToDisplayString()));
        }

        foreach (var duplicate in actions
                     .GroupBy(action => action.CapabilityId, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.OwnerRouteActionConflict,
                $"two actions resolve to the same capability id '{duplicate.Key}'",
                AppServiceHttpDiagnosticSeverity.Error,
                anchor.ToDisplayString()));
        }

        var model = new AppServiceHttpProjectionModel
        {
            HttpOwnerAssemblyName = ownerAssembly,
            AnchorTypeFullName = anchor.ToDisplayString(Display),
            ContractAssemblyName = contract.ContainingAssembly?.Name ?? string.Empty,
            ContractFullName = contractFullName,
            ContractNamespace = contract.ContainingNamespace?.ToDisplayString() ?? string.Empty,
            ContractName = contract.Name,
            RoutePrefix = routePrefix,
            CapabilityIdPrefix = explicitCapabilityPrefix
                ?? AppServiceHttpWireConvention.DefaultCapabilityPrefix + AppServiceHttpWireConvention.CanonicalToken(ownerAssembly),
            RegistrationMode = registrationMode,
            ActivateSeparately = ReadBool(projection, "ActivateSeparately"),
            Actions = actions,
            ReferencedTypes = referenced
                .GroupBy(reference => reference.AssemblyName + "|" + reference.FullMetadataName, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(reference => reference.FullMetadataName, StringComparer.Ordinal)
                .ToList(),
            DeclarationLocation = DescribeLocation(anchor),
        };

        return new AppServiceHttpProjectionBuildResult(model, diagnostics)
        {
            RootSymbols = rootSymbols
                .OrderBy(symbol => symbol.Action, StringComparer.Ordinal)
                .ThenBy(symbol => symbol.Component, StringComparer.Ordinal)
                .ThenBy(symbol => symbol.Display, StringComparer.Ordinal)
                .ToArray(),
        };
    }

    /// <summary>
    /// True when this declaration belongs to the formal AppService HTTP front-end: it names a
    /// ContractType, or it explicitly selects a registration mode. An explicit LegacyStatic
    /// declaration is still formal input so the builder can reject it deterministically with
    /// CCHTTP001 instead of silently skipping it. A mode-less declaration without ContractType is
    /// not materializable and stays outside the formal surface.
    /// </summary>
    public static bool OwnsFormalHttpSurface(AttributeData projection)
    {
        var hasContract = projection.NamedArguments.Any(argument =>
            argument.Key == "ContractType"
            && argument.Value.Kind == TypedConstantKind.Type
            && argument.Value.Value is not null);
        var mode = projection.NamedArguments.FirstOrDefault(argument => argument.Key == "RegistrationMode");
        var hasMode = mode.Key is not null && mode.Value.Kind == TypedConstantKind.Enum;

        return hasContract || hasMode;
    }

    private static AppServiceHttpActionModel? BuildAction(
        CSharpCompilation compilation,
        INamedTypeSymbol contract,
        INamedTypeSymbol anchor,
        IMethodSymbol contractMethod,
        string ownerAssemblyName,
        string contractFullName,
        string? explicitCapabilityPrefix,
        List<AppServiceHttpProjectionDiagnostic> diagnostics,
        List<AppServiceHttpReferenceIdentity> referenced,
        List<AppServiceHttpRootSymbol> rootSymbols)
    {
        var actionName = contractMethod.Name;
        if (contractMethod.TypeParameters.Length > 0)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"action '{actionName}' is an open generic method; the HTTP projection only supports closed signatures",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
            return null;
        }

        if (contractMethod.Parameters.Any(parameter => parameter.RefKind != RefKind.None))
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"action '{actionName}' declares a ref/out/in parameter; the HTTP projection has no by-reference binding",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
            return null;
        }

        var contractAttribute = FindAttribute(contractMethod, ActionAttributeName);
        var implementation = anchor.FindImplementationForInterfaceMember(contractMethod) as IMethodSymbol;
        var implementationAttribute = implementation is null ? null : FindAttribute(implementation, ActionAttributeName);

        if (contractAttribute is not null && implementationAttribute is not null
            && !SameNamedArguments(contractAttribute, implementationAttribute))
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                $"action '{actionName}' is declared on both the contract and the implementation with different values",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
        }

        var declaration = contractAttribute ?? implementationAttribute;

        var parameters = contractMethod.Parameters.Where(parameter => !IsCancellationToken(parameter.Type)).ToList();
        var cancellationToken = contractMethod.Parameters.FirstOrDefault(parameter => IsCancellationToken(parameter.Type));
        if (cancellationToken is null)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                $"action '{actionName}' must accept an optional CancellationToken so the request/kernel token can propagate",
                AppServiceHttpDiagnosticSeverity.Warning,
                contractMethod.ToDisplayString()));
        }

        var scalarParameters = parameters.Where(parameter => IsScalar(parameter.Type)).ToList();
        var complexParameters = parameters.Where(parameter => !IsScalar(parameter.Type)).ToList();
        if (complexParameters.Count > 1)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"action '{actionName}' binds more than one body parameter",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
            return null;
        }

        var explicitVerb = ReadEnum(declaration, "Verb", 0);
        var httpMethod = explicitVerb switch
        {
            1 => "GET",
            2 => "POST",
            3 => "PUT",
            4 => "PATCH",
            5 => "DELETE",
            _ => AppServiceHttpWireConvention.DefaultHttpMethod(actionName),
        };

        var scalarNames = scalarParameters.Select(parameter => parameter.Name).ToList();
        var routeTemplate = (ReadString(declaration, "Route")
                             ?? AppServiceHttpWireConvention.DefaultRoute(actionName, scalarNames)).Trim('/');

        var routePlaceholders = ReadRoutePlaceholders(routeTemplate);
        var routeParameters = scalarParameters.Where(parameter => routePlaceholders.Contains(parameter.Name)).ToList();
        var queryParameters = scalarParameters.Where(parameter => !routePlaceholders.Contains(parameter.Name)).ToList();
        foreach (var placeholder in routePlaceholders.Where(placeholder => scalarParameters.All(parameter => parameter.Name != placeholder)))
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                $"route '{routeTemplate}' declares '{{{placeholder}}}' but action '{actionName}' has no matching scalar parameter",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
        }

        var bodyParameter = complexParameters.SingleOrDefault();
        var explicitBody = ReadEnum(declaration, "Body", 0);
        var bodyPolicy = explicitBody switch
        {
            1 => AppServiceHttpBodyPolicy.None,
            2 => AppServiceHttpBodyPolicy.Required,
            3 => AppServiceHttpBodyPolicy.Optional,
            _ => bodyParameter is null ? AppServiceHttpBodyPolicy.None : AppServiceHttpBodyPolicy.Required,
        };

        if (bodyPolicy == AppServiceHttpBodyPolicy.None && bodyParameter is not null)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                $"action '{actionName}' declares Body = None but binds a body parameter",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
        }

        var kind = ReadEnum(declaration, "Kind", 0) switch
        {
            1 => AppServiceHttpOperationKind.Query,
            2 => AppServiceHttpOperationKind.Command,
            _ => httpMethod is "POST" or "PUT" or "PATCH" or "DELETE"
                ? AppServiceHttpOperationKind.Command
                : AppServiceHttpOperationKind.Query,
        };

        var requiresConcurrencyToken = ReadBool(declaration, "RequiresConcurrencyToken");
        if (requiresConcurrencyToken && routeParameters.Count == 0)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                $"action '{actionName}' requires a concurrency token but has no route identity",
                AppServiceHttpDiagnosticSeverity.Warning,
                contractMethod.ToDisplayString()));
        }

        var requiresValidator = ReadBool(declaration, "RequiresValidator");
        string? validatorImplementation = null;
        string? validatorContract = null;
        if (requiresValidator)
        {
            if (bodyParameter is null || bodyPolicy == AppServiceHttpBodyPolicy.None)
            {
                diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                    AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                    $"action '{actionName}' declares RequiresValidator but binds no request body",
                    AppServiceHttpDiagnosticSeverity.Error,
                    contractMethod.ToDisplayString()));
            }
            else if (bodyPolicy != AppServiceHttpBodyPolicy.Required)
            {
                diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                    AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                    $"action '{actionName}' declares RequiresValidator but its body is optional; a required validator needs a required body",
                    AppServiceHttpDiagnosticSeverity.Error,
                    contractMethod.ToDisplayString()));
            }
            else
            {
                var validators = FindBodyValidators(compilation, bodyParameter.Type);
                var bodyDisplay = bodyParameter.Type.ToDisplayString(Display);
                validatorContract = "global::FluentValidation.IValidator<" + bodyDisplay + ">";
                if (validators.Count == 0)
                {
                    diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                        AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                        $"action '{actionName}' declares RequiresValidator but no accessible closed IValidator<"
                        + bodyDisplay + "> implementation was found in the HTTP owner assembly, the body's assembly, or referenced assemblies",
                        AppServiceHttpDiagnosticSeverity.Error,
                        contractMethod.ToDisplayString()));
                }
                else if (validators.Count > 1)
                {
                    diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                        AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                        $"action '{actionName}' declares RequiresValidator but multiple IValidator<" + bodyDisplay
                        + "> implementations were found ("
                        + string.Join(", ", validators.Select(validator => validator.ToDisplayString(Display)))
                        + "); exactly one typed validator is required",
                        AppServiceHttpDiagnosticSeverity.Error,
                        contractMethod.ToDisplayString()));
                }
                else
                {
                    validatorImplementation = validators[0].ToDisplayString(Display);
                }
            }
        }

        var permissions = ReadStringArray(declaration, "Permissions");
        var contextRequirement = ReadEnum(declaration, "Context", 0) switch
        {
            2 => AppServiceHttpContextRequirement.Tenant,
            3 => AppServiceHttpContextRequirement.Anonymous,
            _ => AppServiceHttpContextRequirement.Host,
        };
        if (contextRequirement == AppServiceHttpContextRequirement.Anonymous && permissions.Count > 0)
        {
            diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                AppServiceHttpDiagnosticCodes.ActionDeclarationContradiction,
                $"action '{actionName}' declares Context = Anonymous but also declares permissions; an anonymous action must not require permissions",
                AppServiceHttpDiagnosticSeverity.Error,
                contractMethod.ToDisplayString()));
        }
        var (resultType, resultKind) = UnwrapResult(contractMethod.ReturnType);
        var needsEnvelope = parameters.Count > 1 || requiresConcurrencyToken;

        var scalarInputs = scalarParameters
            .Select(parameter => new AppServiceHttpInputParameter
            {
                Name = parameter.Name,
                TypeFullName = DisplayType(parameter.Type),
                Binding = routePlaceholders.Contains(parameter.Name) ? "route" : "query",
            })
            .ToList();

        var boundParameters = new List<AppServiceHttpBoundParameter>();
        var routeIdentitySeen = false;
        // The concurrency token maps onto the contract's optional string parameter when one exists
        // (Ticket's DeleteAsync(id, expectedStamp, ct)); otherwise it is an input-only Header member.
        var stampParameter = requiresConcurrencyToken
            ? contractMethod.Parameters.FirstOrDefault(parameter =>
                !IsCancellationToken(parameter.Type)
                && parameter.Type.ToDisplayString() == "string?"
                && parameter.Name != routeParameters.FirstOrDefault()?.Name)
            : null;
        foreach (var parameter in contractMethod.Parameters)
        {
            if (IsCancellationToken(parameter.Type))
            {
                boundParameters.Add(new AppServiceHttpBoundParameter
                {
                    Name = parameter.Name,
                    TypeFullName = parameter.Type.ToDisplayString(Display),
                    Source = "CancellationToken",
                    Required = false,
                    ScalarKind = AppServiceHttpScalarKind.NotScalar,
                    MemberName = parameter.Name,
                });
                continue;
            }

            var isRoute = routePlaceholders.Contains(parameter.Name);
            var isBody = !IsScalar(parameter.Type) && !SymbolEqualityComparer.Default.Equals(parameter, stampParameter);
            var scalarKind = isBody ? AppServiceHttpScalarKind.NotScalar : MapScalarKind(parameter.Type);
            if (!isBody && scalarKind == AppServiceHttpScalarKind.Unsupported)
            {
                diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
                    AppServiceHttpDiagnosticCodes.UnsupportedDeclaration,
                    $"action '{actionName}' parameter '{parameter.Name}' has a scalar type with no bounded HTTP binder",
                    AppServiceHttpDiagnosticSeverity.Error,
                    contractMethod.ToDisplayString()));
            }

            var memberName = isBody
                ? CrestCreates.Tooling.CrudGeneration.CrudEnvelopeConvention.BodyMember
                : isRoute && !routeIdentitySeen
                    ? CrestCreates.Tooling.CrudGeneration.CrudEnvelopeConvention.RouteIdentityMember
                    : Inc(parameter.Name);
            if (isRoute && !routeIdentitySeen)
            {
                routeIdentitySeen = true;
            }

            var isStamp = SymbolEqualityComparer.Default.Equals(parameter, stampParameter);
            boundParameters.Add(new AppServiceHttpBoundParameter
            {
                Name = parameter.Name,
                TypeFullName = DisplayType(parameter.Type),
                ClrTypeFullName = ClrTypeOf(parameter.Type),
                Source = isStamp ? "Header" : isBody ? "Body" : isRoute ? "Route" : "Query",
                Required = isStamp ? false : !IsNullableScalar(parameter.Type),
                ScalarKind = isStamp ? AppServiceHttpScalarKind.String : scalarKind,
                MemberName = isStamp ? "IfMatch" : memberName,
            });
        }

        if (requiresConcurrencyToken && stampParameter is null)
        {
            boundParameters.Add(new AppServiceHttpBoundParameter
            {
                Name = "IfMatch",
                TypeFullName = "global::System.String?",
                ClrTypeFullName = "global::System.String",
                Source = "Header",
                Required = false,
                ScalarKind = AppServiceHttpScalarKind.String,
                MemberName = "IfMatch",
                IsContractParameter = false,
            });
        }

        foreach (var parameter in parameters)
        {
            AddReference(referenced, parameter.Type, compilation.AssemblyName ?? string.Empty, isContract: false);
        }

        if (resultType is not null)
        {
            AddReference(referenced, resultType, compilation.AssemblyName ?? string.Empty, isContract: false);
        }

        foreach (var bound in boundParameters.Where(parameter => parameter.Source != "CancellationToken"))
        {
            var symbol = bound.IsContractParameter
                ? contractMethod.Parameters.FirstOrDefault(parameter => parameter.Name == bound.Name)?.Type
                : bound.Source == "Header"
                    ? compilation.GetSpecialType(SpecialType.System_String)
                    : null;
            if (symbol is null)
            {
                continue;
            }

            rootSymbols.Add(new AppServiceHttpRootSymbol(
                actionName,
                bound.Source == "Body" ? "Body" : "CapabilityInput",
                bound.ClrTypeFullName ?? bound.TypeFullName,
                symbol));
        }

        if (resultType is not null)
        {
            rootSymbols.Add(new AppServiceHttpRootSymbol(
                actionName,
                "Payload",
                resultType.ToDisplayString(Display),
                resultType));
        }

        var capabilityId = explicitCapabilityPrefix is null
            ? AppServiceHttpWireConvention.DefaultCapabilityId(ownerAssemblyName, contractFullName, actionName)
            : explicitCapabilityPrefix + "." + AppServiceHttpWireConvention.ToKebabCase(AppServiceHttpWireConvention.TrimAsyncSuffix(actionName));
        return new AppServiceHttpActionModel
        {
            Name = actionName,
            HttpMethod = httpMethod,
            RoutePattern = routeTemplate,
            OperationKind = kind,
            BodyPolicy = bodyPolicy,
            Permissions = permissions,
            ContextRequirement = contextRequirement,
            CapabilityId = capabilityId,
            EndpointId = AppServiceHttpWireConvention.EndpointId(capabilityId),
            ClosedContractMethodSignature = ClosedSignature(contractMethod),
            CancellationTokenParameterName = cancellationToken?.Name,
            Parameters = boundParameters,
            BodyTypeFullName = bodyParameter is null ? null : DisplayType(bodyParameter.Type),
            ResultTypeFullName = resultType?.ToDisplayString(Display),
            ResultKind = resultKind,
            ResultIsValueType = resultType?.IsValueType == true,
            RouteIdentityParameterName = routeParameters.FirstOrDefault()?.Name,
            ScalarInputs = scalarInputs,
            InputEnvelopeFullName = needsEnvelope
                ? AppServiceHttpWireConvention.EnvelopeFullName(ownerAssemblyName, contractFullName, actionName)
                : null,
            RequiresConcurrencyToken = requiresConcurrencyToken,
            RequiresValidator = requiresValidator,
            ValidatorImplementationFullName = validatorImplementation,
            ValidatorContractFullName = validatorContract,
        };
    }

    /// <summary>
    /// Build-time discovery of the closed validator for a body type. The HTTP owner assembly, the
    /// assembly that declares the body and the host's referenced assemblies are scanned so that a
    /// host-owned projection can use validators that ship with the referenced Application layer.
    /// </summary>
    private static IReadOnlyList<INamedTypeSymbol> FindBodyValidators(CSharpCompilation compilation, ITypeSymbol bodyType)
    {
        var validatorInterface = compilation.GetTypeByMetadataName("FluentValidation.IValidator`1");
        var matches = new List<INamedTypeSymbol>();
        if (validatorInterface is null)
        {
            return matches;
        }

        var assemblies = new List<IAssemblySymbol>();
        var seen = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
        void AddAssembly(IAssemblySymbol? assembly)
        {
            if (assembly is not null && seen.Add(assembly))
            {
                assemblies.Add(assembly);
            }
        }

        AddAssembly(compilation.Assembly);
        AddAssembly(bodyType.ContainingAssembly);
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol referencedAssembly)
            {
                AddAssembly(referencedAssembly);
            }
        }

        foreach (var assembly in assemblies)
        {
            CollectValidators(compilation, assembly.GlobalNamespace, bodyType, validatorInterface, matches);
        }

        return matches
            .OrderBy(match => match.ToDisplayString(Display), StringComparer.Ordinal)
            .ToList();
    }

    private static void CollectValidators(
        CSharpCompilation compilation,
        INamespaceSymbol container,
        ITypeSymbol bodyType,
        INamedTypeSymbol validatorInterface,
        List<INamedTypeSymbol> matches)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamespaceSymbol childNamespace)
            {
                CollectValidators(compilation, childNamespace, bodyType, validatorInterface, matches);
                continue;
            }

            if (member is not INamedTypeSymbol type)
            {
                continue;
            }

            if (type.TypeKind == TypeKind.Class
                && !type.IsAbstract
                && !type.IsStatic
                && type.DeclaredAccessibility == Accessibility.Public
                && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly)
                && ImplementsClosedValidator(type, bodyType, validatorInterface))
            {
                matches.Add(type);
            }

            foreach (var nested in type.GetTypeMembers())
            {
                CollectValidatorType(compilation, nested, bodyType, validatorInterface, matches);
            }
        }
    }

    private static void CollectValidatorType(
        CSharpCompilation compilation,
        INamedTypeSymbol type,
        ITypeSymbol bodyType,
        INamedTypeSymbol validatorInterface,
        List<INamedTypeSymbol> matches)
    {
        if (type.TypeKind == TypeKind.Class
            && !type.IsAbstract
            && !type.IsStatic
            && type.DeclaredAccessibility == Accessibility.Public
            && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly)
            && ImplementsClosedValidator(type, bodyType, validatorInterface))
        {
            matches.Add(type);
        }

        foreach (var nested in type.GetTypeMembers())
        {
            CollectValidatorType(compilation, nested, bodyType, validatorInterface, matches);
        }
    }

    private static bool ImplementsClosedValidator(
        INamedTypeSymbol type,
        ITypeSymbol bodyType,
        INamedTypeSymbol validatorInterface)
    {
        foreach (var implemented in type.AllInterfaces)
        {
            if (implemented.IsGenericType
                && SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, validatorInterface)
                && implemented.TypeArguments.Length == 1
                && SymbolEqualityComparer.Default.Equals(implemented.TypeArguments[0], bodyType))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Self-contract scope: only public instance methods explicitly marked with
    /// [AppServiceHttpAction]. Unannotated public methods (helpers, context accessors) are never
    /// exposed, so the action set stays an explicit declaration.
    /// </summary>
    private static IEnumerable<IMethodSymbol> EnumerateSelfContractMethods(INamedTypeSymbol contract)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in contract.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.MethodKind != MethodKind.Ordinary
                || method.IsStatic
                || method.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            if (FindAttribute(method, ActionAttributeName) is null)
            {
                continue;
            }

            var signature = ClosedSignature(method);
            if (seen.Add(signature))
            {
                yield return method;
            }
        }
    }

    private static IEnumerable<IMethodSymbol> EnumerateContractMethods(INamedTypeSymbol contract)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in new[] { contract }.Concat(contract.AllInterfaces))
        {
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.MethodKind != MethodKind.Ordinary
                    || method.IsStatic
                    || method.DeclaredAccessibility != Accessibility.Public)
                {
                    // Private interface helpers (C# 8 default-interface members) are implementation
                    // details, not HTTP actions (review finding S21-R1-04).
                    continue;
                }

                var signature = ClosedSignature(method);
                if (seen.Add(signature))
                {
                    yield return method;
                }
            }
        }
    }

    private static string ClosedSignature(IMethodSymbol method)
    {
        var parameters = string.Join(", ", method.Parameters.Select(parameter =>
            parameter.Type.ToDisplayString(Display) + " " + parameter.Name));
        return method.ReturnType.ToDisplayString(Display) + " " + method.Name + "(" + parameters + ")";
    }

    private static (ITypeSymbol? Type, AppServiceHttpResultKind Kind) UnwrapResult(ITypeSymbol returnType)
    {
        if (returnType.SpecialType == SpecialType.System_Void)
        {
            return (null, AppServiceHttpResultKind.Void);
        }

        if (returnType is INamedTypeSymbol named)
        {
            if (named.IsGenericType
                && named.ConstructedFrom.ToDisplayString() is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")
            {
                var kind = named.Name == "Task"
                    ? AppServiceHttpResultKind.TaskValue
                    : AppServiceHttpResultKind.ValueTaskValue;
                return (named.TypeArguments[0], kind);
            }

            if (named.Name is "Task" or "ValueTask"
                && named.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks")
            {
                return (null, named.Name == "Task"
                    ? AppServiceHttpResultKind.TaskVoid
                    : AppServiceHttpResultKind.ValueTaskVoid);
            }
        }

        return (returnType, AppServiceHttpResultKind.SyncValue);
    }

    private static AppServiceHttpScalarKind MapScalarKind(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return MapScalarKind(nullable.TypeArguments[0]);
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return AppServiceHttpScalarKind.Enum;
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean => AppServiceHttpScalarKind.Boolean,
            SpecialType.System_Char => AppServiceHttpScalarKind.Char,
            SpecialType.System_SByte => AppServiceHttpScalarKind.SByte,
            SpecialType.System_Byte => AppServiceHttpScalarKind.Byte,
            SpecialType.System_Int16 => AppServiceHttpScalarKind.Int16,
            SpecialType.System_Int32 => AppServiceHttpScalarKind.Int32,
            SpecialType.System_UInt32 => AppServiceHttpScalarKind.UInt32,
            SpecialType.System_Int64 => AppServiceHttpScalarKind.Int64,
            SpecialType.System_UInt64 => AppServiceHttpScalarKind.UInt64,
            SpecialType.System_Single => AppServiceHttpScalarKind.Single,
            SpecialType.System_Double => AppServiceHttpScalarKind.Double,
            SpecialType.System_Decimal => AppServiceHttpScalarKind.Decimal,
            SpecialType.System_String => AppServiceHttpScalarKind.String,
            _ => type.ToDisplayString() switch
            {
                "System.Guid" => AppServiceHttpScalarKind.Guid,
                "System.DateTime" => AppServiceHttpScalarKind.DateTime,
                "System.DateTimeOffset" => AppServiceHttpScalarKind.DateTimeOffset,
                _ => AppServiceHttpScalarKind.Unsupported,
            },
        };
    }

    private static string Inc(string name) => char.ToUpperInvariant(name[0]) + name.Substring(1);

    internal static bool IsScalar(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return IsScalar(nullable.TypeArguments[0]);
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        if (type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char
            or SpecialType.System_SByte or SpecialType.System_Byte
            or SpecialType.System_Int16 or SpecialType.System_UInt16
            or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_Single or SpecialType.System_Double
            or SpecialType.System_Decimal or SpecialType.System_String)
        {
            return true;
        }

        return type.ToDisplayString() is "System.Guid" or "System.DateTime" or "System.DateTimeOffset"
            or "System.TimeSpan" or "System.DateOnly" or "System.TimeOnly";
    }

    /// <summary>CLR display for <c>typeof</c>: reference nullable annotations are illegal there, Nullable&lt;T&gt; is not.</summary>
    private static string ClrTypeOf(ITypeSymbol type)
    {
        var display = type.ToDisplayString(Display);
        return type.IsReferenceType && display.EndsWith("?", StringComparison.Ordinal)
            ? display.Substring(0, display.Length - 1)
            : display;
    }

    /// <summary>Type display that keeps nullable reference annotations (the wire shape serializes them).</summary>
    private static string DisplayType(ITypeSymbol type)
    {
        var display = type.ToDisplayString(Display);
        return type.IsReferenceType
               && type.NullableAnnotation == NullableAnnotation.Annotated
               && !display.EndsWith("?", StringComparison.Ordinal)
            ? display + "?"
            : display;
    }

    private static bool IsNullableScalar(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }

        return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
    }

    private static bool IsCancellationToken(ITypeSymbol type)
        => type.ToDisplayString() == "System.Threading.CancellationToken";

    private static HashSet<string> ReadRoutePlaceholders(string route)
    {
        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        while (index < route.Length)
        {
            var open = route.IndexOf('{', index);
            if (open < 0)
            {
                break;
            }

            var close = route.IndexOf('}', open + 1);
            if (close < 0)
            {
                break;
            }

            var name = route.Substring(open + 1, close - open - 1).Split(':')[0].Trim();
            if (name.Length > 0)
            {
                placeholders.Add(name);
            }

            index = close + 1;
        }

        return placeholders;
    }

    private static void AddReference(
        List<AppServiceHttpReferenceIdentity> references,
        ITypeSymbol type,
        string ownerAssemblyName,
        bool isContract)
    {
        if (type is IArrayTypeSymbol array)
        {
            AddReference(references, array.ElementType, ownerAssemblyName, isContract);
            return;
        }

        if (type is INamedTypeSymbol named)
        {
            foreach (var argument in named.TypeArguments)
            {
                AddReference(references, argument, ownerAssemblyName, isContract: false);
            }

            var assembly = named.ContainingAssembly?.Name;
            if (named.TypeKind != TypeKind.Error
                && !string.IsNullOrEmpty(assembly)
                && !string.Equals(assembly, ownerAssemblyName, StringComparison.Ordinal)
                && !IsPlatformAssembly(assembly!))
            {
                references.Add(new AppServiceHttpReferenceIdentity
                {
                    AssemblyName = assembly!,
                    FullMetadataName = named.ToDisplayString(Display).Replace("global::", string.Empty),
                    IsContract = isContract,
                });
            }
        }
    }

    private static bool IsPlatformAssembly(string assemblyName)
        => assemblyName.StartsWith("System", StringComparison.Ordinal)
           || assemblyName.StartsWith("Microsoft", StringComparison.Ordinal)
           || assemblyName is "netstandard" or "mscorlib";

    private static AttributeData? FindAttribute(ISymbol symbol, string attributeFullName)
        => symbol.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == attributeFullName);

    private static ITypeSymbol? ReadType(AttributeData attribute, string name)
        => attribute.NamedArguments
            .Where(argument => argument.Key == name && argument.Value.Kind == TypedConstantKind.Type)
            .Select(argument => argument.Value.Value as ITypeSymbol)
            .FirstOrDefault();

    private static string? ReadString(AttributeData? attribute, string name)
        => attribute?.NamedArguments
            .Where(argument => argument.Key == name && argument.Value.Value is string)
            .Select(argument => argument.Value.Value as string)
            .FirstOrDefault();

    private static int ReadEnum(AttributeData? attribute, string name, int fallback)
    {
        var constant = attribute?.NamedArguments
            .Where(argument => argument.Key == name)
            .Select(argument => argument.Value)
            .FirstOrDefault();
        if (constant is not { Kind: TypedConstantKind.Enum or TypedConstantKind.Primitive }
            || constant.Value.Value is null)
        {
            return fallback;
        }

        try
        {
            return Convert.ToInt32(constant.Value.Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return fallback;
        }
    }

    private static bool ReadBool(AttributeData? attribute, string name)
    {
        var values = attribute?.NamedArguments
            .Where(argument => argument.Key == name && argument.Value.Value is bool)
            .Select(argument => (bool)argument.Value.Value!)
            .ToList();
        return values is { Count: > 0 } && values[0];
    }

    private static IReadOnlyList<string> ReadStringArray(AttributeData? attribute, string name)
    {
        var constant = attribute?.NamedArguments
            .Where(argument => argument.Key == name)
            .Select(argument => argument.Value)
            .FirstOrDefault();
        if (constant is not { Kind: TypedConstantKind.Array } array)
        {
            return Array.Empty<string>();
        }

        return array.Values.Select(value => value.Value as string ?? string.Empty)
            .Where(value => value.Length > 0)
            .ToArray();
    }

    private static bool SameNamedArguments(AttributeData left, AttributeData right)
    {
        var leftValues = left.NamedArguments.Select(argument => argument.Key + "=" + Render(argument.Value)).OrderBy(value => value, StringComparer.Ordinal);
        var rightValues = right.NamedArguments.Select(argument => argument.Key + "=" + Render(argument.Value)).OrderBy(value => value, StringComparer.Ordinal);
        return leftValues.SequenceEqual(rightValues, StringComparer.Ordinal);
    }

    private static string Render(TypedConstant constant)
        => constant.Kind switch
        {
            TypedConstantKind.Array => string.Join(",", constant.Values.Select(Render)),
            TypedConstantKind.Type => (constant.Value as ITypeSymbol)?.ToDisplayString(Display) ?? "?",
            _ => constant.Value?.ToString() ?? "null",
        };

    private static string DescribeLocation(ISymbol symbol)
    {
        var location = symbol.Locations.FirstOrDefault(location => location.IsInSource);
        if (location is null)
        {
            return "<metadata>";
        }

        var lineSpan = location.GetLineSpan();
        return lineSpan.Path + ":" + (lineSpan.StartLinePosition.Line + 1) + ":" + (lineSpan.StartLinePosition.Character + 1);
    }

    private static AppServiceHttpProjectionBuildResult Failed(
        List<AppServiceHttpProjectionDiagnostic> diagnostics,
        string id,
        string message,
        ISymbol member)
    {
        diagnostics.Add(new AppServiceHttpProjectionDiagnostic(
            id, message, AppServiceHttpDiagnosticSeverity.Error, member.ToDisplayString()));
        return new AppServiceHttpProjectionBuildResult(null, diagnostics);
    }
}
