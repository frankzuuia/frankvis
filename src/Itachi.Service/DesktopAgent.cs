using Itachi.Core;

namespace Itachi.Service;

/// <summary>Holds tool-driven desktop helpers without intercepting owner language via Regex routing or rigid response_format schemas.</summary>
internal sealed class DesktopAgent(Kernel k)
{
    internal ChatComposer Composer { get; } = new(k);
    internal ChatWatch Watch { get; } = new(k);
    internal SkillLibrary Skills { get; } = new(Paths.Data);
    internal DraftBoard Drafts { get; } = new(k);
    internal CodexJobs Jobs { get; } = new(k);
    internal StudioLimits Studio { get; } = new(k);
    internal WorkBoard Board { get; } = new();

    internal void ClearContext()
    {
        Watch.Stop();
        Skills.Forget();
        Composer.Clear();
        Jobs.Clear();
        Board.Clear();
        k.Assistant.ForgetApplications();
    }
}
