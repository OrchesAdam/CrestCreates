using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using CrestCreates.CodeGenerator.CrudServiceGenerator;
using CrestCreates.CodeGenerator.ObjectMappingGenerator;
using CrestCreates.CodeGenerator.RepositoryGenerator;
using CrestCreates.Tooling.CrudGeneration;
using static CrestCreates.CodeGenerator.EntityGenerator.EntityEmissionFacts;

namespace CrestCreates.CodeGenerator.EntityGenerator
{
    [Generator]
    public class EntitySourceGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var entityClasses = context.SyntaxProvider
                .CreateSyntaxProvider(
                    predicate: static (node, _) => IsEntityCandidate(node),
                    transform: static (ctx, _) => GetEntityClass(ctx))
                .Where(static x => x is not null)
                .Collect();

            // #128 S2 item ①: the CRUD precompile manifest owns the concrete artifacts it materialized.
            var ownedCrudArtifacts = context.AdditionalTextsProvider
                .Collect()
                .Select(static (texts, _) => CrudArtifactOwnership.Read(texts))
                .WithComparer(CrudArtifactOwnership.ContentComparer);

            var compilationAndClasses = context.CompilationProvider
                .Combine(entityClasses)
                .Combine(ownedCrudArtifacts);

            context.RegisterSourceOutput(compilationAndClasses, ExecuteGeneration);
        }

        private static bool IsEntityCandidate(SyntaxNode node)
        {
            return node is ClassDeclarationSyntax classDeclaration && classDeclaration.AttributeLists.Count > 0;
        }

        private static INamedTypeSymbol? GetEntityClass(GeneratorSyntaxContext context)
        {
            var classDeclaration = (ClassDeclarationSyntax)context.Node;
            var symbol = context.SemanticModel.GetDeclaredSymbol(classDeclaration) as INamedTypeSymbol;
            
            if (symbol != null && HasEntityAttribute(symbol))
            {
                return symbol;
            }
            
            return null;
        }

        private static bool HasEntityAttribute(INamedTypeSymbol symbol)
        {
            return symbol.GetAttributes().Any(attr =>
                attr.AttributeClass?.Name == "EntityAttribute" || attr.AttributeClass?.Name == "Entity");
        }

        private void ExecuteGeneration(
            SourceProductionContext context,
            ((Compilation Compilation, ImmutableArray<INamedTypeSymbol?> EntityClasses) Inputs, ImmutableSortedSet<string> OwnedCrudArtifacts) input)
        {
            var (compilation, entityClasses) = input.Inputs;
            var ownedCrudArtifacts = input.OwnedCrudArtifacts;
            if (entityClasses.IsDefaultOrEmpty) return;

            var hasPermissionName = compilation.GetTypeByMetadataName("CrestCreates.Core.Abstractions.Identity.PermissionName") != null;
            var hasPermissionDefinitionProvider =
                compilation.GetTypeByMetadataName("CrestCreates.Authorization.Abstractions.IPermissionDefinitionProvider") != null;
            var permissionGroups = new List<(string GroupName, List<string> Permissions)>();

            var processedEntities = new HashSet<string>();

            foreach (var entityClass in entityClasses)
            {
                if (entityClass == null) continue;

                var entityFullName = entityClass.ToDisplayString();
                if (processedEntities.Contains(entityFullName)) continue;

                processedEntities.Add(entityFullName);

                try
                {
                    GenerateRepositoryBase(context, entityClass);

                    if (HasAttribute(entityClass, "EntityAttribute") && GetAttributeProperty(entityClass, "GenerateRepository", true))
                    {
                        var repositoryProvider = GetAttributeProperty(entityClass, "OrmProvider", "EfCore");
                        if (!string.Equals(repositoryProvider, "PalOrm", StringComparison.Ordinal))
                        {
                            GenerateRepositoryInterface(context, entityClass);
                        }

                        GenerateRepositoryImplementation(context, entityClass);
                    }

                    GenerateOrmMappings(context, entityClass);
                    var dtoNamespace = GetTargetNamespace(entityClass.ContainingNamespace.ToDisplayString(), GeneratedCodeType.Dto);
                    if (IsDtoOccupiedExternally(compilation, $"{dtoNamespace}.{entityClass.Name}Dto"))
                        ReportDtoCollision(context, entityClass, $"{dtoNamespace}.{entityClass.Name}Dto");
                    else
                        GenerateEntityDto(context, entityClass, ownedCrudArtifacts);
                    if (IsDtoOccupiedExternally(compilation, $"{dtoNamespace}.Create{entityClass.Name}Dto"))
                        ReportDtoCollision(context, entityClass, $"{dtoNamespace}.Create{entityClass.Name}Dto");
                    else
                        GenerateCreateEntityDto(context, entityClass, ownedCrudArtifacts);
                    if (IsDtoOccupiedExternally(compilation, $"{dtoNamespace}.Update{entityClass.Name}Dto"))
                        ReportDtoCollision(context, entityClass, $"{dtoNamespace}.Update{entityClass.Name}Dto");
                    else
                        GenerateUpdateEntityDto(context, entityClass, ownedCrudArtifacts);
                    GenerateObjectMappingDeclarations(context, entityClass, ownedCrudArtifacts);
                    GenerateEntityExtensions(context, entityClass);
                    GenerateValidationRules(context, entityClass);

                    if (GetAttributeProperty(entityClass, "GeneratePermissions", true))
                    {
                        var contribution = GenerateEntityPermissions(context, entityClass, hasPermissionName);
                        if (hasPermissionDefinitionProvider && contribution.Permissions.Count > 0)
                        {
                            permissionGroups.Add(contribution);
                        }
                    }
                }
                catch (Exception ex)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        new DiagnosticDescriptor(CodeGeneratorDiagnosticCodes.EntityGenerationErrorValue, "Code generation error",
                            $"Error generating code for {entityFullName}: {ex.Message}",
                            "CodeGeneration", DiagnosticSeverity.Warning, true),
                        Location.None));
                }
            }

            if (hasPermissionDefinitionProvider && permissionGroups.Count > 0)
            {
                GenerateEntityPermissionDefinitionProvider(
                    context,
                    compilation.AssemblyName ?? "Generated",
                    permissionGroups
                        .OrderBy(group => group.GroupName, StringComparer.Ordinal)
                        .ToList());
            }
        }

        private string GetTargetNamespace(string entityNamespace, GeneratedCodeType codeType)
        {
            if (!entityNamespace.Contains(".Domain.Entities"))
            {
                return codeType switch
                {
                    GeneratedCodeType.Dto => $"{entityNamespace}.Dtos",
                    GeneratedCodeType.CreateDto => $"{entityNamespace}.Dtos",
                    GeneratedCodeType.UpdateDto => $"{entityNamespace}.Dtos",
                    GeneratedCodeType.MappingProfile => $"{entityNamespace}.Mappings",
                    _ => entityNamespace
                };
            }

            var baseNamespace = entityNamespace.Replace(".Domain.Entities", "");

            return codeType switch
            {
                GeneratedCodeType.Dto => $"{baseNamespace}.Application.Contracts.DTOs",
                GeneratedCodeType.CreateDto => $"{baseNamespace}.Application.Contracts.DTOs",
                GeneratedCodeType.UpdateDto => $"{baseNamespace}.Application.Contracts.DTOs",
                GeneratedCodeType.MappingProfile => $"{baseNamespace}.Application",
                _ => entityNamespace
            };
        }

        private static bool IsDtoOccupiedExternally(Compilation compilation, string fullMetadataName)
        {
            var existing = compilation.GetTypeByMetadataName(fullMetadataName);
            return existing != null
                && !SymbolEqualityComparer.Default.Equals(existing.ContainingAssembly, compilation.Assembly);
        }

        private static void ReportDtoCollision(SourceProductionContext context, INamedTypeSymbol entityClass, string fullMetadataName)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                new DiagnosticDescriptor(
                    CodeGeneratorDiagnosticCodes.EntityDtoCollisionWarningValue,
                    "Entity DTO name collision",
                    "DTO '{0}' already exists in a referenced assembly; skipping generation. Extend the generated partial DTO in the entity assembly or rename the hand-written type to avoid CS0436 and split validator binding.",
                    "CodeGeneration",
                    DiagnosticSeverity.Warning,
                    isEnabledByDefault: true),
                entityClass.Locations.FirstOrDefault(),
                fullMetadataName));
        }

        private enum GeneratedCodeType
        {
            Dto,
            CreateDto,
            UpdateDto,
            MappingProfile
        }

        // Platform infrastructure properties that must never appear in DTOs.
        private static readonly HashSet<string> s_platformExclusions = new(StringComparer.Ordinal)
        {
            "DomainEvents",       // internal domain-event collection — belongs to Entity<TId>
        };

        private List<IPropertySymbol> GetAllEntityProperties(INamedTypeSymbol entityClass)
        {
            var properties = new List<IPropertySymbol>();
            var propertyNames = new HashSet<string>();

            // Walk the full base-type chain so inherited properties (e.g. ConcurrencyStamp
            // declared on AuditedEntity<TId>) are collected.  GetMembers() alone only returns
            // directly-declared members, not inherited ones from referenced assemblies.
            for (var current = entityClass; current != null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member is not IPropertySymbol property || property.IsStatic)
                        continue;

                    if (s_platformExclusions.Contains(property.Name))
                        continue;

                    if (propertyNames.Contains(property.Name))
                        continue;

                    propertyNames.Add(property.Name);
                    properties.Add(property);
                }
            }

            return properties;
        }

        private List<IPropertySymbol> GetInputEntityProperties(INamedTypeSymbol entityClass, bool includeConcurrencyStamp)
        {
            return GetAllEntityProperties(entityClass)
                .Where(IsReadableInputProperty)
                .Where(p => !ObjectMappingProtectedFields.IsProtectedInputProperty(p.Name, includeConcurrencyStamp))
                .Where(p => !IsNavigationProperty(p))
                .ToList();
        }

        private static bool IsReadableInputProperty(IPropertySymbol property)
        {
            if (property.IsStatic)
                return false;

            if (property.GetMethod is null || property.GetMethod.DeclaredAccessibility != Accessibility.Public)
                return false;

            return property.SetMethod is not null;
        }

        private void GenerateRepositoryInterface(SourceProductionContext context, INamedTypeSymbol entityClass)
        {
            var entityName = entityClass.Name;
            var idType = GetEntityIdType(entityClass);
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();

            var sourceCode = "#nullable enable\n";
            sourceCode += "// <auto-generated /\n";
            sourceCode += "using System;\n";
            sourceCode += "using System.Collections.Generic;\n";
            sourceCode += "using System.Linq;\n";
            sourceCode += "using System.Linq.Expressions;\n";
            sourceCode += "using System.Threading;\n";
            sourceCode += "using System.Threading.Tasks;\n";
            sourceCode += "using " + namespaceName + ";\n";
            sourceCode += "\n";
            sourceCode += "namespace " + namespaceName + ".Repositories\n";
            sourceCode += "{\n";
            sourceCode += "    /// <summary>\n";
            sourceCode += "    /// " + entityName + " 实体的仓储接口\n";
            sourceCode += "    /// </summary>\n";
            sourceCode += "    partial interface I" + entityName + "Repository\n";
            sourceCode += "    {\n";
            sourceCode += "        // 基础仓库方法\n";
            sourceCode += "        Task<" + entityName + "> GetByIdAsync(" + idType + " id, CancellationToken cancellationToken = default);\n";
            sourceCode += "        Task<List<" + entityName + ">> GetAllAsync(CancellationToken cancellationToken = default);\n";
            sourceCode += "        Task<" + entityName + "> AddAsync(" + entityName + " entity, CancellationToken cancellationToken = default);\n";
            sourceCode += "        Task<" + entityName + "> UpdateAsync(" + entityName + " entity, CancellationToken cancellationToken = default);\n";
            sourceCode += "        Task DeleteAsync(" + entityName + " entity, CancellationToken cancellationToken = default);\n";
            sourceCode += "        Task<List<" + entityName + ">> FindAsync(Expression<Func<" + entityName + ", bool>> predicate, CancellationToken cancellationToken = default);\n";
            sourceCode += "\n";
            sourceCode += "        // 基于实体属性的查询方法\n";
            sourceCode += GenerateRepositoryQueryMethods(entityClass);
            sourceCode += "\n";
            sourceCode += "        // 分页查询方法\n";
            sourceCode += "        Task<(List<" + entityName + "> Items, int TotalCount)> GetPagedListAsync(\n";
            sourceCode += "            int pageNumber, \n";
            sourceCode += "            int pageSize, \n";
            sourceCode += "            Expression<Func<" + entityName + ", bool>>? predicate = null,\n";
            sourceCode += "            Expression<Func<" + entityName + ", object>>? orderBy = null,\n";
            sourceCode += "            bool ascending = true,\n";
            sourceCode += "            CancellationToken cancellationToken = default);\n";
            sourceCode += "\n";
            sourceCode += "        // 软删除相关方法（如果支持）\n";
            sourceCode += IsFullyAudited(entityClass) ? GenerateSoftDeleteMethods(entityName, idType) : string.Empty;
            sourceCode += "    }\n";
            sourceCode += "}";

            context.AddSource("I" + entityName + "Repository.g.cs", SourceText.From(sourceCode, Encoding.UTF8));
        }

        private void GenerateRepositoryImplementation(SourceProductionContext context, INamedTypeSymbol entityClass)
        {
            var ormProvider = GetAttributeProperty(entityClass, "OrmProvider", "EfCore");
            var providerDiagnostic = RepositoryGeneratorDiagnostics.Create(entityClass, ormProvider);
            if (providerDiagnostic is not null)
            {
                context.ReportDiagnostic(providerDiagnostic);
                return;
            }

            IReadOnlyList<GeneratedArtifact> artifacts;
            if (ormProvider == "PalOrm")
            {
                artifacts = PalOrmPersistenceEmitter.EmitRepository(entityClass);
            }
            else if (ormProvider == "EfCore")
            {
                artifacts = EfCorePersistenceEmitter.EmitRepository(entityClass);
            }
            else if (ormProvider == "SqlSugar")
            {
                artifacts = LegacyMappingEmitter.EmitSqlSugarRepository(entityClass);
            }
            else if (ormProvider == "FreeSql")
            {
                artifacts = LegacyMappingEmitter.EmitFreeSqlRepository(entityClass);
            }
            else
            {
                artifacts = Array.Empty<GeneratedArtifact>();
            }

            AddArtifacts(context, artifacts);
        }

        private void GenerateOrmMappings(SourceProductionContext context, INamedTypeSymbol entityClass)
        {
            var ormProvider = GetAttributeProperty(entityClass, "OrmProvider", "EfCore");

            IReadOnlyList<GeneratedArtifact> artifacts;
            if (ormProvider == "EfCore")
            {
                artifacts = EfCorePersistenceEmitter.EmitMapping(entityClass);
            }
            else if (ormProvider == "SqlSugar")
            {
                artifacts = LegacyMappingEmitter.EmitSugarMapping(entityClass);
            }
            else if (ormProvider == "FreeSql")
            {
                artifacts = LegacyMappingEmitter.EmitFreeSqlMapping(entityClass);
            }
            else if (ormProvider == "PalOrm")
            {
                artifacts = PalOrmPersistenceEmitter.EmitMapping(entityClass);
            }
            else
            {
                artifacts = Array.Empty<GeneratedArtifact>();
            }

            AddArtifacts(context, artifacts);
        }

        private static void AddArtifacts(SourceProductionContext context, IReadOnlyList<GeneratedArtifact> artifacts)
        {
            foreach (var artifact in artifacts)
            {
                context.AddSource(artifact.HintName, SourceText.From(artifact.Source, Encoding.UTF8));
            }
        }

        private void GenerateRepositoryBase(SourceProductionContext context, INamedTypeSymbol entityClass)
        {
            var entityName = entityClass.Name;
            var idType = GetEntityIdType(entityClass);
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();

            var sourceCode = new StringBuilder();
            sourceCode.AppendLine("#nullable enable");
            sourceCode.AppendLine("// <auto-generated />");
            sourceCode.AppendLine("using System;");
            sourceCode.AppendLine("using System.Collections.Generic;");
            sourceCode.AppendLine("using System.Linq;");
            sourceCode.AppendLine("using System.Linq.Expressions;");
            sourceCode.AppendLine("using System.Threading;");
            sourceCode.AppendLine("using System.Threading.Tasks;");
            sourceCode.AppendLine("using CrestCreates.Domain.Repositories;");
            sourceCode.AppendLine($"using {namespaceName};");
            sourceCode.AppendLine();

            var targetNamespace = namespaceName.Contains(".Domain.Entities")
                ? namespaceName.Replace(".Domain.Entities", ".Domain.Repositories")
                : $"{namespaceName}.Repositories";

            sourceCode.AppendLine($"namespace {targetNamespace}");
            sourceCode.AppendLine("{");
            sourceCode.AppendLine($"    /// <summary>");
            sourceCode.AppendLine($"    /// {entityName} 仓储基类");
            sourceCode.AppendLine($"    /// </summary>");
            sourceCode.AppendLine($"    public abstract partial class {entityName}RepositoryBase : CrestRepositoryBase<{entityName}, {idType}>");
            sourceCode.AppendLine("    {");
            sourceCode.AppendLine();
            sourceCode.AppendLine(GenerateRepositoryBaseQueryMethods(entityClass));
            sourceCode.AppendLine("    }");
            sourceCode.AppendLine("}");

            context.AddSource($"{entityName}RepositoryBase.g.cs", SourceText.From(sourceCode.ToString(), Encoding.UTF8));
        }

        private string GenerateRepositoryBaseQueryMethods(INamedTypeSymbol entityClass)
        {
            var properties = GetEntityProperties(entityClass);
            var methods = new StringBuilder();

            foreach (var prop in properties)
            {
                var propName = prop.Name;
                var propType = prop.Type.ToDisplayString();
                var propLower = propName.ToLowerInvariant();
                var entityName = entityClass.Name;

                methods.AppendLine($"        /// <summary>");
                methods.AppendLine($"        /// 根据 {propName} 查找单个实体");
                methods.AppendLine($"        /// </summary>");
                methods.AppendLine($"        public virtual async Task<{entityName}?> GetBy{propName}Async({propType} {propLower}, CancellationToken cancellationToken = default)");
                methods.AppendLine("        {");
                methods.AppendLine($"            return await GetAsync(e => e.{propName}!.Equals({propLower}), cancellationToken);");
                methods.AppendLine("        }");
                methods.AppendLine();

                methods.AppendLine($"        /// <summary>");
                methods.AppendLine($"        /// 根据 {propName} 查找多个实体");
                methods.AppendLine($"        /// </summary>");
                methods.AppendLine($"        public virtual async Task<List<{entityName}>> FindBy{propName}Async({propType} {propLower}, CancellationToken cancellationToken = default)");
                methods.AppendLine("        {");
                methods.AppendLine($"            return await GetListAsync(e => e.{propName}!.Equals({propLower}), cancellationToken);");
                methods.AppendLine("        }");
                methods.AppendLine();

                if (prop.Type.SpecialType == SpecialType.System_String)
                {
                    methods.AppendLine($"        /// <summary>");
                    methods.AppendLine($"        /// 根据 {propName} 查找包含指定内容的实体");
                    methods.AppendLine($"        /// </summary>");
                    methods.AppendLine($"        public virtual async Task<List<{entityName}>> FindBy{propName}ContainsAsync(string {propLower}, CancellationToken cancellationToken = default)");
                    methods.AppendLine("        {");
                    methods.AppendLine($"            return await GetListAsync(e => e.{propName} != null && e.{propName}.Contains({propLower}), cancellationToken);");
                    methods.AppendLine("        }");
                    methods.AppendLine();
                }
            }

            return methods.ToString();
        }

        private string GenerateRepositoryQueryMethods(INamedTypeSymbol entityClass)
        {
            var properties = GetEntityProperties(entityClass);
            var methods = new StringBuilder();

            foreach (var prop in properties)
            {
                if (prop.Type.SpecialType == SpecialType.System_String)
                {
                    methods.AppendLine("        /// <summary>");
                    methods.AppendLine("        /// 根据 " + prop.Name + " 查找实体");
                    methods.AppendLine("        /// </summary>");
                    methods.AppendLine("        Task<List<" + entityClass.Name + ">> FindBy" + prop.Name + "Async(string " + prop.Name.ToLowerInvariant() + ", CancellationToken cancellationToken = default);");
                }
                else if (prop.Type.SpecialType != SpecialType.None)
                {
                    methods.AppendLine("        /// <summary>");
                    methods.AppendLine("        /// 根据 " + prop.Name + " 查找实体");
                    methods.AppendLine("        /// </summary>");
                    methods.AppendLine("        Task<List<" + entityClass.Name + ">> FindBy" + prop.Name + "Async(" + prop.Type.ToDisplayString() + " " + prop.Name.ToLowerInvariant() + ", CancellationToken cancellationToken = default);");
                }
            }

            return methods.ToString();
        }

        private string GenerateSoftDeleteMethods(string entityName, string idType)
        {
            return "        /// <summary>\n" +
                   "        /// 软删除实体\n" +
                   "        /// </summary>\n" +
                   "        Task SoftDeleteAsync(" + idType + " id, CancellationToken cancellationToken = default);\n" +
                   "\n" +
                   "        /// <summary>\n" +
                   "        /// 恢复软删除的实体\n" +
                   "        /// </summary>\n" +
                   "        Task RestoreAsync(" + idType + " id, CancellationToken cancellationToken = default);\n" +
                   "\n" +
                   "        /// <summary>\n" +
                   "        /// 获取未删除的实体列表\n" +
                   "        /// </summary>\n" +
                   "        Task<List<" + entityName + ">> GetNotDeletedAsync(CancellationToken cancellationToken = default);";
        }

        private void GenerateEntityDto(
            SourceProductionContext context,
            INamedTypeSymbol entityClass,
            ImmutableSortedSet<string> ownedCrudArtifacts)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();
            var properties = GetAllEntityProperties(entityClass);
            var dtosNamespace = GetTargetNamespace(namespaceName, GeneratedCodeType.Dto);
            var idType = GetEntityIdType(entityClass);

            // §6.1: the CRUD precompile manifest already owns this exact contract type, so this generator
            // must not emit a second file for it. Nothing else about the entity changes.
            if (ownedCrudArtifacts.Contains($"{dtosNamespace}.{entityName}Dto"))
            {
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine("#nullable enable");
            builder.AppendLine("// <auto-generated />");
            builder.AppendLine("using System;");
            builder.AppendLine();
            builder.AppendLine($"namespace {dtosNamespace}");
            builder.AppendLine("{");
            builder.AppendLine("    /// <summary>");
            builder.AppendLine($"    /// {entityName} DTO");
            builder.AppendLine("    /// </summary>");
            builder.AppendLine($"    public partial class {entityName}Dto");
            builder.AppendLine("    {");

            builder.AppendLine($"        public {idType} Id {{ get; set; }}");
            builder.AppendLine();

            foreach (var prop in properties.Where(p => p.Name != "Id"
                && !IsNavigationProperty(p)))
            {
                var typeName = prop.Type.ToDisplayString();
                var isNullable = prop.NullableAnnotation == NullableAnnotation.Annotated;
                if (isNullable && !typeName.EndsWith("?"))
                {
                    typeName += "?";
                }
                var initializer = GetPropertyInitializer(prop.Type, typeName, isNullable);
                builder.AppendLine($"        public {typeName} {prop.Name} {{ get; set; }}{initializer}");
            }

            builder.AppendLine("    }");
            builder.AppendLine("}");

            context.AddSource($"{entityName}Dto.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
        }

        private void GenerateCreateEntityDto(
            SourceProductionContext context,
            INamedTypeSymbol entityClass,
            ImmutableSortedSet<string> ownedCrudArtifacts)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();
            var properties = GetInputEntityProperties(entityClass, includeConcurrencyStamp: true);
            var dtosNamespace = GetTargetNamespace(namespaceName, GeneratedCodeType.CreateDto);

            if (ownedCrudArtifacts.Contains($"{dtosNamespace}.Create{entityName}Dto"))
            {
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine("#nullable enable");
            builder.AppendLine("// <auto-generated />");
            builder.AppendLine("using System;");
            builder.AppendLine("using System.ComponentModel.DataAnnotations;");
            builder.AppendLine();
            builder.AppendLine($"namespace {dtosNamespace}");
            builder.AppendLine("{");
            builder.AppendLine("    /// <summary>");
            builder.AppendLine($"    /// 创建 {entityName} DTO");
            builder.AppendLine("    /// </summary>");
            builder.AppendLine($"    public partial class Create{entityName}Dto");
            builder.AppendLine("    {");

            foreach (var prop in properties)
            {
                var typeName = prop.Type.ToDisplayString();
                var isNullable = prop.NullableAnnotation == NullableAnnotation.Annotated;
                if (isNullable && !typeName.EndsWith("?"))
                {
                    typeName += "?";
                }
                var initializer = GetPropertyInitializer(prop.Type, typeName, isNullable);
                builder.AppendLine($"        public {typeName} {prop.Name} {{ get; set; }}{initializer}");
            }

            builder.AppendLine("    }");
            builder.AppendLine("}");

            context.AddSource($"Create{entityName}Dto.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
        }

        private void GenerateUpdateEntityDto(
            SourceProductionContext context,
            INamedTypeSymbol entityClass,
            ImmutableSortedSet<string> ownedCrudArtifacts)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();
            var properties = GetInputEntityProperties(entityClass, includeConcurrencyStamp: false);
            var dtosNamespace = GetTargetNamespace(namespaceName, GeneratedCodeType.UpdateDto);
            var idType = GetEntityIdType(entityClass);

            if (ownedCrudArtifacts.Contains($"{dtosNamespace}.Update{entityName}Dto"))
            {
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine("#nullable enable");
            builder.AppendLine("// <auto-generated />");
            builder.AppendLine("using System;");
            builder.AppendLine("using System.ComponentModel.DataAnnotations;");
            builder.AppendLine();
            builder.AppendLine($"namespace {dtosNamespace}");
            builder.AppendLine("{");
            builder.AppendLine("    /// <summary>");
            builder.AppendLine($"    /// 更新 {entityName} DTO");
            builder.AppendLine("    /// </summary>");
            builder.AppendLine($"    public partial class Update{entityName}Dto");
            builder.AppendLine("    {");

            builder.AppendLine($"        public {idType} Id {{ get; set; }}");
            builder.AppendLine();

            foreach (var prop in properties)
            {
                var typeName = prop.Type.ToDisplayString();
                var isNullable = prop.NullableAnnotation == NullableAnnotation.Annotated;
                if (isNullable && !typeName.EndsWith("?"))
                {
                    typeName += "?";
                }
                var initializer = GetPropertyInitializer(prop.Type, typeName, isNullable);
                builder.AppendLine($"        public {typeName} {prop.Name} {{ get; set; }}{initializer}");
            }

            builder.AppendLine("    }");
            builder.AppendLine("}");

            context.AddSource($"Update{entityName}Dto.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
        }

        private void GenerateObjectMappingDeclarations(
            SourceProductionContext context,
            INamedTypeSymbol entityClass,
            ImmutableSortedSet<string> ownedCrudArtifacts)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();
            var entityFullName = entityClass.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var dtosNamespace = GetTargetNamespace(namespaceName, GeneratedCodeType.Dto);

            // The mapping seed class this generator declares lives in "{entity namespace}.Mappings".
            if (ownedCrudArtifacts.Contains($"{namespaceName}.Mappings.{entityName}ObjectMappings"))
            {
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine("#nullable enable");
            builder.AppendLine("// <auto-generated />");
            builder.AppendLine("using CrestCreates.Domain.Shared.ObjectMapping;");
            builder.AppendLine($"using {dtosNamespace};");
            builder.AppendLine();
            builder.AppendLine($"namespace {namespaceName}.Mappings");
            builder.AppendLine("{");
            builder.AppendLine($"    [GenerateObjectMapping(typeof({entityFullName}), typeof({entityName}Dto))]");
            builder.AppendLine($"    [GenerateObjectMapping(typeof(Create{entityName}Dto), typeof({entityFullName}), Direction = MapDirection.Create)]");
            builder.AppendLine($"    [GenerateObjectMapping(typeof(Update{entityName}Dto), typeof({entityFullName}), Direction = MapDirection.Apply)]");
            builder.AppendLine($"    public static partial class {entityName}ObjectMappings");
            builder.AppendLine("    {");
            builder.AppendLine("    }");
            builder.AppendLine("}");

            context.AddSource($"{entityName}ObjectMappings.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
        }

        private void GenerateEntityExtensions(SourceProductionContext context, INamedTypeSymbol entityClass)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();

            var sourceCode = "#nullable enable\n";
            sourceCode += "// <auto-generated /\n";
            sourceCode += "using System;\n";
            sourceCode += "using " + namespaceName + ";\n";
            sourceCode += "\n";
            sourceCode += "namespace " + namespaceName + ".Extensions\n";
            sourceCode += "{\n";
            sourceCode += "    /// <summary>\n";
            sourceCode += "    /// " + entityName + " 实体的扩展方法\n";
            sourceCode += "    /// </summary>\n";
            sourceCode += "    public static class " + entityName + "Extensions\n";
            sourceCode += "    {\n";
            sourceCode += IsAudited(entityClass) ? GenerateAuditExtensions(entityName) : string.Empty;
            sourceCode += "    }\n";
            sourceCode += "}";

            context.AddSource(entityName + "Extensions.g.cs", SourceText.From(sourceCode, Encoding.UTF8));
        }

        private string GenerateAuditExtensions(string entityName)
        {
            return "        /// <summary>\n" +
                   "        /// 设置创建审计信息\n" +
                   "        /// </summary>\n" +
                   "        public static void SetCreationAudit(this " + entityName + " entity, Guid? userId = null)\n" +
                   "        {\n" +
                   "            entity.CreationTime = DateTime.UtcNow;\n" +
                   "            entity.CreatorId = userId;\n" +
                   "        }\n" +
                   "\n" +
                   "        /// <summary>\n" +
                   "        /// 设置修改审计信息\n" +
                   "        /// </summary>\n" +
                   "        public static void SetModificationAudit(this " + entityName + " entity, Guid? userId = null)\n" +
                   "        {\n" +
                   "            entity.LastModificationTime = DateTime.UtcNow;\n" +
                   "            entity.LastModifierId = userId;\n" +
                   "        }";
        }

        private void GenerateValidationRules(SourceProductionContext context, INamedTypeSymbol entityClass)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();
            var properties = GetEntityProperties(entityClass);

            var sourceCode = "#nullable enable\n";
            sourceCode += "// <auto-generated /\n";
            sourceCode += "using FluentValidation;\n";
            sourceCode += "using " + namespaceName + ";\n";
            sourceCode += "\n";
            sourceCode += "namespace " + namespaceName + ".Validations\n";
            sourceCode += "{\n";
            sourceCode += "    /// <summary>\n";
            sourceCode += "    /// " + entityName + " 实体的验证规则\n";
            sourceCode += "    /// </summary>\n";
            sourceCode += "    public class " + entityName + "Validator : AbstractValidator<" + entityName + ">\n";
            sourceCode += "    {\n";
            sourceCode += "        public " + entityName + "Validator()\n";
            sourceCode += "        {\n";
            
            foreach (var prop in properties)
            {
                if (prop.Type.SpecialType == SpecialType.System_String)
                {
                    sourceCode += "            RuleFor(x => x." + prop.Name + ")\n";
                    sourceCode += "                .NotEmpty().WithMessage(\"" + prop.Name + " 不能为空\");\n";
                }
            }
            
            sourceCode += "        }\n";
            sourceCode += "    }\n";
            sourceCode += "}";

            context.AddSource(entityName + "Validator.g.cs", SourceText.From(sourceCode, Encoding.UTF8));
        }

        private (string GroupName, List<string> Permissions) GenerateEntityPermissions(
            SourceProductionContext context,
            INamedTypeSymbol entityClass,
            bool hasPermissionName)
        {
            var entityName = entityClass.Name;
            var namespaceName = entityClass.ContainingNamespace.ToDisplayString();
            
            var baseNamespace = namespaceName.Contains(".Domain.Entities") 
                ? namespaceName.Replace(".Domain.Entities", "") 
                : namespaceName;
            
            var targetNamespace = $"{baseNamespace}.Domain.Permissions";

            var moduleName = string.IsNullOrWhiteSpace(baseNamespace)
                ? entityClass.ContainingAssembly.Name
                : baseNamespace;

            var permissions = GetEntityPermissionSpecs(entityClass);

            var sourceCode = new StringBuilder();
            sourceCode.AppendLine("#nullable enable");
            sourceCode.AppendLine("// <auto-generated />");
            sourceCode.AppendLine("using System.Collections.Generic;");
            sourceCode.AppendLine("using CrestCreates.Domain.Shared.Permissions;");
            sourceCode.AppendLine();
            sourceCode.AppendLine($"namespace {targetNamespace}");
            sourceCode.AppendLine("{");
            sourceCode.AppendLine($"    /// <summary>");
            sourceCode.AppendLine($"    /// {entityName} 实体的权限定义");
            sourceCode.AppendLine($"    /// </summary>");
            sourceCode.AppendLine($"    public sealed partial class {entityName}Permissions : IEntityPermissions");
            sourceCode.AppendLine("    {");

            foreach (var permission in permissions)
            {
                var actionName = ToPermissionConstantName(permission.Raw);
                sourceCode.AppendLine($"        private const string {actionName}Value = \"{EscapeStringLiteral(permission.Value)}\";");
                if (hasPermissionName) sourceCode.AppendLine($"        public static global::CrestCreates.Core.Abstractions.Identity.PermissionName {actionName} {{ get; }} = new({actionName}Value);");
            }

            sourceCode.AppendLine();
            sourceCode.AppendLine($"        public string ModuleName => \"{EscapeStringLiteral(moduleName)}\";");
            sourceCode.AppendLine();
            sourceCode.AppendLine($"        public string EntityName => \"{EscapeStringLiteral(entityName)}\";");
            sourceCode.AppendLine();
            sourceCode.AppendLine($"        public string EntityFullName => \"{EscapeStringLiteral(entityClass.ToDisplayString())}\";");
            sourceCode.AppendLine();
            sourceCode.AppendLine("        public IEnumerable<string> GetAllPermissions()");
            sourceCode.AppendLine("        {");

            foreach (var permission in permissions)
            {
                var actionName = ToPermissionConstantName(permission.Raw);
                sourceCode.AppendLine($"            yield return {actionName}Value;");
            }

            sourceCode.AppendLine("        }");
            sourceCode.AppendLine();
            sourceCode.AppendLine($"        public static {entityName}Permissions Instance {{ get; }} = new {entityName}Permissions();");
            sourceCode.AppendLine("    }");
            sourceCode.AppendLine("}");

            context.AddSource($"{entityName}Permissions.g.cs", SourceText.From(sourceCode.ToString(), Encoding.UTF8));

            return (entityName, permissions
                .Select(permission => permission.Value)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList());
        }

        private List<(string Raw, string Value)> GetEntityPermissionSpecs(INamedTypeSymbol entityClass)
        {
            var entityName = entityClass.Name;
            var defaultPermissions = new List<string> { "Create", "Update", "Delete", "Search", "Get", "Export" };

            var customPermissions = GetAttributeProperty<string[]?>(entityClass, "CustomPermissions", default);
            var rawPermissions = customPermissions != null && customPermissions.Length > 0
                ? customPermissions.ToList()
                : defaultPermissions;

            return rawPermissions
                .Select(raw => (Raw: raw, Value: raw.Contains(".") ? raw : $"{entityName}.{raw}"))
                .ToList();
        }

        private static void GenerateEntityPermissionDefinitionProvider(
            SourceProductionContext context,
            string assemblyName,
            IReadOnlyList<(string GroupName, List<string> Permissions)> groups)
        {
            var providerNamespace = SanitizeNamespace(assemblyName) + ".GeneratedPermissions";
            var sourceCode = new StringBuilder();
            sourceCode.AppendLine("// <auto-generated />");
            sourceCode.AppendLine("#nullable enable");
            sourceCode.AppendLine();
            sourceCode.AppendLine($"namespace {providerNamespace}");
            sourceCode.AppendLine("{");
            sourceCode.AppendLine("    /// <summary>");
            sourceCode.AppendLine("    /// Aggregated permission catalog contribution generated from the [Entity] declarations of");
            sourceCode.AppendLine("    /// this assembly. Activated explicitly by the host module; no runtime scanning involved.");
            sourceCode.AppendLine("    /// </summary>");
            sourceCode.AppendLine("    public sealed class EntityPermissionDefinitionProvider");
            sourceCode.AppendLine("        : global::CrestCreates.Authorization.Abstractions.IPermissionDefinitionProvider");
            sourceCode.AppendLine("    {");
            sourceCode.AppendLine("        public void Define(global::CrestCreates.Authorization.Abstractions.IPermissionDefinitionContext context)");
            sourceCode.AppendLine("        {");

            for (var groupIndex = 0; groupIndex < groups.Count; groupIndex++)
            {
                var group = groups[groupIndex];
                var groupVariable = "group_" + groupIndex;
                var escapedGroup = EscapeStringLiteral(group.GroupName);
                sourceCode.AppendLine($"            var {groupVariable} = context.GetGroupOrNull(\"{escapedGroup}\") ?? context.AddGroup(\"{escapedGroup}\", \"{escapedGroup}\");");
                foreach (var permission in group.Permissions)
                {
                    var escapedPermission = EscapeStringLiteral(permission);
                    sourceCode.AppendLine($"            {groupVariable}.AddPermission(\"{escapedPermission}\", \"{escapedPermission}\");");
                }
            }

            sourceCode.AppendLine("        }");
            sourceCode.AppendLine("    }");
            sourceCode.AppendLine("}");
            context.AddSource("EntityPermissionDefinitionProvider.g.cs", SourceText.From(sourceCode.ToString(), Encoding.UTF8));
        }

        private static string SanitizeNamespace(string value)
        {
            var segments = value.Split('.');
            for (var index = 0; index < segments.Length; index++)
            {
                var builder = new StringBuilder(segments[index].Length + 1);
                foreach (var character in segments[index])
                {
                    builder.Append(char.IsLetterOrDigit(character) || character == '_' ? character : '_');
                }

                if (builder.Length == 0 || !SyntaxFacts.IsIdentifierStartCharacter(builder[0]))
                {
                    builder.Insert(0, '_');
                }

                segments[index] = builder.ToString();
            }

            return string.Join(".", segments);
        }

        private static string ToPermissionConstantName(string permission)
        {
            var actionName = permission.Contains(".")
                ? permission.Split('.').Last()
                : permission;

            var builder = new StringBuilder(actionName.Length + 1);
            foreach (var character in actionName)
            {
                builder.Append(char.IsLetterOrDigit(character) || character == '_' ? character : '_');
            }

            if (builder.Length == 0 || !SyntaxFacts.IsIdentifierStartCharacter(builder[0]))
            {
                builder.Insert(0, '_');
            }

            var identifier = builder.ToString();
            return SyntaxFacts.GetKeywordKind(identifier) == SyntaxKind.None
                ? identifier
                : $"@{identifier}";
        }

        private static bool IsNavigationProperty(IPropertySymbol property)
        {
            var type = property.Type;

            // Unwrap Nullable<T> for reference navigation like Category?
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType)
                type = nullableType.TypeArguments[0];

            if (type is not INamedTypeSymbol namedType)
                return false;

            // Collection navigation: ICollection<T>, List<T>, IEnumerable<T>, HashSet<T>
            // where T is an entity class. Check this FIRST because generic collection types
            // themselves are System.* types but contain entity elements.
            if (namedType.TypeArguments.Length > 0)
            {
                var elementType = namedType.TypeArguments[0];
                if (elementType.TypeKind == TypeKind.Class && elementType.SpecialType == SpecialType.None)
                    return true;
            }

            // Only check class types for direct reference navigation (Category?, Book?)
            if (namedType.TypeKind != TypeKind.Class)
                return false;

            var typeName = namedType.ToDisplayString();

            // System.* types are not navigation properties (String, DateTime, Guid, etc.)
            if (typeName.StartsWith("System.", StringComparison.Ordinal))
                return false;

            // Direct reference navigation: Category, Book, etc.
            if (namedType.SpecialType == SpecialType.None)
                return true;

            return false;
        }

        private static string EscapeStringLiteral(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// <summary>
        /// Returns an initializer suffix for DTO properties to avoid CS8618.
        /// </summary>
        private static string GetPropertyInitializer(ITypeSymbol type, string typeName, bool isNullable)
        {
            if (isNullable)
                return string.Empty;

            // Value types (primitives, enums, structs) don't need initializers
            if (type.IsValueType)
                return string.Empty;

            if (type.SpecialType == SpecialType.System_String)
                return " = string.Empty;";

            // Other reference types: use null! since they'll be set by model binding/serialization
            return " = null!;";
        }
    }
}
