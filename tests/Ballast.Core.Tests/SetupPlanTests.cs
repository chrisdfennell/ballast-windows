// Ballast for Windows — GPL-3.0.
using Ballast.Core;
using Ballast.Core.Setup;
using Xunit;

namespace Ballast.Core.Tests;

public class SetupPlanTests
{
    const string NoSudo = "This account can't run admin commands (sudo). Use an administrator account.";

    [Theory]
    [InlineData(NasType.Synology, KeyMethod.RootOwned, true, SudoFallback.None, "")]
    [InlineData(NasType.Qnap, KeyMethod.Simple, false, SudoFallback.None, "admin")]
    [InlineData(NasType.Unraid, KeyMethod.PasteInUi, false, SudoFallback.None, "root")]
    [InlineData(NasType.TrueNas, KeyMethod.PasteInUi, false, SudoFallback.TellUserToAllowInUi, "truenas_admin")]
    [InlineData(NasType.OpenMediaVault, KeyMethod.RootOwned, true, SudoFallback.None, "")]
    [InlineData(NasType.Asustor, KeyMethod.Simple, false, SudoFallback.None, "admin")]
    [InlineData(NasType.TerraMaster, KeyMethod.Simple, false, SudoFallback.SwitchToInstalled, "")]
    [InlineData(NasType.Linux, KeyMethod.RootOwned, true, SudoFallback.None, "")]
    public void PlanMatchesSpec(NasType type, KeyMethod key, bool installAgent, SudoFallback fallback, string user)
    {
        var plan = SetupPlan.For(type);

        Assert.Equal(type, plan.Nas);
        Assert.Equal(key, plan.Key);
        Assert.Equal(installAgent, plan.InstallAgent);
        Assert.Equal(fallback, plan.Fallback);

        // The preset's example user, except the placeholder "you": that is nobody's account.
        var example = NasPreset.For(type).ExampleDestination.Split('@')[0];
        Assert.Equal(example == "you" ? "" : example, plan.DefaultUser);
        Assert.Equal(user, plan.DefaultUser);

        Assert.InRange(plan.Checklist.Count, 2, 3);
        Assert.All(plan.Checklist, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.DoesNotContain("PowerShell", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".ps1", line, StringComparison.OrdinalIgnoreCase);
        });

        // Only the two paste-it-yourself types say where to paste.
        Assert.Equal(key == KeyMethod.PasteInUi, plan.PasteLocation is not null);
        if (type == NasType.Unraid) Assert.Contains("Users > root", plan.PasteLocation);
        if (type == NasType.TrueNas) Assert.Contains("Credentials > Users", plan.PasteLocation);

        if (type == NasType.TrueNas)
            Assert.Contains("Allow all sudo commands with no password", plan.SudoRefusedText);
        else
            Assert.Equal(NoSudo, plan.SudoRefusedText);

        // "SSH with a password isn't allowed" names this NAS's own setting, never another NAS's menu.
        Assert.False(string.IsNullOrWhiteSpace(plan.SshNotAllowedText));
        if (type == NasType.Qnap) Assert.Contains("Edit Access Permission", plan.SshNotAllowedText);
        else Assert.DoesNotContain("QTS", plan.SshNotAllowedText);
        if (type == NasType.TrueNas)
        {
            Assert.Contains("Allow Password Authentication", plan.SshNotAllowedText);
            Assert.Contains(plan.Checklist, line => line.Contains("password", StringComparison.OrdinalIgnoreCase));
        }

        // American English: a setting is turned on, never "ticked".
        Assert.All(plan.Checklist.Append(plan.PasteLocation ?? "").Append(plan.SudoRefusedText).Append(plan.SshNotAllowedText),
            text => Assert.DoesNotMatch(@"(?i)\b(un)?tick(s|ed|ing)?\b", text));
    }

    [Fact]
    public void EveryNasTypeHasAPlan() =>
        Assert.All(Enum.GetValues<NasType>(), type => Assert.Equal(type, SetupPlan.For(type).Nas));
}
