using System.Collections.Concurrent;
using System.Text;
using Burl.Core.Git;
using Burl.Core.Repair;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Repair;

/// <summary>
/// Damages random files of random repositories, repairs them, and compares everything with what was there before. Whatever is
/// damaged, a repair must not lose or change anything that was good.
/// </summary>
public sealed class RandomDamageTests
{
    private const int First = 0;
    private const int Count = 24;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Repair_LosesNothingThatWasGood()
    {
        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(
            Enumerable.Range(First, Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2), CancellationToken = Token },
            async (seed, _) =>
            {
                try
                {
                    await new Run(seed).ExecuteAsync();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"seed {seed}: {exception}");
                }
            });

        failures.ShouldBeEmpty();
    }

    private sealed class Run(int seed)
    {
#pragma warning disable CA5394 // The numbers only have to be the same for the same seed.
        private readonly Random _random = new(seed);

        /// <summary>The objects with files of their own before each step.</summary>
        private readonly List<HashSet<string>> _stored = [];

        public async Task ExecuteAsync()
        {
            using var repository = TestRepository.Create();
            using var repairs = new TestRepairs();
            Build(repository);
            var before = Snapshot.Of(repository);
            var branch = repository.TryGit("symbolic-ref", "--short", "HEAD").StandardOutput.Trim();
            var damaged = Damage(repository, before);
            var good = damaged.Objects.Count == 0 ? before.Objects : ReadObjects(repository, before.Objects.Keys);
            foreach (var id in damaged.Whole)
            {
                good[id] = before.Objects[id];
            }

            await RepairHeadAsync(repository, repairs, branch);
            await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
            if (_random.Next(3) == 0)
            {
                await InterruptAsync(repairs, context);
            }

            var plan = await RepairService.InspectAsync(context, Token);
            var result = await repairs.Service.RepairAsync(context, new RepairRequest(plan.Index == IndexCondition.Repairable, [.. plan.Objects.Select(found => found.Id)]), Token);

            Verify(repository, repairs, before, damaged, good, plan, result);
        }
#pragma warning restore CA5394

        private int Next(int max) => _random.Next(max);

        private void Build(TestRepository repository)
        {
            repository.Git("config", "user.name", "Alice Example");
            repository.Git("config", "user.email", "alice@example.com");
            repository.Git("config", "gc.auto", "0");
            repository.Git("config", "core.autocrlf", Next(3) switch { 0 => "true", 1 => "input", _ => "false" });
            if (Next(3) == 0)
            {
                repository.WriteFile(".gitattributes", "*.txt text\n*.bin -text\n");
            }

            Change(repository);
            repository.Git("add", "--all");
            repository.Git("commit", "--quiet", "--allow-empty", "--message", "First");
            var steps = Next(8);
            for (var i = 0; i < steps; i++)
            {
                _stored.Add(StoredObjects(repository));
                Step(repository, i);
            }

            if (Next(3) == 0)
            {
                Change(repository);
                repository.Git("add", "--all");
            }

            if (Next(3) == 0)
            {
                Change(repository);
            }
        }

        private void Step(TestRepository repository, int number)
        {
            switch (Next(10))
            {
                case 0:
                    repository.Git("switch", "--quiet", "--create", $"branch-{number}");
                    break;
                case 1:
                    repository.TryGit("switch", "--quiet", "main");
                    break;
                case 2:
                    repository.Git("switch", "--quiet", "--detach");
                    break;
                case 3:
                    repository.Git("repack", "-a", "-d", "--quiet");
                    break;
                case 4:
                    Change(repository);
                    repository.TryGit("stash", "push", "--quiet", "--include-untracked");
                    break;
                case 5:
                    Change(repository);
                    repository.Git("add", "--all");
                    repository.Git("commit", "--quiet", "--amend", "--allow-empty", "--message", $"Amended {number}\n\nBody");
                    break;
                default:
                    Change(repository);
                    repository.Git("add", "--all");
                    repository.Git("commit", "--quiet", "--allow-empty", "--message", $"Commit {number}\n\nBody of {number}\n");
                    break;
            }
        }

        private void Change(TestRepository repository)
        {
            var count = 1 + Next(6);
            for (var i = 0; i < count; i++)
            {
                var name = $"{(Next(2) == 0 ? string.Empty : $"dir{Next(3)}/")}{(Next(3) == 0 ? "deep/" : string.Empty)}file{Next(5)}{(Next(3) == 0 ? ".bin" : ".txt")}";
                if (Next(6) == 0 && File.Exists(repository.FullPath(name)))
                {
                    repository.DeleteFile(name);
                    continue;
                }

                var content = new byte[Next(4) == 0 ? 0 : Next(3000)];
                _random.NextBytes(content);
                repository.WriteFile(name, Next(3) == 0 ? content : Encoding.ASCII.GetBytes(string.Concat(content.Select(value => value % 40 == 0 ? (Next(4) == 0 ? "\r\n" : "\n") : ((char)('a' + (value % 26))).ToString()))));
            }
        }

        private (Dictionary<string, byte[]> Objects, List<string> Whole, bool Index, bool Head, List<byte[]> Files) Damage(TestRepository repository, Snapshot before)
        {
            // A power failure takes what was written last, or something of it.
            var isLast = _stored.Count > 0 && Next(2) == 0;
            var stored = isLast ? _stored[^(1 + Next(Math.Min(3, _stored.Count)))] : [];
            var share = isLast ? 100 : Next(3) switch { 0 => 5, 1 => 25, _ => 100 };
            var objects = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var whole = new List<string>();
            var files = new List<byte[]>();
            foreach (var id in before.Objects.Keys.Where(id => File.Exists(repository.ObjectFile(id)) && !stored.Contains(id) && Next(100) < share).ToList())
            {
                var damage = (ObjectDamage)Next(7);
                if (damage is ObjectDamage.Longer or ObjectDamage.Shorter)
                {
                    whole.Add(id);
                }

                TestRepository.DamageFile(repository.ObjectFile(id), damage);
                var left = damage == ObjectDamage.Deleted ? [] : File.ReadAllBytes(repository.ObjectFile(id));
                objects.Add(id, left);
                if (damage != ObjectDamage.Deleted)
                {
                    files.Add(left);
                }
            }

            var index = Path.Combine(repository.GitDirectory, "index");
            var isIndexDamaged = isLast || Next(3) == 0;
            if (isIndexDamaged)
            {
                TestRepository.DamageFile(index, (ObjectDamage)Next(4));
            }

            var isHeadDamaged = Next(4) == 0;
            if (isHeadDamaged)
            {
                TestRepository.DamageFile(Path.Combine(repository.GitDirectory, "HEAD"), Next(2) == 0 ? ObjectDamage.Empty : ObjectDamage.Zeros);
            }

            return (objects, whole, isIndexDamaged, isHeadDamaged, files);
        }

        private static HashSet<string> StoredObjects(TestRepository repository) =>
            Directory.EnumerateFiles(Path.Combine(repository.GitDirectory, "objects"), "*", SearchOption.AllDirectories)
                .Select(file => Path.GetFileName(Path.GetDirectoryName(file)) + Path.GetFileName(file))
                .ToHashSet(StringComparer.Ordinal);

        private static async Task RepairHeadAsync(TestRepository repository, TestRepairs repairs, string branch)
        {
            try
            {
                await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
            }
            catch (HeadDamagedException damaged)
            {
                damaged.Choices.Branch.ShouldBe(branch.Length == 0 || damaged.Choices.IsInTables ? null : branch);
                await repairs.Head.RepairAsync(repository.Path, damaged.Choices.Branch, damaged.Choices.Commit, Token);
            }
        }

        private async Task InterruptAsync(TestRepairs repairs, RepositoryContext context)
        {
            var interrupted = repairs.Create(Writers.CreateTrusting(runner: new InterruptedGitRunner(Runners.Create(), 1 + Next(6))));
            var plan = await RepairService.InspectAsync(context, Token);
            try
            {
                await interrupted.RepairAsync(context, new RepairRequest(plan.Index == IndexCondition.Repairable, [.. plan.Objects.Select(found => found.Id)]), Token);
            }
            catch (PowerFailureException)
            {
                // The next repair goes on.
            }
        }

        private static void Verify(
            TestRepository repository,
            TestRepairs repairs,
            Snapshot before,
            (Dictionary<string, byte[]> Objects, List<string> Whole, bool Index, bool Head, List<byte[]> Files) damaged,
            Dictionary<string, string> good,
            RepairPlan plan,
            RepairResult result)
        {
            var after = Snapshot.Of(repository, before.Objects.Keys);
            after.Files.ShouldBe(before.Files);
            after.Refs.ShouldBe(before.Refs);
            foreach (var (id, content) in good)
            {
                after.Objects.GetValueOrDefault(id).ShouldBe(content, $"the good object {id} got lost");
            }

            foreach (var (id, content) in after.Objects.Where(stored => before.Objects.ContainsKey(stored.Key)))
            {
                content.ShouldBe(before.Objects[id]);
            }

            foreach (var id in damaged.Objects.Keys.Where(id => File.Exists(repository.ObjectFile(id))))
            {
                after.Objects.ShouldContainKey(id, "a damaged file is left");
            }

            var copies = repairs.Copies();
            damaged.Files.ShouldAllBe(file => copies.Any(copy => copy.SequenceEqual(file)));

            result.Problem.ShouldBeNull();
            result.Restored.ShouldAllBe(found => after.Objects.ContainsKey(found.Id));
            result.Lost.ShouldAllBe(found => found.Source == ObjectSource.None && !after.Objects.ContainsKey(found.Id));
            foreach (var lost in result.Lost.Where(found => found.Kind == BrokenObjectKind.File && File.Exists(repository.FullPath(found.Path!))))
            {
                repository.Git("hash-object", "--no-filters", lost.Path!).ShouldNotBe(lost.Id);
                repository.Git("hash-object", lost.Path!).ShouldNotBe(lost.Id);
            }

            if (!damaged.Index)
            {
                after.Index.ShouldBe(before.Index);
            }
            else if (result.IsIndexRepaired)
            {
                repository.TryGit("diff", "--cached", "--quiet", "--no-ext-diff", "HEAD").ExitCode.ShouldBe(0);
            }

            // What was restored can lead to more.
            result.Left.Index.ShouldBeOneOf(plan.Index switch
            {
                IndexCondition.Repairable => [IndexCondition.Whole],
                IndexCondition.HeadUnreadable => [IndexCondition.HeadUnreadable, IndexCondition.Repairable],
                _ => [plan.Index],
            });
        }
    }

    private static Dictionary<string, string> ReadObjects(TestRepository repository, IEnumerable<string> ids)
    {
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var type = repository.TryGit("cat-file", "-t", id);
            if (type.ExitCode == 0 && repository.TryGit("cat-file", type.StandardOutput.Trim(), id) is { ExitCode: 0 } content)
            {
                contents.Add(id, content.StandardOutput);
            }
        }

        return contents;
    }

    /// <param name="Objects">The contents of the objects that git can read, by id.</param>
    /// <param name="Files">The files of the working tree with their times.</param>
    /// <param name="Refs">All refs and HEAD.</param>
    /// <param name="Index">The index.</param>
    private sealed record Snapshot(Dictionary<string, string> Objects, string Files, string Refs, string Index)
    {
        /// <param name="repository">The repository.</param>
        /// <param name="known">Ids that git may know without a file: it does not list the empty directory then.</param>
        public static Snapshot Of(TestRepository repository, params IEnumerable<string> known)
        {
            var ids = repository.TryGit("cat-file", "--batch-all-objects", "--batch-check=%(objectname)").StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')[0]);
            var files = Directory.EnumerateFiles(repository.Path, "*", SearchOption.AllDirectories)
                .Where(file => !file.StartsWith(repository.GitDirectory, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .Select(file => $"{file} {new FileInfo(file).LastWriteTimeUtc.Ticks} {Convert.ToHexString(File.ReadAllBytes(file))}");
            var index = Path.Combine(repository.GitDirectory, "index");
            return new Snapshot(
                ReadObjects(repository, ids.Union(known)),
                string.Join('\n', files),
                $"{File.ReadAllText(Path.Combine(repository.GitDirectory, "HEAD"))}{repository.TryGit("for-each-ref", "--format=%(refname) %(objectname)").StandardOutput}",
                File.Exists(index) ? Convert.ToHexString(File.ReadAllBytes(index)) : string.Empty);
        }
    }
}
