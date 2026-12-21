#include "LyraObservatory.h"
#include "LyraGeometry.h"

using namespace LyraGeometry;

void ALyraObservatory::BuildHall()
{
    USceneComponent* Root=Stage->GetRootComponent();
    FRandomStream Random(40723);
    auto R=[&Random](float Low, float High) { return Random.FRandRange(Low,High); };
    {
        Assembly A;
        // A dark sky behind the architecture. Additive layers are separated
        // in depth so the distant clouds never brighten the foreground metal.
        A.Radiance.Quad(V(4200,-16000,-9000),V(4200,-16000,9000),V(4200,16000,9000),V(4200,16000,-9000),Ink(0x020820,.09f));
        auto& Cloud=A.Glow;
        Cloud.Halo(V(3800,0,-180), AxisY*2880,AxisZ*2480,Ink(0x055dfa,.46f),48);
        Cloud.Halo(V(3600,1190,300),AxisY*2150,AxisZ*2090,Ink(0x4c12cd,.19f),48);
        Cloud.Halo(V(3500,-1320,-260),AxisY*2600,AxisZ*1160,Ink(0x0659d6,.14f),48);
        // Nebula filament crossing the vault. Use fixed seed noise, not
        // per-frame sprites or external texture assets.
        for(int J=0; J<470; ++J)
        {
            const double T=R(-3800,2800), B=R(-1,1), Size=R(48,680);
            const V At(3300+R(-100,100),T,115+T*.21+190*sin(.002*T)+B*B*B*720);
            Cloud.Halo(At,Polar(.27)*Size,Polar(.27+Tau/4)*Size*R(.18,.63),
                Ink(T>400?0x6221fa:0x056edc,R(.001,.013)),10);
        }
        for(int J=0; J<2900; ++J)
        {
            const V Where(R(1800,2850),R(-4100,3160),R(-2060,1420));
            const double K=R(0,1);
            const Ink Hue(J%13==0?0xffb955:(J%5==0?0xa38eff:0x61adff),R(.2,3.4));
            Cloud.Star(Where,1.7+K*K*K*4.9,Hue);
            if(J%34==0)
            {
                Cloud.Halo(Where,AxisY*54,AxisZ*54,Hue.Scale(.15),12);
                Cloud.Halo(Where,AxisY*32,AxisZ*2.9,Hue.Scale(.7),12);
                Cloud.Halo(Where,AxisY*3.2,AxisZ*24,Hue.Scale(.7),12);
            }
        }
        A.Attach(Stage,Root,TEXT("AstralMist"));
    }
    {
        Assembly A;
        auto& Metal=A.Alloy;
        auto& Wire=A.Radiance;
        for (int J=0; J<3; ++J)
        {
            const V C=V(650+460*J,0,-32-65*J);
            const double Radius=688+132*J;
            Metal.Band(C,Radius,42,74,Obsidian);
            Metal.Band(C,Radius-24,7,79,Bronze);
            Metal.Band(C,Radius+23,4,79,InkBlue);
            Wire.Band(C-AxisX*39,Radius-9,2.4,2,Ink(0x196ad5,.37f));
            Wire.Band(C-AxisX*39,Radius+85,1.1,1.1,Ink(0x3a4ff0,.18f));
            for(int K=0; K<48; ++K)
            {
                const V U=Polar(Tau*K/48);
                Wire.Rod(C-AxisX*39+U*Radius,C-AxisX*39+U*(Radius+14),1.3,Ink(0x815dd6,.38f));
                if(K%4!=0) continue;
                Metal.Jewel(C+U*Radius,AxisX*58,(U^AxisX)*42,U*108,InkBlue,4);
                Wire.Jewel(C-AxisX*56+U*Radius,AxisX*8,(U^AxisX)*7,U*45,Ink(0x1778ff,.75f),4);
                A.Glow.Halo(C-AxisX*68+U*Radius,AxisY*132,AxisZ*132,Ink(0x226dff,.36f));
            }
        }
        for(int Sign: {-1,1})
        {
            for(int J=0; J<6; ++J)
            {
                const V Foot(-80+260*J,Sign*(540+J*54),-400-36*J);
                const V Crown=Foot+AxisZ*R(570,940);
                Metal.Rod(Foot,Crown,43,Obsidian,8);
                for(int K=0; K<8; ++K)
                {
                    const V Shift=43*(AxisX*cos(Tau*K/8)+AxisY*sin(Tau*K/8));
                    Wire.Rod(Foot+Shift,Crown+Shift,1.05,K%3==0?Ink(0x825528,.43f):Ink(0x152c74,.21f));
                }
                const V Stripe=Foot-AxisX*44;
                Wire.Jewel(Stripe+AxisZ*325,AxisX*2,AxisY*3,AxisZ*230,Ink(0x137bff,.63f),4);
                A.Glow.Halo(Stripe+AxisZ*335-AxisX*4,AxisY*68,AxisZ*430,Ink(0x3638ff,.10f));
            }
        }
        A.Attach(Stage,Root,TEXT("Gallery"));
    }
    {
        Assembly A;
        const V Base=AxisZ*(-279);
        auto& M=A.Alloy; auto& W=A.Radiance;
        M.Rod(Base-AxisZ*420,Base,230,Obsidian,72);
        for(int J=0; J<72; ++J)
        {
            const double T=Tau*J/72;
            const V U=AxisX*cos(T)+AxisY*sin(T), Next=AxisX*cos(T+Tau/72)+AxisY*sin(T+Tau/72);
            M.Face(Base,Base+U*230,Base+Next*230,InkBlue);
            W.Rod(Base+U*164+AxisZ*2,Base+U*(J%3?177.:203.)+AxisZ*2,1,Gold);
            M.Rod(Base+U*230-AxisZ*12,Base+U*230-AxisZ*173,4.2,Bronze,5);
        }
        for(int J=0; J<4; ++J)
        {
            const V C=Base-AxisZ*(8+J*24);
            M.Band(C,231+J*11,20,19,InkBlue,0,Tau,AxisX,AxisY);
            M.Band(C+AxisZ*8,241+J*11,3,4,Gold,0,Tau,AxisX,AxisY);
            W.Band(C-AxisZ*6,242+J*11,2,2,Cyan.Scale(.48),0,Tau,AxisX,AxisY);
        }
        for(double Radius:{52.,66.,111.,143.,155.,210.,221.,336.,394.})
            W.Band(Base+AxisZ*3,Radius,1.6,1.3,Radius<144.?Cyan:LightGold.Scale(.6),0,Tau,AxisX,AxisY);
        for (int J=0; J<22; ++J)
        {
            const double T=Tau*J/22;
            const V Start=Base+(AxisX*cos(T)+AxisY*sin(T))*R(10,48)+AxisZ*4;
            const V End=Start+AxisZ*R(35,201);
            A.Glow.Quad(Start-AxisY*.68, Start+AxisY*.68, End+AxisY*.18, End-AxisY*.18, Cyan.Scale(.32),Cyan.Scale(.32),Cyan.Scale(0),Cyan.Scale(0));
        }
        A.Glow.Halo(Base+AxisZ*12,AxisY*245,AxisZ*39,Cyan.Scale(.53),48);
        A.Glow.Halo(Base+AxisZ*57,AxisY*119,AxisZ*210,Ink(0x085cff,.42f),36);
        A.Glow.Halo(AxisX*115,AxisY*230,AxisZ*290,Ink(0x008fff,.69f),48);
        A.Glow.Halo(-AxisX*92+AxisZ*7,AxisY*220,AxisZ*9,Ice.Scale(.17),28);
        A.Glow.Halo(-AxisX*86+AxisZ*7,AxisY*114,AxisZ*111,Cyan.Scale(.16),32);
        A.Attach(Stage,Root,TEXT("Sanctuary"));
    }
    {
        Assembly A;
        for (int J=0; J<460; ++J)
        {
            const V P=AxisX*R(-302,294)+Polar(R(0,Tau))*R(109,525);
            const Ink Hue=(J%3?Etch:Cyan).Scale(R(.28,1.4));
            A.Glow.Star(P,R(.78,2.75),Hue);
            if (J%7==0) A.Glow.Halo(P,AxisY*11,AxisZ*11,Hue.Scale(.11),10);
        }
        Dust=A.Attach(Stage,Root,TEXT("Stardust"));
    }
}
