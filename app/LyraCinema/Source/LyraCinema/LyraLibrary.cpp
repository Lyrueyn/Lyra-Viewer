#include "LyraLibrary.h"
#include "CoreMinimal.h"
#include "Engine/GameViewportClient.h"
#include "Engine/World.h"
#include "Engine/Texture2D.h"
#include "ImageUtils.h"
#include "HAL/FileManager.h"
#include "HAL/PlatformMisc.h"
#include "Misc/CommandLine.h"
#include "Misc/FileHelper.h"
#include "Misc/Parse.h"
#include "Serialization/JsonReader.h"
#include "Serialization/JsonSerializer.h"
#include "Dom/JsonObject.h"
#include "UObject/StrongObjectPtr.h"
#include "Fonts/CompositeFont.h"
#include "Fonts/SlateFontInfo.h"
#include "Styling/CoreStyle.h"
#include "Styling/SlateTypes.h"
#include "Brushes/SlateRoundedBoxBrush.h"
#include "Rendering/DrawElements.h"
#include "Rendering/DrawElementTypes.h"
#include "Widgets/SCompoundWidget.h"
#include "Widgets/SBoxPanel.h"
#include "Widgets/SOverlay.h"
#include "Widgets/Images/SImage.h"
#include "Widgets/Input/SButton.h"
#include "Widgets/Input/SEditableTextBox.h"
#include "Widgets/Layout/SBox.h"
#include "Widgets/Layout/SBorder.h"
#include "Widgets/Layout/SScaleBox.h"
#include "Widgets/Layout/SSpacer.h"
#include "Widgets/Text/STextBlock.h"
#include "InputCoreTypes.h"
#include "Framework/Application/SlateApplication.h"
#include "Framework/Application/IInputProcessor.h"

