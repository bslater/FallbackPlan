using System.Diagnostics;
using System.Security.Cryptography;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// NFR-REL-008 asks that the recovery tool stay buildable from published
/// source, with the build verified reproducible. Published source is the
/// archive the tree is downloaded as (ADR-0021): a tree with no .git, unpacked
/// wherever its reader chooses. This class copies the tree twice, as such an
/// archive, to two paths of different length and depth. It builds the
/// recovery tool from each copy as CI builds it, with
/// ContinuousIntegrationBuild set, and holds every file of the two outputs to
/// the same bytes (ADR-0239).
///
/// The rebuild it holds is on the platform and the SDK the test runs under. A
/// build on another operating system is a different build, and so is one by
/// another compiler. A rebuild that is to match a release uses the SDK the
/// release names, which global.json, a floor rather than a pin, does not.
///
/// Establishes NFR-REL-008 (the build from published source; a release to
/// download it from is the release pipeline's) and NFR-SUP-003 (the
/// identical rebuild; signing is the release pipeline's).
/// </summary>
[TestClass]
public sealed class ReproducibleBuildTests
{
    /// <summary>
    /// What a build of src reads from the root of the tree. A file added at
    /// the root that a build reads belongs here, or the copies build without
    /// it.
    /// </summary>
    private static readonly string[] RootFiles =
        ["Directory.Build.props", "Directory.Packages.props", "global.json", "nuget.config", ".editorconfig"];

    private static readonly TimeSpan BuildLimit = TimeSpan.FromMinutes(15);

    [TestMethod]
    public void TheRecoveryTool_BuiltFromTheSourceAtTwoPaths_IsTheSameBytes()
    {
        var work = Path.Combine(Path.GetTempPath(), "fbp-rebuild-" + Guid.NewGuid().ToString("n")[..8]);
        try
        {
            var root = DependencyRuleTests.RepositoryRoot();
            var first = CopySource(root, Path.Combine(work, "a"));
            var second = CopySource(root, Path.Combine(work, "second", "unpacked"));

            var firstOutput = Build(first, Path.Combine(work, "out-a"));
            var secondOutput = Build(second, Path.Combine(work, "out-b"));

            var firstFiles = Digests(firstOutput);
            var secondFiles = Digests(secondOutput);

            Assert.Contains("FallbackPlan.Recovery.dll", firstFiles.Keys);
            Assert.AreEqual(
                string.Join(", ", firstFiles.Keys),
                string.Join(", ", secondFiles.Keys),
                "The two builds wrote different files.");

            var differing = firstFiles.Keys
                .Where(name => firstFiles[name] != secondFiles[name])
                .ToList();
            Assert.IsEmpty(
                differing,
                "Built from the same source at another path, these differ: " + string.Join(", ", differing));
        }
        finally
        {
            DeleteQuietly(work);
        }
    }

    private static string CopySource(string root, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var name in RootFiles)
        {
            File.Copy(Path.Combine(root, name), Path.Combine(destination, name));
        }

        CopyTree(Path.Combine(root, "src"), Path.Combine(destination, "src"));
        return destination;
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(from))
        {
            var name = Path.GetFileName(directory);
            if (name is "bin" or "obj")
            {
                continue;
            }

            CopyTree(directory, Path.Combine(to, name));
        }
    }

    private static string Build(string source, string output)
    {
        var info = new ProcessStartInfo(
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [
                "build", Path.Combine("src", "FallbackPlan.Recovery", "FallbackPlan.Recovery.csproj"),
                "-c", "Release",
                "-o", output,
                "-p:ContinuousIntegrationBuild=true",
                "-p:RestoreLockedMode=true",
                "--disable-build-servers",
                "-nodeReuse:false",
            ])
        {
            WorkingDirectory = source,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        // The test host runs under the build that started it, and what that
        // build told its children is not this build's to inherit.
        foreach (var name in info.Environment.Keys.Where(IsBuildSetting).ToList())
        {
            info.Environment.Remove(name);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("dotnet did not start");
        var said = process.StandardOutput.ReadToEndAsync();
        var complained = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(BuildLimit))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The build under {source} ran past {BuildLimit}.");
        }

        process.WaitForExit();
        Assert.AreEqual(
            0,
            process.ExitCode,
            $"The build under {source} failed:\n{said.GetAwaiter().GetResult()}\n{complained.GetAwaiter().GetResult()}");
        return output;
    }

    private static bool IsBuildSetting(string name) =>
        name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("_MSBUILD", StringComparison.OrdinalIgnoreCase);

    private static SortedDictionary<string, string> Digests(string output)
    {
        var digests = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(output, file).Replace(Path.DirectorySeparatorChar, '/');
            using var stream = File.OpenRead(file);
            digests[name] = Convert.ToHexString(SHA256.HashData(stream));
        }

        return digests;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // A file a finished build still holds open on Windows is the
            // temporary directory's to clear; the result is already decided.
        }
        catch (UnauthorizedAccessException)
        {
            // As above: a read-only file left by a build does not change the result.
        }
    }
}
