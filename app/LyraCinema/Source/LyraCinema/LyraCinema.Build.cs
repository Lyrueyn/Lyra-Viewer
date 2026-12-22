using UnrealBuildTool;

public class LyraCinema : ModuleRules
{
    public LyraCinema(ReadOnlyTargetRules Target) : base(Target)
    {
        // Avoid the 2 GiB engine shared PCH on this 5-file scene module.
        // It causes long disk stalls on this workstation; explicit includes keep builds deterministic.
        PCHUsage = PCHUsageMode.NoPCHs;
        if (Target.Platform == UnrealTargetPlatform.Win64 && !Target.bBuildEditor)
            PublicSystemLibraries.Add("comctl32.lib");
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine", "InputCore" });
        PrivateDependencyModuleNames.AddRange(new[] {
            "ProceduralMeshComponent", "Slate", "SlateCore", "Json", "ImageWrapper", "ImageCore", "RenderCore"
        });
    }
}