namespace LyraLibrary
{
static FLinearColor Ink(const TCHAR* Hex, float Alpha = 1.f)
{
    FLinearColor C = FLinearColor::FromSRGBColor(FColor::FromHex(Hex));
    C.A = Alpha;
    return C;
}
static const FLinearColor Ice = Ink(TEXT("91E8FF"));
static const FLinearColor Gold = Ink(TEXT("F7DCA2"));
static const FLinearColor White = Ink(TEXT("F2F8FF"));
static const FLinearColor Silver = Ink(TEXT("B4CDE4"));
static const FLinearColor Night = Ink(TEXT("071326"));

// Game input mode can be intercepted by the viewport before it reaches the library widget.
// Handle the library's small keyboard contract at Slate's pre-game priority as a fallback.
class FLyraLibraryKeys final : public IInputProcessor
{
public:
    explicit FLyraLibraryKeys(TWeakPtr<class SCinemaLibrary> InOwner) : Owner(MoveTemp(InOwner)) {}
    virtual void Tick(float, FSlateApplication&, TSharedRef<ICursor>) override {}
    virtual bool HandleKeyDownEvent(FSlateApplication&, const FKeyEvent& Event) override;
    virtual const TCHAR* GetDebugName() const override { return TEXT("LyraCinemaLibraryKeys"); }
private:
    TWeakPtr<class SCinemaLibrary> Owner;
};

// Transparent, two-axis scrim. Only the 3D world paints the scenery behind it.
class SLightFall final : public SLeafWidget
{
public:
    SLATE_BEGIN_ARGS(SLightFall) {} SLATE_END_ARGS()
    void Construct(const FArguments&) { SetVisibility(EVisibility::HitTestInvisible); }
    virtual FVector2D ComputeDesiredSize(float) const override { return FVector2D::ZeroVector; }
    virtual int32 OnPaint(const FPaintArgs&, const FGeometry& G, const FSlateRect&, FSlateWindowElementList& Out,
        int32 Layer, const FWidgetStyle&, bool) const override
    {
        const float W = G.GetLocalSize().X, H = G.GetLocalSize().Y;
        TArray<FSlateGradientStop> Side, Base;
        auto Stop = [](TArray<FSlateGradientStop>& List, float X, float Y, float A) {
            List.Emplace(FVector2f(X,Y), Ink(TEXT("030917"), A));
        };
        Stop(Side,0,0,.92f); Stop(Side,.23f*W,0,.7f); Stop(Side,.56f*W,0,0.f);
        Stop(Base,0,0,.64f); Stop(Base,0,.16f*H,0.f); Stop(Base,0,.53f*H,0.f);
        Stop(Base,0,.78f*H,.79f); Stop(Base,0,H,.98f);
        FSlateDrawElement::MakeGradient(Out,Layer,G.ToPaintGeometry(),MoveTemp(Side),Orient_Vertical);
        FSlateDrawElement::MakeGradient(Out,Layer+1,G.ToPaintGeometry(),MoveTemp(Base),Orient_Horizontal);
        return Layer+1;
    }
};

struct FFilm
{
    FString Title, Author, Duration, Cover;
};
struct FPoster
{
    TStrongObjectPtr<UTexture2D> Texture;
    FSlateBrush Brush;
};

class SCinemaLibrary final : public SCompoundWidget
{
public:
    SLATE_BEGIN_ARGS(SCinemaLibrary) {} SLATE_END_ARGS()
    void Construct(const FArguments&)
    {
        const FString Fonts = FPlatformMisc::GetEnvironmentVariable(TEXT("WINDIR")) / TEXT("Fonts");
        auto Face = [&Fonts](const TCHAR* File) {
            FString Path = Fonts / File;
            if (!IFileManager::Get().FileExists(*Path)) Path = FPaths::EngineContentDir()/TEXT("Slate/Fonts/DroidSansFallback.ttf");
            return MakeShared<FCompositeFont>(FName(TEXT("Regular")), Path, EFontHinting::Default, EFontLoadingPolicy::LazyLoad);
        };
        Regular = Face(TEXT("msyh.ttc")); Bold = Face(TEXT("msyhbd.ttc"));
        Style(Glass,Ink(TEXT("102039"),.78f),Ink(TEXT("96DFFF"),.42f),Ink(TEXT("275A79"),.94f),12);
        Style(Primary,Ink(TEXT("81DAFF")),Ink(TEXT("D6FBFF")),Ink(TEXT("C3F4FF")),13);
        Style(Nav,Ink(TEXT("0B152A"),.01f),FLinearColor::Transparent,Ink(TEXT("4AB4F2"),.19f),10);
        Style(Tile,Ink(TEXT("0F2039"),.90f),Ink(TEXT("ADDCFF"),.38f),Ink(TEXT("225073"),.98f),14);
        Style(Chosen,Ink(TEXT("183958"),.96f),Gold,Ink(TEXT("316383")),14);
        ReadLibrary();
        KeyProcessor=MakeShared<FLyraLibraryKeys>(StaticCastSharedRef<SCinemaLibrary>(AsShared()));
        if(!GIsEditor) FSlateApplication::Get().RegisterInputPreProcessor(KeyProcessor,EInputPreProcessorType::PreEngine);
        ChildSlot [ SNew(SOverlay)
            +SOverlay::Slot()[SNew(SLightFall)]
            +SOverlay::Slot()[SNew(SScaleBox).Stretch(EStretch::ScaleToFit).HAlign(HAlign_Center).VAlign(VAlign_Center)
            [SNew(SBox).WidthOverride(1520).HeightOverride(850)
            [SNew(SVerticalBox)
                +SVerticalBox::Slot().AutoHeight().Padding(56,23,56,0)[Header()]
                +SVerticalBox::Slot().FillHeight(1).Padding(72,28,0,0).VAlign(VAlign_Center).HAlign(HAlign_Left)
                [SNew(SBox).WidthOverride(545)[SAssignNew(Feature,SVerticalBox)]]
                +SVerticalBox::Slot().AutoHeight().Padding(64,0,64,34)[Shelf()]
            ]]]
        ];
        Filter(FText::GetEmpty());
    }
    virtual ~SCinemaLibrary() override
    {
        if(KeyProcessor.IsValid() && FSlateApplication::IsInitialized()) FSlateApplication::Get().UnregisterInputPreProcessor(KeyProcessor);
    }

