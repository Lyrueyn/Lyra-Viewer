#include "LyraObservatory.h"
#include "LyraGeometry.h"
#include "Camera/CameraActor.h"
#include "Camera/CameraComponent.h"
#include "Components/PointLightComponent.h"
#include "Engine/GameViewportClient.h"
#include "Engine/World.h"
#include "GameFramework/PlayerController.h"
#include "HAL/IConsoleManager.h"
#include "Misc/CommandLine.h"
#include "Misc/Parse.h"
#include "LyraLibrary.h"

using namespace LyraGeometry;

static bool IsLyraBackground()
{
    static const bool bEnabled = FParse::Param(FCommandLine::Get(), TEXT("LyraBackground"));
    return bEnabled;
}

ALyraObservatory::ALyraObservatory()
{
    DefaultPawnClass = nullptr;
    HUDClass = nullptr;
    PrimaryActorTick.bCanEverTick = true;
}

void ALyraObservatory::BeginPlay()
{
    Super::BeginPlay();
    APlayerController* PC = GetWorld()->GetFirstPlayerController();
    if (!PC) return;
    Camera = GetWorld()->SpawnActor<ACameraActor>();
    auto* Lens=Camera->GetCameraComponent();
    Lens->bConstrainAspectRatio=false;
    Lens->bOverrideAspectRatioAxisConstraint=true;
    Lens->SetAspectRatioAxisConstraint(AspectRatio_MaintainXFOV);
    auto& Grade=Lens->PostProcessSettings;
    Grade.bOverride_AutoExposureMethod=true;
    Grade.AutoExposureMethod=AEM_Manual;
    Grade.bOverride_AutoExposureApplyPhysicalCameraExposure=true;
    Grade.AutoExposureApplyPhysicalCameraExposure=false;
    Grade.bOverride_AutoExposureBias=true;
    Grade.AutoExposureBias=0;
    Grade.bOverride_BloomIntensity=true;
    Grade.BloomIntensity=.52f;
    Grade.bOverride_VignetteIntensity=true;
    Grade.VignetteIntensity=.44f;
    Lens->PostProcessBlendWeight=1;
    PC->bAutoManageActiveCameraTarget=false;
    FrameCamera();
    PC->SetViewTarget(Camera);
    PC->SetShowMouseCursor(!IsLyraBackground());
    if (IsLyraBackground())
    {
        if (UGameViewportClient* Client = GetWorld()->GetGameViewport())
        {
            Client->SetMouseCaptureMode(EMouseCaptureMode::NoCapture);
            Client->SetMouseLockMode(EMouseLockMode::DoNotLock);
            Client->SetIgnoreInput(true);
            Client->SetSuppressTransitionMessage(true);
        }
        if (!GIsEditor) GAreScreenMessagesEnabled = false;
        if (IConsoleVariable* Idle = IConsoleManager::Get().FindConsoleVariable(TEXT("t.IdleWhenNotForeground")))
            Idle->Set(0, ECVF_SetByCode);
    }
    else
    {
        PC->SetInputMode(FInputModeUIOnly().SetLockMouseToViewportBehavior(EMouseLockMode::DoNotLock));
    }

    Stage=GetWorld()->SpawnActor<AActor>();
    auto* Root=NewObject<USceneComponent>(Stage,TEXT("CelestialVault"));
    Stage->SetRootComponent(Root);
    Root->RegisterComponent();
    BuildHall();
    BuildOrrery();
    auto Lamp=[this,Root](V Where, FLinearColor Color, float Power, float Radius)
    {
        auto* L=NewObject<UPointLightComponent>(Stage);
        L->SetupAttachment(Root);
        L->SetMobility(EComponentMobility::Movable);
        L->SetCastShadows(false);
        L->SetLightColor(Color);
        L->SetIntensityUnits(ELightUnits::Candelas);
        L->SetIntensity(Power);
        L->SetAttenuationRadius(Radius);
        L->SetSourceRadius(26);
        L->SetRelativeLocation(Where);
        L->RegisterComponent();
    };
    Lamp(V(-192,-186,145), FLinearColor(1.f,.66f,.36f), 100, 720);
    Lamp(V(-90,235,-60), FLinearColor(.28f,.46f,1.f), 70, 530);
    Lamp(V(45,-10,0), FLinearColor(.06f,.60f,1.f), 28, 390);
    Lamp(V(10,0,-225), FLinearColor(.23f,.10f,1.f), 31, 465);
    if (IsLyraBackground())
    {
        BuildSky();
        UE_LOG(LogTemp, Display, TEXT("Lyra: background initialized; library=off input=off"));
        return;
    }
    InstallLyraLibrary(GetWorld());
    UE_LOG(LogTemp, Display, TEXT("Lyra: observatory and library initialized"));
}

