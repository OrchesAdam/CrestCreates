using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests
{
    /// <summary>
    /// #197 P4a S-A2 (SG-I01): persistent entity annotations are interpreted exactly once, by
    /// <c>EntityModelReader</c>; every consumer (CRUD model builder, entity/repository generators,
    /// precompile tool) reads <c>EntityCompilationModel</c> facts. A second interpretation site would
    /// let field rules, identity and mapping facts drift apart again, so it is rejected here instead
    /// of being discovered by divergent generated output.
    /// </summary>
    public sealed class PersistenceModelAuthorityArchitectureTests
    {
        private const string ScanRoot = "src/Tooling";

        private const string ReaderPath =
            "src/Tooling/CrestCreates.CrudGeneration/EntityModelReader.cs";

        private const string ModelPath =
            "src/Tooling/CrestCreates.CrudGeneration/EntityCompilationModel.cs";

        /// <summary>
        /// PalORM attribute interpretation primitives: the metadata namespace literal and the
        /// attribute-name lookups. Provider selection (<c>"PalOrm"</c>) is configuration, not
        /// annotation interpretation, and is deliberately not banned.
        /// </summary>
        private static readonly string[] ForbiddenInterpretationTokens =
        [
            "\"PalORM\"",
            "FindPalOrmAttribute",
            "IsPalOrmAttribute",
            "\"TableAttribute\"",
            "\"KeyAttribute\"",
            "\"ColumnAttribute\"",
            "\"NotMappedAttribute\"",
        ];

        private static readonly string[] ExpectedObservedFiles =
        [
            ReaderPath,
            "src/Tooling/CrestCreates.CrudGeneration/PersistenceModelValidator.cs",
            "src/Tooling/CrestCreates.CrudGeneration/CrudGenerationModelBuilder.cs",
            "src/Tooling/CrestCreates.CodeGenerator/EntityGenerator/EntitySourceGenerator.cs",
            "src/Tooling/CrestCreates.CodeGenerator/RepositoryGenerator/RepositoryGeneratorDiagnostics.cs",
            "src/Tooling/CrestCreates.JsonContracts.BuildTasks.Core/Crud/CrudPrecompileEngine.cs",
        ];

        [Fact]
        public void PalOrmAnnotationInterpretation_Should_OnlyLiveInTheEntityModelReader()
        {
            var repoRoot = FindRepoRoot();
            var violations = new List<string>();

            foreach (var file in EnumerateToolingFiles(repoRoot))
            {
                var relative = ArchitecturePath.Relative(repoRoot, file);
                if (string.Equals(relative, ReaderPath, StringComparison.Ordinal))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//", StringComparison.Ordinal)
                        || trimmed.StartsWith("*", StringComparison.Ordinal)
                        || trimmed.StartsWith("/*", StringComparison.Ordinal))
                    {
                        // Prose may name the annotation; only compilable lines bind the authority.
                        continue;
                    }

                    if (ForbiddenInterpretationTokens.Any(token => line.Contains(token, StringComparison.Ordinal)))
                    {
                        violations.Add($"{relative}:{i + 1}: {line.Trim()}");
                    }
                }
            }

            violations.Should().BeEmpty(
                "persistent annotations must be interpreted only by EntityModelReader; move consumers onto "
                + "EntityCompilationModel facts instead of re-reading [Table]/[Key]/[Column]/[NotMapped] "
                + "or the PalORM namespace:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
        }

        /// <summary>
        /// Coverage control: a guard whose scan set went empty would pass vacuously.
        /// </summary>
        [Fact]
        public void Scan_Still_ObservesThePersistenceModelHosts()
        {
            var repoRoot = FindRepoRoot();
            var observed = EnumerateToolingFiles(repoRoot)
                .Select(file => ArchitecturePath.Relative(repoRoot, file))
                .ToList();

            foreach (var expected in ExpectedObservedFiles)
            {
                Assert.Contains(expected, observed);
            }

            var reader = File.ReadAllText(Path.Combine(repoRoot, ReaderPath));
            Assert.Contains("\"PalORM\"", reader, StringComparison.Ordinal);
        }

        [Fact]
        public void BothToolingHosts_Should_CompileTheOneSharedGenerationSource()
        {
            var repoRoot = FindRepoRoot();
            foreach (var project in new[]
                     {
                         "src/Tooling/CrestCreates.CodeGenerator/CrestCreates.CodeGenerator.csproj",
                         "src/Tooling/CrestCreates.JsonContracts.BuildTasks.Core/CrestCreates.JsonContracts.BuildTasks.Core.csproj",
                     })
            {
                var projectText = ArchitecturePath.Normalize(File.ReadAllText(Path.Combine(repoRoot, project)));
                projectText.Should().Contain(
                    "../CrestCreates.CrudGeneration/*.cs",
                    "the analyzer and the precompile tool must compile the same generation sources, "
                    + "otherwise a second implementation can reappear");
            }
        }

        [Fact]
        public void CompilationModel_Should_StayRoslynFree()
        {
            var repoRoot = FindRepoRoot();
            var model = File.ReadAllText(Path.Combine(repoRoot, ModelPath));

            model.Should().NotContain(
                "Microsoft.CodeAnalysis",
                "the model is pure data that both hosts and future hash/manifest consumers carry across "
                + "processes; Roslyn symbols must stay in the reader");
        }

        private static IEnumerable<string> EnumerateToolingFiles(string repoRoot)
        {
            var root = Path.Combine(repoRoot, ScanRoot.Replace('/', Path.DirectorySeparatorChar));
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(file => !ArchitecturePath.Relative(repoRoot, file).Split('/')
                    .Any(segment => segment is "obj" or "bin"));
        }

        private static string FindRepoRoot()
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current is not null)
            {
                if (File.Exists(Path.Combine(current.FullName, "Directory.Build.props")))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }

            throw new InvalidOperationException("Repository root not found.");
        }
    }
}