    virtual bool SupportsKeyboardFocus() const override { return true; }
    virtual FReply OnKeyDown(const FGeometry& G, const FKeyEvent& Event) override
    {
        if (Event.GetKey()==EKeys::Escape) return Submit(TEXT("home"));
        if (Event.GetKey()==EKeys::Left || Event.GetKey()==EKeys::Right)
        {
            Step(Event.GetKey()==EKeys::Right ? 1 : -1);
            return FReply::Handled();
        }
        if (Event.GetKey()==EKeys::Enter && Hits.IsValidIndex(Current)) return Submit(TEXT("play"),Hits[Current]);
        return SCompoundWidget::OnKeyDown(G, Event);
    }
    virtual void Tick(const FGeometry& G, double Time, float Delta) override
    {
        SCompoundWidget::Tick(G,Time,Delta);
        if (bReady || Session.IsEmpty() || G.GetLocalSize().X < 1) return;
        if (++Frames < 3) return;
        if (!HasFocusedDescendants()) FSlateApplication::Get().SetKeyboardFocus(AsShared(),EFocusCause::SetDirectly);
        bReady = WriteOnce(TEXT("ready"), TEXT("1"));
        if (!bReady) { UE_LOG(LogTemp,Error,TEXT("Lyra: failed to acknowledge session")); FPlatformMisc::RequestExit(false); }
    }
private:
    friend class FLyraLibraryKeys;
    static constexpr int32 PerPage = 5;
    TSharedPtr<FCompositeFont> Regular, Bold;
    FButtonStyle Glass, Primary, Nav, Tile, Chosen;
    FSlateRoundedBoxBrush SearchBG{Ink(TEXT("0B182D"),.84f),12.f,Ink(TEXT("91DFFF"),.36f),1.f};
    FSlateRoundedBoxBrush BadgeBG{Ink(TEXT("030B16"),.88f),6.f};
    FSlateRoundedBoxBrush Rule{Ink(TEXT("A5DEFF"),.32f),.5f};
    TSharedPtr<SVerticalBox> Feature;
    TSharedPtr<SHorizontalBox> Tiles;
    TSharedPtr<STextBlock> Counter;
    TSharedPtr<FLyraLibraryKeys> KeyProcessor;
    TArray<FFilm> Films;
    TArray<int32> Hits;
    TMap<int32,TSharedPtr<FPoster>> Covers;
    FString Session;
    int32 Current=0, Frames=0;
    bool bReady=false, bSent=false;

    bool HandleLibraryKey(const FKeyEvent& Event)
    {
        if(!GIsEditor && Event.GetKey()==EKeys::Escape) { Submit(TEXT("home")); return true; }
        return false;
    }

