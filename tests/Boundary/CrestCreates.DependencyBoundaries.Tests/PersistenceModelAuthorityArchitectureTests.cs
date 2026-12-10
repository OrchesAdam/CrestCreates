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
    /// <c>EntityModelReader</c>; every consumer reads <c>EntityCompilationModel</c> facts. A second
    /// interpretation site would let field rules, identity and mapping facts drift apart again.
    ///
    /// Scope: this is a source-token guard for the known interpretation patterns (namespace literal,
    /// qualified metadata names, attribute-name lookups). It is deliberately not a semantic proof —
    /// a determined second interpreter built without any of these tokens would still evade it; that
    /// gap is accepted until a SyntaxTree-based guard is warranted.
    /// </summary>
    public sealed class PersistenceModelAuthorityArchitectureTests
    {
        [Fact]
        public void PalOrmAnnotationInterpretation_Should_OnlyLiveInTheEntityModelReader()
        {
            var repoRoot = FindRepoRoot();
            var violations = new List<InterpretationViolation>();

            foreach (var file in EnumerateToolingFiles(repoRoot))
            {
                var relative = ArchitecturePath.Relative(repoRoot, file);
                violations.AddRange(
                    PersistenceModelAuthorityScanner.FindViolations(relative, File.ReadAllText(file)));
            }

            violations.Should().BeEmpty(
                "persistent annotations must be interpreted only by EntityModelReader; move consumers onto "
                + "EntityCompilationModel facts instead of re-reading [Table]/[Key]/[Column]/[NotMapped] "
                + "or the PalORM namespace:" + Environment.NewLine
                + string.Join(Environment.NewLine, violations.Select(violation => violation.ToString())));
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

            foreach (var expected in PersistenceModelAuthorityScanner.ExpectedObservedFiles)
            {
                Assert.Contains(expected, observed);
            }

            var reader = File.ReadAllText(
                Path.Combine(repoRoot, PersistenceModelAuthorityScanner.ReaderPath));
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
            var model = File.ReadAllText(
                Path.Combine(repoRoot, PersistenceModelAuthorityScanner.ModelPath));

            model.Should().NotContain(
                "Microsoft.CodeAnalysis",
                "the model is pure data that both hosts and future hash/manifest consumers carry across "
                + "processes; Roslyn symbols must stay in the reader");
        }

        // A2-03 negative/positive controls: the scanner itself must reject real violations, tolerate
        // comments and legitimate provider strings, and honor the reader exemption.

        [Fact]
        public void Qualified_metadata_name_lookup_is_rejected()
        {
            const string source = """
                var table = compilation.GetTypeByMetadataName("PalORM.TableAttribute");
                """;

            var violation = PersistenceModelAuthorityScanner
                .FindViolations("src/Tooling/SecondReader.cs", source)
                .Should().ContainSingle().Which;

            violation.Token.Should().Be("PalORM.TableAttribute");
            violation.LineNumber.Should().Be(1);
        }

        [Fact]
        public void Qualified_display_name_comparison_is_rejected()
        {
            const string source = """
                if (attribute.AttributeClass?.ToDisplayString() == "PalORM.KeyAttribute") return true;
                """;

            PersistenceModelAuthorityScanner
                .FindViolations("src/Tooling/SecondReader.cs", source)
                .Should().ContainSingle()
                .Which.Token.Should().Be("PalORM.KeyAttribute");
        }

        [Fact]
        public void Direct_qualified_symbol_reference_is_rejected()
        {
            const string source = """
                var key = typeof(PalORM.NotMappedAttribute);
                """;

            PersistenceModelAuthorityScanner
                .FindViolations("src/Tooling/SecondReader.cs", source)
                .Should().ContainSingle()
                .Which.Token.Should().Be("PalORM.NotMappedAttribute");
        }

        [Fact]
        public void Comment_lines_do_not_trigger_the_scanner()
        {
            const string source = """
                // compilation.GetTypeByMetadataName("PalORM.TableAttribute") is the reader's job
                /// [PalORM.Key] lookups stay in EntityModelReader
                /*
                 * attribute.AttributeClass.Name == "TableAttribute"
                 */
                var unchanged = 1;
                """;

            PersistenceModelAuthorityScanner
                .FindViolations("src/Tooling/Consumer.cs", source)
                .Should().BeEmpty();
        }

        [Fact]
        public void Provider_selection_and_generated_code_strings_are_allowed()
        {
            const string source = """
                var provider = "PalOrm";
                builder.AppendLine("using CrestCreates.Data.PalORM.Query;");
                builder.AppendLine("using CrestCreates.Data.PalORM.Repositories;");
                """;

            PersistenceModelAuthorityScanner
                .FindViolations("src/Tooling/Emitter.cs", source)
                .Should().BeEmpty();
        }

        [Fact]
        public void The_reader_path_is_exempt()
        {
            var source = File.ReadAllText(
                Path.Combine(FindRepoRoot(), PersistenceModelAuthorityScanner.ReaderPath));

            PersistenceModelAuthorityScanner
                .FindViolations(PersistenceModelAuthorityScanner.ReaderPath, source)
                .Should().BeEmpty();
        }

        private static IEnumerable<string> EnumerateToolingFiles(string repoRoot)
        {
            var root = Path.Combine(
                repoRoot, PersistenceModelAuthorityScanner.ScanRoot.Replace('/', Path.DirectorySeparatorChar));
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

    internal sealed record InterpretationViolation(
        string RelativePath, int LineNumber, string Line, string Token)
    {
        public override string ToString() => $"{RelativePath}:{LineNumber}: {Line.Trim()}";
    }

    /// <summary>
    /// The A2-03 pure scanner: file path + source text in, violations out. Kept free of filesystem and
    /// compilation state so positive/negative fixtures can exercise it without touching the repository.
    /// </summary>
    internal static class PersistenceModelAuthorityScanner
    {
        internal const string ScanRoot = "src/Tooling";

        internal const string ReaderPath =
            "src/Tooling/CrestCreates.CrudGeneration/EntityModelReader.cs";

        internal const string ModelPath =
            "src/Tooling/CrestCreates.CrudGeneration/EntityCompilationModel.cs";

        /// <summary>
        /// Known interpretation patterns. The namespace literal and the qualified metadata names carry a
        /// case-sensitive <c>PalORM</c>; provider selection (<c>"PalOrm"</c>) and generated-code strings
        /// such as <c>using CrestCreates.Data.PalORM.Query;</c> are configuration, not interpretation,
        /// and are deliberately not banned.
        /// </summary>
        internal static readonly string[] ForbiddenInterpretationTokens =
        [
            "\"PalORM\"",
            "PalORM.TableAttribute",
            "PalORM.KeyAttribute",
            "PalORM.ColumnAttribute",
            "PalORM.NotMappedAttribute",
            "FindPalOrmAttribute",
            "IsPalOrmAttribute",
            "\"TableAttribute\"",
            "\"KeyAttribute\"",
            "\"ColumnAttribute\"",
            "\"NotMappedAttribute\"",
        ];

        internal static readonly string[] ExpectedObservedFiles =
        [
            ReaderPath,
            "src/Tooling/CrestCreates.CrudGeneration/PersistenceModelValidator.cs",
            "src/Tooling/CrestCreates.CrudGeneration/CrudGenerationModelBuilder.cs",
            "src/Tooling/CrestCreates.CodeGenerator/EntityGenerator/EntitySourceGenerator.cs",
            "src/Tooling/CrestCreates.CodeGenerator/RepositoryGenerator/RepositoryGeneratorDiagnostics.cs",
            "src/Tooling/CrestCreates.JsonContracts.BuildTasks.Core/Crud/CrudPrecompileEngine.cs",
        ];

        internal static IReadOnlyList<InterpretationViolation> FindViolations(
            string relativePath,
            string sourceText)
        {
            var violations = new List<InterpretationViolation>();
            if (string.Equals(relativePath, ReaderPath, StringComparison.Ordinal))
            {
                return violations;
            }

            var lines = sourceText.Split('\n');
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

                foreach (var token in ForbiddenInterpretationTokens)
                {
                    if (line.Contains(token, StringComparison.Ordinal))
                    {
                        violations.Add(new InterpretationViolation(relativePath, i + 1, line, token));
                    }
                }
            }

            return violations;
        }
    }
}
