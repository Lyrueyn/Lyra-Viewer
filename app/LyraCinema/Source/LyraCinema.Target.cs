using UnrealBuildTool;

public class LyraCinemaTarget : TargetRules
{
    public LyraCinemaTarget(TargetInfo Target) : base(Target)
    {
        Type = TargetType.Game;
        DefaultBuildSettings = BuildSettingsVersion.V8;
        IncludeOrderVersion = EngineIncludeOrderVersion.Unreal5_9;
        ExtraModuleNames.Add("LyraCinema");
    }
}
