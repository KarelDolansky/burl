namespace Burl.Benchmarks.Generation;

/// <summary>Shape of the synthetic repository; the defaults are the measured size from the plan (4.10).</summary>
/// <param name="Files">Tracked files, spread evenly over <paramref name="Directories"/>.</param>
/// <param name="Directories">Directories, in two levels.</param>
/// <param name="Commits">Commits on main and its merged topic branches together.</param>
/// <param name="MergeEvery">Every this many commits a three-commit topic branch is merged into main.</param>
/// <param name="Branches">Extra branches, each one commit ahead of a commit on main.</param>
/// <param name="Seed">Seed of the file choice, so every run builds the same history.</param>
public sealed record LargeRepositoryOptions(
    int Files = 100_000,
    int Directories = 10_000,
    int Commits = 300_000,
    int MergeEvery = 50,
    int Branches = 200,
    int Seed = 20_261_216)
{
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (Directories < 1 || Files < Directories)
        {
            throw new ArgumentException("Files must be at least Directories, and Directories at least 1.");
        }

        if (MergeEvery < 5)
        {
            throw new ArgumentException("MergeEvery must be at least 5 (a merge needs a three-commit topic branch).");
        }

        if (Commits < MergeEvery || Branches < 0 || Branches > Commits)
        {
            throw new ArgumentException("Commits must be at least MergeEvery, and Branches between 0 and Commits.");
        }
    }
}
