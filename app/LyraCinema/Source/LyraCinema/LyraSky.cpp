#include "LyraObservatory.h"
#include "LyraGeometry.h"
#include "Camera/CameraActor.h"
#include "Camera/CameraComponent.h"

using namespace LyraGeometry;

namespace
{
// Local coordinates in the camera frustum: depth, right, up. Geometry is
// generated only once. Independent layers drift through the same light field.
constexpr double SkyDepth = 2000.;
constexpr double SkyHeight = 1000.;

V Fold(double U, double Strand, int Layer)
{
    const double Angle = U*.0044 + Layer*1.5 + Strand*.12;
    const double Z0 = Layer == 0 ? -322. : (Layer == 1 ? -374. : 238.);
    return V(36.*sin(Angle*1.6)+Strand*26., U,
        Z0 + 72.*sin(Angle) + 32.*sin(Angle*1.61+2.) + 12.*cos(Angle*3.6)
        + Strand*(21.+16.*cos(Angle*1.45)));
}

void LightCurtain(Mesh& M, int Layer)
{
    const Ink Veil[] = {Ink(0x036eff,.29f),Ink(0x5820ff,.24f),Ink(0x1858ec,.10f)};
    constexpr int Steps=450;
    for(int J=0;J<Steps;++J)
    {
        const double A=8.*J-1800., B=A+8.;
        auto Sample=[Layer,&Veil](double U){
            const double Phase=U*.006+Layer;
            const double FoldLight=.47+.34*sin(Phase)+.19*sin(Phase*2.8);
            return Veil[Layer].Scale(.23+FoldLight);
        };
        const Ink C0=Sample(A), C1=Sample(B);
        const V P=Fold(A,0,Layer), Q=Fold(B,0,Layer);
        const V H=AxisZ*(148.+55.*sin(A*.009)), K=AxisZ*(148.+55.*sin(B*.009));
        M.Quad(P-H*.4,Q-K*.4,Q,P,C0.Scale(0),C1.Scale(0),C1,C0);
        M.Quad(P,Q,Q+K,P+H,C0,C1,C1.Scale(0),C0.Scale(0));
        // Thin silvery ribs roll over the diffuse glow like woven glass.
        for(int S=-6; S<=6; ++S)
        {
            const V L=Fold(A,S/5.,Layer), R=Fold(B,S/5.,Layer);
            const V Edge=AxisZ*(S==0 ? 1.7 : .74);
            const Ink Rib = (S==0 ? Ice : (S%3==0 ? Violet : Cyan)).Scale(Layer==2?.025:.078);
            const double Pulse=.48+.40*sin(.008*A+S*.65)+.12*sin(.019*A);
            const Ink Tip=Rib.Scale(Pulse), Zero=Tip.Scale(0);
            M.Quad(L-Edge,R-Edge,R,L,Zero,Zero,Tip,Tip);
            M.Quad(L,R,R+Edge,L+Edge,Tip,Tip,Zero,Zero);
        }
    }
}

// A spherical twilight world. The rim is a ribbon of light above the
// surface, not an image. A second plane of narrow rings crosses the limb.
void RingWorld(Assembly& Body)
{
    constexpr int Lat=42, Lon=96;
    constexpr double Radius=99.;
    auto At=[](int Row,int Column){
        const double Latitude=(double(Row)/Lat-.5)*Tau*.5;
        const double Longitude=Tau*Column/Lon;
        return V(cos(Latitude)*cos(Longitude),cos(Latitude)*sin(Longitude),sin(Latitude));
    };
    auto Shade=[](const V& N){
        const double Sun=FMath::Max(0.,N|V(.49,.67,.55));
        const double Rim=pow(1.-FMath::Abs(N.X),3.);
        const double Stripes=.82+.1*sin(N.Z*35+N.Y*1.7)+.06*sin(N.Z*69)+.02*cos(N.Z*115);
        return Ink(0x246dff,float(.012+.65*Sun*Sun*Stripes+Rim*(.08+.82*Sun)));
    };
    for(int J=0;J<Lon;++J)
    {
        for(int I=0;I<Lat;++I)
        {
            const V A=At(I,J), B=At(I,J+1), C=At(I+1,J+1), D=At(I+1,J);
            Body.Radiance.Quad(A*Radius,B*Radius,C*Radius,D*Radius,Shade(A),Shade(B),Shade(C),Shade(D));
        }
        const V A=Polar(Tau*J/Lon), B=Polar(Tau*(J+1)/Lon);
        const Ink L=Cyan.Scale(.12+.10*(A.Y+A.Z)*.7);
        Body.Glow.Quad(A*Radius,B*Radius,B*123,A*123,L,L,L.Scale(0),L.Scale(0));
    }
    const V Along=Polar(.29), Across=AxisX*.975+Polar(.29+Tau/4)*.222;
    for(int J=0;J<29;++J)
    {
        const double R=130+J*2.28;
        if(J==9 || J==10 || J==23) continue;
        const Ink C=(J%7==0 ? LightGold : (J%2 ? Cyan : Violet)).Scale(.08+.045*cos(J*.52));
        Body.Radiance.Band(O,R,J%7==0?1.8:1.1,.5,C,0,Tau,Along,Across);
    }
    Body.Glow.Halo(AxisX*112,AxisY*270,AxisZ*270,Ink(0x224eff,.27f),42);
    Body.Glow.Halo(Polar(.51)*100,AxisY*46,AxisZ*38,Ice.Scale(.20));
}
}

