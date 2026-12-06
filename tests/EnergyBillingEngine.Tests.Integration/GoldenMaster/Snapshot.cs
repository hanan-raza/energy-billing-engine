using System.Runtime.CompilerServices;
using System.Text;
using Shouldly;

namespace EnergyBillingEngine.Tests.Integration.GoldenMaster;

/// <summary>
/// Approval-test helper: compares text with a snapshot file committed under <c>tests/TestData/golden-master</c>.
/// </summary>
/// <remarks>
/// A missing snapshot is written on the first run and the test passes, so a new case only needs a review of the
/// written file before it is committed. On CI (<c>CI=true</c>) a missing snapshot fails instead: there, a case
/// without its expected result would otherwise approve whatever the code produces. On a mismatch the actual
/// output is written next to the snapshot as <c>*.received.json</c> (git-ignored) to diff or, if the change is
/// intended, to copy over the snapshot.
/// </remarks>
internal static class Snapshot
{
    public static string Directory { get; } = FindDirectory();

    public static void Match(string name, string actual)
    {
        var expectedPath = Path.Combine(Directory, $"{name}.json");
        var receivedPath = Path.Combine(Directory, $"{name}.received.json");
        actual = Normalize(actual);

        if (!File.Exists(expectedPath))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(receivedPath, actual, Utf8);
                throw new ShouldAssertException($"Snapshot {expectedPath} is missing. Run the test locally, review the written file and commit it.");
            }

            System.IO.Directory.CreateDirectory(Directory);
            WriteIfAbsent(expectedPath, actual);
        }

        var expected = Normalize(File.ReadAllText(expectedPath, Utf8));
        if (expected == actual)
        {
            File.Delete(receivedPath);
            return;
        }

        File.WriteAllText(receivedPath, actual, Utf8);
        throw new ShouldAssertException(
            $"Golden master '{name}' differs from {expectedPath}.{Environment.NewLine}{FirstDifference(expected, actual)}{Environment.NewLine}" +
            $"Actual output: {receivedPath}");
    }

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // Both database providers can run the same new case at once; the first one writes, the second compares.
    private static void WriteIfAbsent(string path, string content)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream, Utf8);
            writer.Write(content);
        }
        catch (IOException) when (File.Exists(path))
        {
        }
    }

    // Git may check the files out with CRLF on Windows; the content is compared, not the line endings.
    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";

    private static string FirstDifference(string expected, string actual)
    {
        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        for (var i = 0; i < Math.Max(expectedLines.Length, actualLines.Length); i++)
        {
            var e = i < expectedLines.Length ? expectedLines[i] : "<end of file>";
            var a = i < actualLines.Length ? actualLines[i] : "<end of file>";
            if (e != a)
            {
                return $"First difference in line {i + 1}:{Environment.NewLine}  expected: {e.Trim()}{Environment.NewLine}  actual:   {a.Trim()}";
            }
        }

        return "The files differ only in line endings.";
    }

    // The snapshots live in the source tree, not in bin, so a written snapshot can be reviewed and committed.
    private static string FindDirectory([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "TestData", "golden-master"));
}
