using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Eolent.Architecture;

namespace Branchyard.Architecture.Tests;

/// <summary>The architecture rules of Eolent modules (ADR 0004 and 0009) applied to this solution. They pass today and fail the pull request that breaks them.</summary>
public sealed class ArchitectureTests
{
    private static readonly ArchitectureOptions Options = new() { Prefix = "Branchyard", HostProjects = ["Branchyard.Reviews.Worker", "Branchyard.Reviews.Eval"], SolutionTestProjects = ["Branchyard.Architecture.Tests"] };
    private static readonly ArchitectureChecks Rules = new(Options);
    private static readonly string Root = ProjectGraph.FindRoot("Branchyard.Reviews.slnx");
    private static readonly ProjectGraph Graph = ProjectGraph.Load(Root, Options);

    private static string RulesFolder => typeof(ArchitectureTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(static a => a.Key == "EolentLayerRulesFolder").Value
        ?? throw new InvalidOperationException("The rules folder of the Eolent.Architecture package is not known.");

    // The failure lists every problem in full: Assert.Empty shortens the items of the collection it prints.
    private static void NoProblems(IEnumerable<string> problems)
    {
        var list = problems.ToList();
        Assert.True(list.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, list));
    }

    [Fact]
    public void The_graph_is_not_empty_so_no_rule_passes_vacuously()
    {
        Assert.NotEmpty(Graph.Sources);
    }

    // This application is a single deployment: global setting values can be set neither through the API (/api/v1/host-settings is not offered) nor, in this
    // kernel version, from configuration, so a global setting could never be changed from its default. Every setting of the application's own modules is tenant-scoped.
    [Fact]
    public void Every_setting_of_the_modules_can_be_set_in_a_single_deployment()
    {
        var manifests = Directory.GetFiles(Path.Combine(Root, "src"), "module.json", SearchOption.AllDirectories)
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(manifests);
        var problems = new List<string>();
        foreach (var file in manifests)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (!document.RootElement.TryGetProperty("settings", out var settings))
            {
                continue;
            }

            foreach (var setting in settings.EnumerateArray())
            {
                var scope = setting.TryGetProperty("scope", out var s) ? s.GetString() : null;
                if (scope is not "tenant")
                {
                    problems.Add($"{Path.GetRelativePath(Root, file)}: setting {setting.GetProperty("name").GetString()} has scope {scope ?? "(none)"}; use tenant");
                }
            }
        }

        NoProblems(problems);
    }

    [Fact]
    public void Projects_follow_the_naming_and_folder_layout()
    {
        NoProblems(Rules.Layout(Graph));
    }

    [Fact]
    public void Project_references_point_inward_and_between_modules_only_through_Contracts()
    {
        NoProblems(Rules.References(Graph));
    }

    [Fact]
    public void A_module_declares_in_its_manifest_every_module_it_uses()
    {
        NoProblems(Rules.DeclaredDependencies(Graph));
    }

    [Fact]
    public void Layer_projects_reference_no_package_or_framework_their_layer_bans()
    {
        NoProblems(Rules.Packages(Graph, RulesFolder));
    }

    // Examines every layer assembly that the test project can see (it references every project under src): the types must depend on no namespace their layer bans.
    [Fact]
    public void Compiled_layer_types_depend_on_no_namespace_their_layer_bans()
    {
        var failures = new List<string>();
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Branchyard.*.dll"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var (kind, _, layer) = Rules.Classify(name);
            if (kind != "layer")
            {
                continue;
            }

            failures.AddRange(TypeRules.Violations(Assembly.LoadFrom(file), LayerRules.Load(RulesFolder, layer)).Select(type => $"{name}: {type} depends on a namespace the {layer} layer bans"));
        }

        NoProblems(failures);
    }
}
