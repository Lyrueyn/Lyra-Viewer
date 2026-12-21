#pragma once

#include "CoreMinimal.h"
#include "Materials/MaterialInterface.h"
#include "ProceduralMeshComponent.h"

namespace LyraGeometry
{
// AxisX is depth, AxisY is screen-right and AxisZ is up. Keep all geometry in the
// coordinate frame of its moving assembly; no per-frame vertex uploads.
using V = FVector;
const V AxisX(1,0,0), AxisY(0,1,0), AxisZ(0,0,1), O(0,0,0);
constexpr double Tau = 2.0 * UE_DOUBLE_PI;
inline V Polar(double A) { return AxisY * cos(A) + AxisZ * sin(A); }

struct Ink
{
    FColor Hue;
    float Flux, Rough;
    Ink(uint32 RGB, float Radiance = 1.f, float Finish = .28f)
        : Hue((RGB >> 16) & 255, (RGB >> 8) & 255, RGB & 255), Flux(Radiance), Rough(Finish) {}
    Ink Scale(double Factor) const { Ink Result(*this); Result.Flux *= float(Factor); return Result; }
};

const Ink Gold(0xff9935, .38f), LightGold(0xffc766, 1.45f), Etch(0xffac35, 3.4f);
const Ink Bronze(0x6a3314, .20f), InkBlue(0x162550, .085f), Obsidian(0x0b1129, .045f);
const Ink Cyan(0x0baaff, 3.6f), Ice(0x68eaff, 7.f), Violet(0x6124ff, 1.25f);

struct Mesh
{
    TArray<V> Points, Normals;
    TArray<int32> Index;
    TArray<FVector2D> UV;
    TArray<FColor> Colors;
    TArray<FProcMeshTangent> Tangents;

    int32 Vertex(V P, V N, Ink I)
    {
        Normals.Add(N);
        UV.Emplace(I.Flux, I.Rough);
        Colors.Add(I.Hue);
        Tangents.Emplace(((FMath::Abs(N.Z) > .95 ? AxisX : AxisZ) ^ N).GetSafeNormal(), false);
        return Points.Add(P);
    }

    void Face(V A, V B, V C, Ink IA, Ink IB, Ink IC)
    {
        const V N = ((C-A) ^ (B-A)).GetSafeNormal();
        Index.Add(Vertex(A,N,IA)); Index.Add(Vertex(B,N,IB)); Index.Add(Vertex(C,N,IC));
    }
    void Face(V A, V B, V C, Ink I) { Face(A,B,C,I,I,I); }
    void Quad(V A, V B, V C, V D, Ink IA, Ink IB, Ink IC, Ink ID)
    {
        const V N = ((C-A) ^ (B-A)).GetSafeNormal();
        const int32 K = Vertex(A,N,IA);
        Vertex(B,N,IB); Vertex(C,N,IC); Vertex(D,N,ID);
        Index.Append({K,K+1,K+2,K,K+2,K+3});
    }
    void Quad(V A, V B, V C, V D, Ink I) { Quad(A,B,C,D,I,I,I,I); }

    // Extrude a beveled profile along a circular path. The bevels have a
    // separate tint to keep the silhouette legible against the nebula.
    void Band(V Center, double Radius, double Width, double Depth, Ink I,
              double Begin=0, double End=Tau, V Right=AxisY, V Up=AxisZ)
    {
        const V Axis = Right ^ Up;
        const int32 Steps = FMath::Max(2, FMath::CeilToInt((End-Begin)*32.));
        const double R=Radius, W=Width*.5, H=Depth*.5, B=FMath::Min(W,H)*.52;
        const double Heights[] = {-H, -H, -H+B, H-B, H, H, H-B, -H+B};
        const double Radii[] = {R-W+B, R+W-B, R+W, R+W, R+W-B, R-W+B, R-W, R-W};
        const double Glint[] = {1,1.94,.42,.60,.54,.51,.30,1.50};
        V Prev[8], Next[8];
        for (int32 J=0; J<=Steps; ++J)
        {
            const double A = Begin + (End-Begin)*J/Steps;
            const V Radial = Right*cos(A) + Up*sin(A);
            for (int32 K=0; K<8; ++K) Next[K] = Center + Axis*Heights[K] + Radial*Radii[K];
            if (J>0) for (int32 K=0; K<8; ++K)
            {
                const int32 L=(K+1)%8;
                Quad(Prev[K], Next[K], Next[L], Prev[L], I.Scale(Glint[K]));
            }
            if (End-Begin<Tau-.0001 && (J==0 || J==Steps))
                for (int32 K=1; K<7; ++K) Face(Next[0],Next[K],Next[K+1],I);
            FMemory::Memcpy(Prev,Next,sizeof(Next));
        }
    }