void ALyraObservatory::FrameCamera()
{
    FIntPoint Size;
    GetWorld()->GetFirstPlayerController()->GetViewportSize(Size.X,Size.Y);
    if(Size.X<1 || Size.Y<1) Size=FIntPoint(1600,900);
    if(Size==Viewport) return;
    Viewport=Size;
    const double Aspect=double(Size.X)/Size.Y;
    const bool bBackdrop = IsLyraBackground();
    const double H=FMath::Max(bBackdrop ? 1940. : 820., 750./Aspect), W=H*Aspect;
    const double D=bBackdrop ? 3200. : 1320.;
    const FRotator Angle(-11,0,0);
    // Keep the smaller background orrery in the WinUI header on resize.
    const V Offset = bBackdrop ? V(D,.32*W,.29*H) : V(D,.15*W,.13*H);
    Camera->SetActorLocationAndRotation(-Angle.RotateVector(Offset),Angle);
    Camera->GetCameraComponent()->SetFieldOfView(float(FMath::RadiansToDegrees(2.*atan(.5*W/D))));
}

void ALyraObservatory::Tick(float DeltaSeconds)
{
    Super::Tick(DeltaSeconds);
    if (!Prism || !Camera || !GetWorld()->GetFirstPlayerController()) return;
    Time+=FMath::Min(DeltaSeconds,.08f);
    FrameCamera();
    Spindle->SetRelativeRotation(FRotator(10+sin(Time*.13)*4, -21+6*cos(Time*.15), 2.6*Time));
    Ecliptic->SetRelativeRotation(FRotator(2,0,-19+sin(Time*.17)*7).Quaternion()*FRotator(69,0,-4.4*Time).Quaternion());
    Meridian->SetRelativeRotation(FRotator(-4,0,36+cos(Time*.11)*9).Quaternion()*FRotator(0,59,-9*Time).Quaternion());
    Prism->SetRelativeLocationAndRotation(AxisZ*(6*sin(Time*.78)),FRotator(0,16*Time,0));
    Dust->SetRelativeRotation(FRotator(0,0,-.94*Time));
    if (SkyFrame) AnimateSky();
}

