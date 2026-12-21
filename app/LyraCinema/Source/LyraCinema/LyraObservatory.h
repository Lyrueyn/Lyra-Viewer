#pragma once

#include "CoreMinimal.h"
#include "GameFramework/GameModeBase.h"
#include "LyraObservatory.generated.h"

class ACameraActor;

UCLASS()
class ALyraObservatory final : public AGameModeBase
{
    GENERATED_BODY()
public:
    ALyraObservatory();
    virtual void BeginPlay() override;
    virtual void Tick(float DeltaSeconds) override;

private:
    void BuildOrrery();
    void BuildHall();
    void BuildSky();
    void AnimateSky();
    UPROPERTY() TObjectPtr<USceneComponent> SkyFrame;
    UPROPERTY() TArray<TObjectPtr<USceneComponent>> Curtains;
    UPROPERTY() TArray<TObjectPtr<USceneComponent>> Meteors;
    UPROPERTY() TArray<TObjectPtr<USceneComponent>> SparkLayers;
    UPROPERTY() TObjectPtr<USceneComponent> Moon;
    void FrameCamera();
    UPROPERTY() TObjectPtr<ACameraActor> Camera;
    UPROPERTY() TObjectPtr<AActor> Stage;
    UPROPERTY() TObjectPtr<USceneComponent> Spindle;
    UPROPERTY() TObjectPtr<USceneComponent> Ecliptic;
    UPROPERTY() TObjectPtr<USceneComponent> Meridian;
    UPROPERTY() TObjectPtr<USceneComponent> Prism;
    UPROPERTY() TObjectPtr<USceneComponent> Dust;
    double Time = 0;
    FIntPoint Viewport = FIntPoint::ZeroValue;
};