    void Rod(V Start, V End, double R, Ink I, int32 Sides=5)
    {
        V A,B;
        (End-Start).GetSafeNormal().FindBestAxisVectors(A,B);
        V P = A*R;
        for(int32 J=1; J<=Sides; ++J)
        {
            const V Q = R*(A*cos(Tau*J/Sides)+B*sin(Tau*J/Sides));
            Quad(Start+P, Start+Q, End+Q, End+P, I);
            P=Q;
        }
    }

    void Jewel(V Center, V A, V B, V Height, Ink I, int32 Count=6)
    {
        V P=Center+A;
        for(int32 J=1; J<=Count; ++J)
        {
            const V Q = Center + A*cos(Tau*J/Count) + B*sin(Tau*J/Count);
            Face(P,Q,Center+Height,I.Scale(.44+.82*FMath::Square(cos(J*2.1))));
            Face(Q,P,Center-Height,I.Scale(.2+.66*FMath::Square(sin(J*1.6))));
            P=Q;
        }
    }

    void Halo(V Center, V A, V B, Ink I, int32 Count=18)
    {
        // Gaussian-like radial falloff without a sampled texture.
        const double R[] = {0,.11,.29,.56,1}, Power[] = {1,.68,.27,.066,0};
        V P=A;
        for (int32 J=1; J<=Count; ++J)
        {
            const V Q=A*cos(Tau*J/Count)+B*sin(Tau*J/Count);
            Face(Center, Center+P*R[1], Center+Q*R[1], I, I.Scale(Power[1]), I.Scale(Power[1]));
            for(int32 K=1; K<4; ++K)
            {
                Ink Inside=I.Scale(Power[K]), Outside=I.Scale(Power[K+1]);
                Quad(Center+P*R[K],Center+P*R[K+1],Center+Q*R[K+1],Center+Q*R[K], Inside,Outside,Outside,Inside);
            }
            P=Q;
        }
    }

    void Star(V Center, double Size, Ink I)
    {
        const Ink Edge=I.Scale(0);
        for (int32 J=0; J<4; ++J)
            Face(Center, Center+Size*Polar(J*Tau/4), Center+Size*Polar((J+1)*Tau/4), I,Edge,Edge);
    }

    void Submit(UProceduralMeshComponent* Comp, int32 Section, UMaterialInterface* Material) const
    {
        if (!Points.Num()) return;
        Comp->CreateMeshSection(Section, Points, Index, Normals, UV, Colors, Tangents, false);
        Comp->SetMaterial(Section, Material);
    }
};

struct Assembly
{
    Mesh Alloy, Radiance, Glow;
    UProceduralMeshComponent* Attach(AActor* Owner, USceneComponent* Parent, FName Name) const
    {
        UProceduralMeshComponent* Comp = NewObject<UProceduralMeshComponent>(Owner, Name);
        Comp->SetupAttachment(Parent);
        Comp->SetMobility(EComponentMobility::Movable);
        Comp->SetCollisionEnabled(ECollisionEnabled::NoCollision);
        Comp->SetCanEverAffectNavigation(false);
        Comp->SetCastShadow(false);
        Comp->bUseAsOccluder=false;
        Alloy.Submit(Comp,0,LoadObject<UMaterialInterface>(nullptr,TEXT("/Game/Celestial/M_SiderealAlloy.M_SiderealAlloy")));
        Radiance.Submit(Comp,1,LoadObject<UMaterialInterface>(nullptr,TEXT("/Game/Celestial/M_Radiance.M_Radiance")));
        Glow.Submit(Comp,2,LoadObject<UMaterialInterface>(nullptr,TEXT("/Game/Celestial/M_Aureole.M_Aureole")));
        Comp->RegisterComponent();
        return Comp;
    }
};
}