    void ReadLibrary()
    {
        if (!FParse::Value(FCommandLine::Get(),TEXT("-LyraSession="),Session)) return;
        FPaths::NormalizeDirectoryName(Session);
        FString Source;
        TSharedPtr<FJsonObject> Root;
        const TArray<TSharedPtr<FJsonValue>>* Items=nullptr;
        if (FPaths::IsRelative(Session) || !FFileHelper::LoadFileToString(Source,*(Session/TEXT("library.json"))) ||
            !FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Source),Root) || !Root.IsValid() ||
            !Root->TryGetArrayField(TEXT("items"),Items))
        {
            UE_LOG(LogTemp,Error,TEXT("Lyra: cannot read library snapshot"));
            Session.Reset(); FPlatformMisc::RequestExit(false); return;
        }
        for (const auto& Value : *Items)
        {
            // Never renumber the snapshot, even when the entry is incomplete.
            FFilm& F = Films.AddDefaulted_GetRef();
            const TSharedPtr<FJsonObject>* Object=nullptr;
            if (Value->TryGetObject(Object))
            {
                (*Object)->TryGetStringField(TEXT("title"),F.Title);
                (*Object)->TryGetStringField(TEXT("author"),F.Author);
                (*Object)->TryGetStringField(TEXT("duration"),F.Duration);
                (*Object)->TryGetStringField(TEXT("cover"),F.Cover);
            }
            if (F.Title.IsEmpty()) F.Title=TEXT("未命名视频");
        }
        UE_LOG(LogTemp,Display,TEXT("Lyra: library ready, %d items"),Films.Num());
    }
    bool WriteOnce(const TCHAR* Name, const FString& Content) const
    {
        const FString File=Session/Name, Temp=File+TEXT(".part");
        return FFileHelper::SaveStringToFile(Content,*Temp,FFileHelper::EEncodingOptions::ForceUTF8WithoutBOM)
            && IFileManager::Get().Move(*File,*Temp,false);
    }
    FReply Submit(const FString& Action,int32 Index=INDEX_NONE)
    {
        if (bSent) return FReply::Handled();
        if (Session.IsEmpty() && Action!=TEXT("home"))
        {
            Counter->SetText(FText::FromString(TEXT("请从璃鸢镜主程序进入影院")));
            return FReply::Handled();
        }
        if (!Session.IsEmpty() && !WriteOnce(TEXT("command.json"),FString::Printf(TEXT("{\"action\":\"%s\",\"index\":%d}"),*Action,Index)))
        {
            Counter->SetText(FText::FromString(TEXT("无法连接播放器，请关闭影院并重试")));
            return FReply::Handled();
        }
        bSent=true;
        UE_LOG(LogTemp,Display,TEXT("Lyra: request %s index %d"),*Action,Index);
        FPlatformMisc::RequestExit(false);
        return FReply::Handled();
    }
    static void Style(FButtonStyle& Target,FLinearColor Fill,FLinearColor Edge,FLinearColor Over,float Radius)
    {
        Target.SetNormal(FSlateRoundedBoxBrush(Fill,Radius,Edge,1.f))
            .SetHovered(FSlateRoundedBoxBrush(Over,Radius,Ice,1.5f))
            .SetPressed(FSlateRoundedBoxBrush(Over,Radius,Gold,2.f))
            .SetNormalPadding(FMargin(0)).SetPressedPadding(FMargin(0,2,0,0));
    }
    FSlateFontInfo Font(float Size,bool Heavy=false,int32 Spacing=0) const
    {
        FSlateFontInfo Info(Heavy?Bold:Regular,Size,FName(TEXT("Regular")));
        Info.LetterSpacing=Spacing;
        return Info;
    }
    TSharedRef<STextBlock> Label(const FString& Text,float Size,FLinearColor Color,bool Heavy=false,int32 Spacing=0) const
    {
        return SNew(STextBlock).Text(FText::FromString(Text)).Font(Font(Size,Heavy,Spacing)).ColorAndOpacity(Color)
            .OverflowPolicy(ETextOverflowPolicy::Ellipsis).Clipping(EWidgetClipping::ClipToBounds);
    }
    TSharedRef<SWidget> Key(const FString& Caption,const FString& Action,const FButtonStyle& Skin,float Width,float Height=44.f,float Size=13.f)
    {
        const bool Accent=&Skin==&Primary;
        return SNew(SBox).WidthOverride(Width).HeightOverride(Height)
        [SNew(SButton).ButtonStyle(&Skin).ContentPadding(0).HAlign(HAlign_Center).VAlign(VAlign_Center)
            .OnClicked_Lambda([this,Action] {
                if (Action==TEXT("next") || Action==TEXT("prev")) { Step(Action==TEXT("next")?1:-1); return FReply::Handled(); }
                if (Action==TEXT("play")) return Hits.IsValidIndex(Current) ? Submit(Action,Hits[Current]) : FReply::Handled();
                return Submit(Action);
            })[Label(Caption,Size,Accent?Night:White,Accent,30)]];
    }
    TSharedRef<SWidget> Header()
    {
        return SNew(SHorizontalBox)
            +SHorizontalBox::Slot().AutoWidth().VAlign(VAlign_Center)[Label(TEXT("✦"),26,Gold)]
            +SHorizontalBox::Slot().AutoWidth().Padding(12,0,14,0).VAlign(VAlign_Center)[Label(TEXT("璃鸢镜"),20,White,true,120)]
            +SHorizontalBox::Slot().AutoWidth().VAlign(VAlign_Center)[Label(TEXT("LYRA  /  CINEMA"),10,Ice,true,170)]
            +SHorizontalBox::Slot().FillWidth(1)[SNew(SSpacer)]
            +SHorizontalBox::Slot().AutoWidth()[Key(TEXT("合集"),TEXT("collections"),Nav,82)]
            +SHorizontalBox::Slot().AutoWidth()[Key(TEXT("下载"),TEXT("download"),Nav,82)]
            +SHorizontalBox::Slot().AutoWidth()[Key(TEXT("扩展"),TEXT("extensions"),Nav,82)]
            +SHorizontalBox::Slot().AutoWidth().Padding(22,0,14,0)
            [SNew(SBox).WidthOverride(290).HeightOverride(44)
             [SNew(SBorder).BorderImage(&SearchBG).Padding(FMargin(14,0)).VAlign(VAlign_Center)
              [SNew(SEditableTextBox).HintText(FText::FromString(TEXT("搜索片名或作者"))).Font(Font(12)).BackgroundColor(FLinearColor::Transparent)
                .ForegroundColor(White).FocusedForegroundColor(White).OnTextChanged(this,&SCinemaLibrary::Filter)]]]
            +SHorizontalBox::Slot().AutoWidth()[Key(TEXT("返回经典界面"),TEXT("home"),Glass,154)];
    }
    TSharedRef<SWidget> Shelf()
    {
        return SNew(SVerticalBox)
            +SVerticalBox::Slot().AutoHeight().Padding(0,0,0,14)
            [SNew(SHorizontalBox)
             +SHorizontalBox::Slot().AutoWidth().VAlign(VAlign_Center)[Label(TEXT("我的片库"),17,White,true,45)]
             +SHorizontalBox::Slot().AutoWidth().VAlign(VAlign_Center).Padding(18,0)[SAssignNew(Counter,STextBlock).Font(Font(12)).ColorAndOpacity(Silver)]
             +SHorizontalBox::Slot().FillWidth(1).VAlign(VAlign_Center).Padding(12,0,22,0)[SNew(SBox).HeightOverride(1)[SNew(SImage).Image(&Rule)]]
             +SHorizontalBox::Slot().AutoWidth()[Key(TEXT("添加视频  ＋"),TEXT("add"),Nav,124,38,12)]
             +SHorizontalBox::Slot().AutoWidth().Padding(10,0)[Key(TEXT("〈"),TEXT("prev"),Glass,46,38,14)]
             +SHorizontalBox::Slot().AutoWidth()[Key(TEXT("〉"),TEXT("next"),Glass,46,38,14)]]
            +SVerticalBox::Slot().AutoHeight()[SNew(SBox).HeightOverride(188)[SAssignNew(Tiles,SHorizontalBox)]];
    }
    void Filter(const FText& Query)
    {
        if (!Tiles.IsValid()) return;
        const FString Q=Query.ToString().TrimStartAndEnd();
        Hits.Reset(); Current=0;
        for (int32 I=0;I<Films.Num();++I)
            if (Q.IsEmpty() || Films[I].Title.Contains(Q) || Films[I].Author.Contains(Q)) Hits.Add(I);
        Refresh();
    }
    void Step(int32 Direction)
    {
        if (Hits.Num()<2) return;
        Current=(Current+Hits.Num()+Direction)%Hits.Num();
        Refresh();
    }
    TSharedRef<SWidget> Poster(int32 Index)
    {
        const FString& Path=Films[Index].Cover;
        if (!Covers.Contains(Index))
        {
            TSharedPtr<FPoster> P=MakeShared<FPoster>();
            const int64 Bytes=Path.IsEmpty() || FPaths::IsRelative(Path) || Path.StartsWith(TEXT("\\\\")) ? -1 : IFileManager::Get().FileSize(*Path);
            if (Bytes>0 && Bytes<=8*1024*1024)
            {
                if (UTexture2D* T=FImageUtils::ImportFileAsTexture2D(Path))
                {
                    P->Texture.Reset(T); P->Brush.SetResourceObject(T);
                    P->Brush.DrawAs=ESlateBrushDrawType::Image;
                    P->Brush.ImageSize=FVector2f(float(T->GetSizeX()),float(T->GetSizeY()));
                }
            }
            Covers.Add(Index,P);
        }
        const auto& P=Covers.FindChecked(Index);
        if (P->Texture.IsValid())
            return SNew(SScaleBox).Stretch(EStretch::ScaleToFill).Clipping(EWidgetClipping::ClipToBounds)[SNew(SImage).Image(&P->Brush)];
        return SNew(SBox).HAlign(HAlign_Center).VAlign(VAlign_Center)[Label(FString::Printf(TEXT("◇   %02d"),Index+1),25,Ice,true,85)];
    }
    void Refresh()
    {
        Feature->ClearChildren(); Tiles->ClearChildren();
        const bool Selected=Hits.IsValidIndex(Current);
        const FFilm* F=Selected ? &Films[Hits[Current]] : nullptr;
        const FString Heading=F ? F->Title : (Films.IsEmpty()?TEXT("星穹放映厅"):TEXT("没有匹配的视频"));
        const FString Meta=F ? F->Author+TEXT("     /     ")+F->Duration : (Films.IsEmpty()?TEXT("打开本地视频，或将喜欢的影片加入片库。"):TEXT("换个关键词，或清空搜索查看全部影片。"));
        Feature->AddSlot().AutoHeight()[Label(TEXT("◆    S T E L L A R     T H E A T R E     /     01"),11,Gold,true,55)];
        Feature->AddSlot().AutoHeight().Padding(0,18,0,14)
            [SNew(SBox).MaxDesiredHeight(148.f).Clipping(EWidgetClipping::ClipToBounds)
             [SNew(STextBlock).Text(FText::FromString(Heading)).Font(Font(F ? (Heading.Len()>24 ? 26.f : 32.f) : 42.f,true,F?10:80))
              .WrapTextAt(534).ColorAndOpacity(White).ShadowColorAndOpacity(Ink(TEXT("020510"),.7f)).ShadowOffset(FVector2D(1,2))
              .ToolTipText(FText::FromString(Heading))]];
        Feature->AddSlot().AutoHeight()[Label(Meta,14,Silver)];
        Feature->AddSlot().AutoHeight().Padding(0,32,0,0)
            [SNew(SHorizontalBox)
             +SHorizontalBox::Slot().AutoWidth()[Key(F?TEXT("▶   立即播放"):TEXT("▶   打开视频"),F?TEXT("play"):TEXT("open"),Primary,178,55,15)]
             +SHorizontalBox::Slot().AutoWidth().Padding(14,0,0,0)[Key(F?TEXT("打开本地视频"):TEXT("＋   添加到片库"),F?TEXT("open"):TEXT("add"),Glass,165,55)]];
        Counter->SetText(FText::FromString(FString::Printf(TEXT("%02d   /   %02d"),Selected?Current+1:0,Hits.Num())));
        const int32 First=Current/PerPage*PerPage, Last=FMath::Min(First+PerPage,Hits.Num());
        for (auto It=Covers.CreateIterator();It;++It)
        {
            bool Keep=false;
            for (int32 J=First;J<Last;++J) Keep|=(Hits[J]==It.Key());
            if (!Keep) It.RemoveCurrent();
        }
        if (!Selected)
        {
            Tiles->AddSlot().FillWidth(1)[SNew(SBorder).BorderImage(&SearchBG).Padding(34,24)
                [SNew(SVerticalBox)
                 +SVerticalBox::Slot().AutoHeight()[Label(Films.IsEmpty()?TEXT("还没有收藏影片"):TEXT("未找到影片"),18,White,true)]
                 +SVerticalBox::Slot().AutoHeight().Padding(0,9,0,18)[Label(Films.IsEmpty()?TEXT("添加后，影片会在这里按片库顺序排列。"):TEXT("搜索会同时匹配视频标题和作者。"),13,Silver)]
                 +SVerticalBox::Slot().AutoHeight().HAlign(HAlign_Left)[Key(TEXT("前往下载中心   →"),TEXT("download"),Glass,190)]]];
            return;
        }
        for (int32 J=First;J<Last;++J)
        {
            const int32 Id=Hits[J]; const FFilm& Film=Films[Id];
            Tiles->AddSlot().AutoWidth().Padding(0,0,16,0)
            [SNew(SBox).WidthOverride(265)
             [SNew(SButton).ButtonStyle(J==Current?&Chosen:&Tile).ContentPadding(7)
              .ToolTipText(FText::FromString(Film.Title+TEXT("  ·  点击选中，选中后再点击播放")))
              .OnClicked_Lambda([this,J,Id]{
                 if (Current==J) return Submit(TEXT("play"),Id);
                 Current=J; Refresh(); return FReply::Handled();
              })
              [SNew(SVerticalBox)
               +SVerticalBox::Slot().FillHeight(1)[SNew(SOverlay)
                +SOverlay::Slot()[Poster(Id)]
                +SOverlay::Slot().HAlign(HAlign_Right).VAlign(VAlign_Bottom).Padding(8)
                 [SNew(SBorder).BorderImage(&BadgeBG).Padding(7,3)[Label(Film.Duration,10,White,true)]]]
               +SVerticalBox::Slot().AutoHeight().Padding(6,9,6,4)[Label(Film.Title,12,J==Current?Gold:White,true)]]]];
        }
    }
};

bool FLyraLibraryKeys::HandleKeyDownEvent(FSlateApplication&,const FKeyEvent& Event)
{
    if(TSharedPtr<SCinemaLibrary> Pinned=Owner.Pin()) return Pinned->HandleLibraryKey(Event);
    return false;
}
}

void InstallLyraLibrary(UWorld* World)
{
    if (!World || !World->GetGameViewport()) return;
    const auto Library=SNew(LyraLibrary::SCinemaLibrary);
    World->GetGameViewport()->AddViewportWidgetContent(Library,100);
    FSlateApplication::Get().SetKeyboardFocus(Library,EFocusCause::SetDirectly);
}
