using System.CommandLine;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Burl.Benchmarks.Generation;
using Burl.Benchmarks.Micro;
using Burl.Benchmarks.Results;
using Burl.Benchmarks.Targets;

namespace Burl.Benchmarks;

public static class Program
{
    public static int Main(string[] args) => CreateCommandLine().Parse(args).Invoke();

    internal static RootCommand CreateCommandLine()
    {
        var root = new RootCommand("Burl benchmarks (plan 4.10)");
        root.Subcommands.Add(MakeLargeRepository());
        root.Subcommands.Add(Targets());
        root.Subcommands.Add(Micro());
        root.Subcommands.Add(Compare());
        return root;
    }

    private static Command MakeLargeRepository()
    {
        var directory = new Argument<string>("directory") { Description = "Empty or missing directory for the repository" };
        var defaults = new LargeRepositoryOptions();
        var files = new Option<int>("--files") { DefaultValueFactory = _ => defaults.Files };
        var directories = new Option<int>("--directories") { DefaultValueFactory = _ => defaults.Directories };
        var commits = new Option<int>("--commits") { DefaultValueFactory = _ => defaults.Commits };
        var branches = new Option<int>("--branches") { DefaultValueFactory = _ => defaults.Branches };
        var command = new Command("make-large-repo", "Build the synthetic large repository with git fast-import")
        {
            directory, files, directories, commits, branches,
        };
        command.SetAction(result =>
        {
            var options = defaults with
            {
                Files = result.GetValue(files),
                Directories = result.GetValue(directories),
                Commits = result.GetValue(commits),
                Branches = result.GetValue(branches),
            };
            LargeRepositoryGenerator.Generate(Path.GetFullPath(result.GetValue(directory)!), options, Console.Out);
            return 0;
        });
        return command;
    }

    private static Command Targets()
    {
        var repository = new Option<string>("--repository") { Required = true, Description = "Repository to measure" };
        var output = new Option<string>("--output") { Required = true, Description = "JSON result file" };
        var command = new Command("targets", "End-to-end timings; exit code 1 when a target from the plan is missed")
        {
            repository, output,
        };
        command.SetAction(async (result, cancellationToken) =>
        {
            await using var runner = new TargetRunner(Path.GetFullPath(result.GetValue(repository)!));
            var results = await runner.RunAsync(Console.Out, cancellationToken);
            results.Write(result.GetValue(output)!);
            return results.Measurements.Any(m => m.MissesTarget) ? 1 : 0;
        });
        return command;
    }

    private static Command Micro()
    {
        var output = new Option<string>("--output") { Required = true, Description = "JSON result file" };
        var quick = new Option<bool>("--quick") { Description = "Few iterations, to check that the benchmarks run (not for comparison)" };
        var command = new Command("micro", "BenchmarkDotNet benchmarks of parsers and the graph layout") { output, quick };
        command.SetAction(result =>
        {
            // In-process: no generated project to build, so it runs from any directory and in CI without the SDK layout.
            var job = (result.GetValue(quick) ? Job.Dry.WithId("quick") : Job.Default.WithId("micro"))
                .WithToolchain(InProcessEmitToolchain.Instance);
            var summaries = BenchmarkRunner.Run([typeof(ParserBenchmarks), typeof(GraphBenchmarks)], DefaultConfig.Instance.AddJob(job));
            var measurements = summaries
                .SelectMany(s => s.Reports)
                .Where(r => r.ResultStatistics is not null)
                .Select(r => new Measurement("micro/" + r.BenchmarkCase.Descriptor.WorkloadMethod.Name, r.ResultStatistics!.Median / 1_000_000))
                .ToList();
            new ResultFile(measurements).Write(result.GetValue(output)!);
            return measurements.Count == summaries.Sum(s => s.BenchmarksCases.Length) ? 0 : 1;
        });
        return command;
    }

    private static Command Compare()
    {
        var baseline = new Option<string>("--baseline") { Required = true, Description = "Result file of the previous run" };
        var current = new Option<string>("--current") { Required = true, Description = "Result file of this run" };
        var threshold = new Option<double>("--threshold") { DefaultValueFactory = _ => 0.2, Description = "Allowed slowdown (0.2 = 20 %)" };
        var floor = new Option<double>("--floor") { DefaultValueFactory = _ => 1.0, Description = "Smallest slowdown in ms that counts" };
        var command = new Command("compare", "Fail when a measurement is slower than in the previous run")
        {
            baseline, current, threshold, floor,
        };
        command.SetAction(result =>
        {
            var changes = Comparison.Compare(
                ResultFile.Read(result.GetValue(baseline)!),
                ResultFile.Read(result.GetValue(current)!),
                result.GetValue(threshold),
                result.GetValue(floor));
            foreach (var change in changes)
            {
                Console.WriteLine($"{change.Name,-36} {change.Baseline,10:0.000} → {change.Current,10:0.000} ms  ({change.Ratio:0.00}×){(change.IsRegression ? "  REGRESSION" : string.Empty)}");
            }

            return changes.Any(c => c.IsRegression) ? 1 : 0;
        });
        return command;
    }
}
