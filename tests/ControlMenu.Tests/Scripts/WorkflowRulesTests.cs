using System.Runtime.CompilerServices;

namespace ControlMenu.Tests.Scripts;

/// <summary>
/// Two rules in the workflows that no run shows before it is too late: these read the files. The steps
/// themselves run on GitHub only.
/// </summary>
public class WorkflowRulesTests
{
    [Fact]
    public void ARelease_StopsWhenAFileIsMissing()
    {
        var steps = Steps("release.yml").Where(s => s.Any(l => l.Contains("uses: softprops/action-gh-release@"))).ToList();

        Assert.NotEmpty(steps);
        Assert.All(steps, step => Assert.Contains("fail_on_unmatched_files: true", step));
    }

    [Fact]
    public void AnActionsUpdateThatMergesByItself_IsNotHeldForReview()
    {
        const string merges = "steps.metadata.outputs.dependency-group == 'actions'";
        var steps = Steps("dependabot-auto-merge.yml");

        Assert.Contains(merges, Assert.Single(steps, s => s[0].StartsWith("- name: Auto-merge ")));
        var hold = Assert.Single(steps, s => s[0].StartsWith("- name: Hold "));
        var condition = string.Join(' ', hold.SkipWhile(l => l != "if: >-").Skip(1).TakeWhile(l => l != "run: |"));
        Assert.Equal(
            "steps.metadata.outputs.update-type == 'version-update:semver-major' && "
            + "steps.metadata.outputs.ghsa-id == '' && "
            + "steps.metadata.outputs.dependency-group != 'actions'", condition);
    }

    /// <summary>The steps of a workflow, each as its trimmed lines without comments.</summary>
    private static List<List<string>> Steps(string workflow, [CallerFilePath] string thisFile = "")
    {
        var repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", ".."));
        var steps = new List<List<string>>();
        foreach (var line in File.ReadAllLines(Path.Combine(repo, ".github", "workflows", workflow)))
        {
            if (line.StartsWith("      - ")) steps.Add([]);
            var text = line.Trim();
            if (steps.Count > 0 && text.Length > 0 && !text.StartsWith('#')) steps[^1].Add(text);
        }
        return steps;
    }
}