void ALyraObservatory::BuildSky()
{
    SkyFrame=NewObject<USceneComponent>(Stage,TEXT("SkyFrame"));
    SkyFrame->SetupAttachment(Camera->GetRootComponent());
    SkyFrame->SetMobility(EComponentMobility::Movable);
    SkyFrame->RegisterComponent();
    FRandomStream Rng(4981);
    for(int I=0; I<3; ++I)
    {
        Assembly A;
        LightCurtain(A.Glow,I);
        Curtains.Add(A.Attach(Stage,SkyFrame,*FString::Printf(TEXT("Silk%d"),I)));
    }
    {
        Assembly A;
        RingWorld(A);
        Moon=A.Attach(Stage,SkyFrame,TEXT("RingWorld"));
    }
    for(int I=0;I<4;++I)
    {
        Assembly A;
        for(int J=0;J<165;++J)
        {
            const V P(Rng.FRandRange(-150,150),Rng.FRandRange(-1710,1710),Rng.FRandRange(-660,660));
            const Ink Light=(J%5==0 ? LightGold : (J%3==0 ? Violet : Ice)).Scale(.38+Rng.FRand()*.44);
            const float Radius=Rng.FRandRange(.6,2.5);
            A.Glow.Star(P,Radius,Light);
            if (J%6==0) A.Glow.Halo(P,AxisY*Radius*7,AxisZ*Radius*7,Light.Scale(.083),9);
            if (J%18==0)
            {
                A.Glow.Halo(P,AxisY*14,AxisZ*1.3,Light.Scale(.6),10);
                A.Glow.Halo(P,AxisY*1.25,AxisZ*11,Light.Scale(.5),10);
            }
        }
        SparkLayers.Add(A.Attach(Stage,SkyFrame,*FString::Printf(TEXT("Drift%d"),I)));
    }
    for(int I=0;I<4;++I)
    {
        Assembly A;
        const Ink Hue=(I==1 ? Etch : Ice);
        const V Tail=-AxisY*(140.+I*31.)+AxisZ*(38.+I*12.);
        for (double Width : {1.35,6.5,23.})
        {
            const Ink C=Hue.Scale(Width<2?.85:(Width<10?.14:.03));
            const V Edge=AxisZ*Width;
            A.Glow.Face(Tail,Edge,O,C.Scale(0),C.Scale(0),C);
            A.Glow.Face(Tail,O,-Edge,C.Scale(0),C,C.Scale(0));
        }
        A.Glow.Halo(O,AxisY*21,AxisZ*18,Hue.Scale(.6),16);
        A.Glow.Star(O,3,Hue);
        Meteors.Add(A.Attach(Stage,SkyFrame,*FString::Printf(TEXT("Meteor%d"),I)));
    }
    AnimateSky();
}

void ALyraObservatory::AnimateSky()
{
    const double Aspect=double(Viewport.X)/FMath::Max(1,Viewport.Y);
    const double Width=SkyHeight*Aspect;
    const double Fov=FMath::DegreesToRadians(Camera->GetCameraComponent()->FieldOfView);
    const double Unit=SkyDepth*2.*tan(.5*Fov)/Width;
    // Preserve the spherical silhouette across aspect ratios. The three
    // luminous veils slide at different depths, faster than the distant sky.
    auto Place=[Unit](USceneComponent* Part,double Depth,double U,double V0,double S=1.) {
        const double Pixel=Unit*Depth/SkyDepth;
        Part->SetRelativeLocation(V(Depth,Pixel*U,Pixel*V0));
        Part->SetRelativeScale3D(V(Pixel*S));
    };
    for (int I=0;I<Curtains.Num();++I)
    {
        const double Phase=Time*(.36+I*.052)+I*1.9;
        Place(Curtains[I],1890+I*115,145*sin(Phase),19*sin(Phase*1.73));
        Curtains[I]->SetRelativeRotation(FRotator(0,0,2.6*sin(Phase*.91)));
    }
    Place(Moon,2340,-.21*Width+24*cos(Time*.14),-375+13*sin(Time*.24));
    Moon->SetRelativeRotation(FRotator(0,0,-5+4*sin(Time*.17)));
    for(int I=0;I<SparkLayers.Num();++I)
    {
        const double Phase=Time*(.27+.085*I)+I*1.8;
        Place(SparkLayers[I],1350+I*230,89*sin(Phase*.86),56*cos(Phase));
        SparkLayers[I]->SetRelativeRotation(FRotator(0,0,3.*sin(Phase*.6)));
    }
    for(int I=0;I<Meteors.Num();++I)
    {
        const double P=FMath::Fmod(Time/(7.8+I*.76)+.19+I*.253,1.);
        const double U=P*2.18;
        const double Altitude[]={390.,-138.,-245.,490.};
        const double Brightness=FMath::Clamp(FMath::Min(U,1.-U)*6.,0.,1.);
        Place(Meteors[I],1230+I*80,Width*(-.54+1.18*U),Altitude[I]-Width*.29*U,Brightness);
    }
}