void ALyraObservatory::BuildOrrery()
{
    auto* Root=Stage->GetRootComponent();
    {
        Assembly A;
        auto& Metal=A.Alloy; auto& Beam=A.Radiance;
        Metal.Band(O,213,18,13,InkBlue);
        Metal.Band(O,224,5,16,Gold);
        Metal.Band(O,202,4,11,Gold);
        Metal.Band(O,193,1.3,3,Gold);
        Beam.Band(-AxisX*7,219,.72,.7,Etch);
        Beam.Band(-AxisX*7,205,.65,.7,LightGold);
        Beam.Band(O,232,.64,.85,LightGold.Scale(.38));
        for(int J=0; J<240; ++J)
        {
            const double T=Tau*J/240;
            const V U=Polar(T), W=Polar(T+Tau/4), P=U*217-AxisX*7;
            const bool Large=J%5==0;
            Beam.Rod(P, P-U*(Large?9.:4.), Large?.86:.43, Large?LightGold:Gold,4);
            if(J%20!=0) continue;
            Metal.Band(O,238,4.5,7,Gold,T+.052,T+Tau/12-.052);
            Beam.Band(O,242,.84,1.3,LightGold,T+.092,T+Tau/12-.092);
            Metal.Jewel(U*231,AxisX*12,W*13,U*25,Gold,4);
            Beam.Jewel(U*231-AxisX*10,AxisX*5,W*7,U*14,(J%60)?Cyan:Etch,4);
            A.Glow.Halo(U*231-AxisX*16,W*27,U*33,(J%60?Cyan:Etch).Scale(.22));
            const V Apex=U*171-AxisX*4;
            Metal.Rod(Apex,U*199+W*14,1.4,Gold);
            Metal.Rod(Apex,U*199-W*14,1.4,Gold);
            Beam.Jewel(Apex,AxisX*2,W*2,U*6,LightGold,4);
        }
        Spindle=A.Attach(Stage,Root,TEXT("Zodiac"));
    }
    {
        Assembly A;
        A.Alloy.Band(O,275,10,7,InkBlue);
        A.Alloy.Band(O,281,2.6,9,Gold);
        A.Alloy.Band(O,269,2.6,8,Gold);
        A.Radiance.Band(-AxisX*4,275,1,1,Cyan);
        A.Radiance.Band(AxisX*4,275,1,1,Cyan);
        for(int J=0; J<8; ++J)
        {
            const double T=Tau*J/8;
            const V U=Polar(T), W=Polar(T+Tau/4);
            A.Alloy.Band(O,292,1.3,2,Gold,T+.055,T+Tau/8-.055);
            A.Alloy.Jewel(U*275,AxisX*11,U*16,W*24,Gold,8);
            A.Radiance.Jewel(U*275,AxisX*13,U*10,W*14,Ice,6);
            A.Glow.Halo(U*275,W*60,U*56,Cyan.Scale(.19));
        }
        Ecliptic=A.Attach(Stage,Root,TEXT("Ecliptic"));
    }
    {
        Assembly A;
        A.Alloy.Band(O,163,5,5,Gold);
        A.Radiance.Band(O,155,1.3,1.4,Etch);
        for(int J=0; J<6; ++J)
        {
            const double T=Tau*J/6;
            A.Alloy.Band(O,169,2,3,Gold,T+.025,T+Tau/6-.025);
            A.Radiance.Jewel(Polar(T)*165,AxisX*5,Polar(T)*10,Polar(T+Tau/4)*5,LightGold,6);
        }
        Meridian=A.Attach(Stage,Root,TEXT("Meridian"));
    }
    {
        Assembly A;
        // A double terminated, step-cut sapphire. Inner hot facets and dark
        // edge facets are independent; yaw reveals different internal cuts.
        constexpr int Sides=8;
        const Ink Palette[]={Ink(0x0127cf,.63f),Ink(0x0dcaff,1.1f),Ink(0x111c99,.38f),Ink(0x045fff,.84f),Ink(0x0773b7,.45f),Ink(0x018fff,1.5f),Ink(0x390fcc,.54f),Ink(0x0557ff,.83f)};
        for(int J=0; J<Sides; ++J)
        {
            const double T=Tau*J/Sides;
            auto Rim=[](double Angle){return AxisX*cos(Angle)+AxisY*sin(Angle);};
            const V P=Rim(T)*63+AxisZ*7, Q=Rim(T+Tau/Sides)*63+AxisZ*7;
            const V L=Rim(T+Tau/(2*Sides))*47-AxisZ*36, H=Rim(T+Tau/(2*Sides))*39+AxisZ*60;
            const V NextL=Rim(T+Tau*1.5/Sides)*47-AxisZ*36, NextH=Rim(T+Tau*1.5/Sides)*39+AxisZ*60;
            const V Top=AxisZ*128, Bottom=AxisZ*(-116);
            Ink I=Palette[J], J2=Palette[(J+3)%Sides];
            A.Radiance.Face(P,Q,H,I.Scale(1.6),Ice.Scale(.5),I.Scale(.44));
            A.Radiance.Face(P,Q,L,Ice.Scale(.3),J2.Scale(1.7),J2.Scale(.17));
            A.Radiance.Face(L,Q,NextL,J2.Scale(.7),I.Scale(.68),I.Scale(.32));
            A.Radiance.Face(H,Q,NextH,J2.Scale(.18),J2.Scale(.9),I.Scale(.4));
            A.Radiance.Face(H,NextH,Top,I.Scale(.39),I.Scale(.81),Ice.Scale(.65));
            A.Radiance.Face(L,NextL,Bottom,J2.Scale(.19),J2.Scale(.67),Cyan.Scale(.86));
            A.Radiance.Rod(P,H,.42,Cyan.Scale(.7),3);
            A.Radiance.Rod(H,Top,.53,Ice.Scale(.54),3);
            A.Radiance.Rod(L,Bottom,.43,Cyan.Scale(.7),3);
            A.Radiance.Rod(P,L,.39,Cyan.Scale(.6),3);
            if(J%2==0)
            {
                const V Dir=Rim(T);
                A.Alloy.Jewel(Dir*84-AxisZ*4, Dir*7, (AxisZ^Dir)*9,AxisZ*31,Gold,4);
                A.Radiance.Jewel(Dir*89-AxisZ*4,Dir*5,(AxisZ^Dir)*6,AxisZ*19,Cyan,4);
            }
        }
        Prism=A.Attach(Stage,Root,TEXT("SiderealPrism"));
    }
}
