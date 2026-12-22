#include "Modules/ModuleManager.h"

#if PLATFORM_WINDOWS && !WITH_EDITOR
#include "CoreMinimal.h"
#include "Misc/CommandLine.h"
#include "Misc/CoreDelegates.h"
#include "Misc/DelayedAutoRegister.h"
#include "Misc/Parse.h"
#include "Windows/WindowsHWrapper.h"
#include <CommCtrl.h>

namespace LyraBackground
{
    // UE shows its game window before BeginPlay. Reject activation on our own
    // game thread only; never register a desktop-wide or cross-process hook.
    static HHOOK ActivationGuard = nullptr;
    static HHOOK StyleGuard = nullptr;
    static bool IsRenderWindow(HWND Window)
    {
        WCHAR Name[64] = {};
        return ::GetClassNameW(Window, Name, UE_ARRAY_COUNT(Name)) &&
            FCString::Stricmp(Name, TEXT("UnrealWindow")) == 0;
    }

    static DWORD BackgroundStyle(DWORD Style)
    {
        return (Style & ~WS_EX_APPWINDOW) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
    }

    // WGC needs a real, non-minimized source. Keep this process's own render
    // window outside the virtual desktop, even before the host finds its HWND.
    static LRESULT CALLBACK ParkRenderer(HWND Window, UINT Msg, WPARAM W, LPARAM L, UINT_PTR Id, DWORD_PTR)
    {
        if (Msg == WM_NCDESTROY) ::RemoveWindowSubclass(Window, ParkRenderer, Id);
        const LRESULT Result = ::DefSubclassProc(Window, Msg, W, L);
        if (Msg == WM_WINDOWPOSCHANGING)
        {
            auto& Position = *reinterpret_cast<WINDOWPOS*>(L);
            RECT Rect = {};
            ::GetWindowRect(Window, &Rect);
            const int Width = (Position.flags & SWP_NOSIZE) ? Rect.right - Rect.left : Position.cx;
            Position.x = ::GetSystemMetrics(SM_XVIRTUALSCREEN) - FMath::Max(Width, 1) - 64;
            Position.y = ::GetSystemMetrics(SM_YVIRTUALSCREEN);
            Position.flags = (Position.flags & ~SWP_NOMOVE) | SWP_NOACTIVATE;
            if (!(Position.flags & SWP_NOZORDER)) Position.hwndInsertAfter = HWND_BOTTOM;
        }
        return Result;
    }

    // Changing CREATESTRUCT::dwExStyle in HCBT_CREATEWND does not set the
    // actual extended style. Apply it to our HWND before its first ShowWindow.
    static LRESULT CALLBACK OnWindowMessage(int Code, WPARAM Param, LPARAM Data)
    {
        if (Code == HC_ACTION)
        {
            const auto& Msg = *reinterpret_cast<const CWPSTRUCT*>(Data);
            if ((Msg.message == WM_CREATE || (Msg.message == WM_SHOWWINDOW && Msg.wParam)) &&
                IsRenderWindow(Msg.hwnd) && !(::GetWindowLongW(Msg.hwnd, GWL_STYLE) & WS_CHILD))
            {
                if (Msg.message == WM_CREATE && !::SetWindowSubclass(Msg.hwnd, ParkRenderer, 1, 0))
                {
                    UE_LOG(LogTemp, Error, TEXT("Lyra: cannot park capture window"));
                    FPlatformMisc::RequestExit(false);
                }
                const DWORD Old = static_cast<DWORD>(::GetWindowLongW(Msg.hwnd, GWL_EXSTYLE));
                const DWORD Desired = BackgroundStyle(Old);
                if (Old != Desired)
                {
                    ::SetWindowLongW(Msg.hwnd, GWL_EXSTYLE, static_cast<LONG>(Desired));
                    if (static_cast<DWORD>(::GetWindowLongW(Msg.hwnd, GWL_EXSTYLE)) != Desired)
                    {
                        UE_LOG(LogTemp, Error, TEXT("Lyra: cannot set capture window style"));
                        FPlatformMisc::RequestExit(false);
                    }
                }
            }
        }
        return ::CallNextHookEx(StyleGuard, Code, Param, Data);
    }

    static LRESULT CALLBACK OnWindowEvent(int Code, WPARAM Param, LPARAM Data)
    {
        if (Code == HCBT_CREATEWND && IsRenderWindow(reinterpret_cast<HWND>(Param)))
        {
            auto* Create = reinterpret_cast<CBT_CREATEWNDW*>(Data)->lpcs;
            if (!(Create->style & WS_CHILD))
            {
                Create->x = ::GetSystemMetrics(SM_XVIRTUALSCREEN) - FMath::Max(Create->cx, 1) - 64;
                Create->y = ::GetSystemMetrics(SM_YVIRTUALSCREEN);
            }
        }
        if ((Code == HCBT_ACTIVATE || Code == HCBT_SETFOCUS) && IsRenderWindow(reinterpret_cast<HWND>(Param))) return 1;
        return ::CallNextHookEx(ActivationGuard, Code, Param, Data);
    }

    static FDelayedAutoRegisterHelper BeforeWindow(EDelayedRegisterRunPhase::FileSystemReady, []()
    {
        if (!FParse::Param(FCommandLine::Get(), TEXT("LyraBackground"))) return;
        // Set only this process's launch options, not the user's saved settings.
        FCommandLine::Append(TEXT(" -windowed -nosound -nosplash -noscreenmessages -ini:Game:[/Script/EngineSettings.GeneralProjectSettings]:bUseBorderlessWindow=True"));
        ActivationGuard = ::SetWindowsHookExW(WH_CBT, OnWindowEvent, nullptr, ::GetCurrentThreadId());
        StyleGuard = ::SetWindowsHookExW(WH_CALLWNDPROC, OnWindowMessage, nullptr, ::GetCurrentThreadId());
        if (!ActivationGuard || !StyleGuard)
        {
            UE_LOG(LogTemp, Error, TEXT("Lyra: could not guard background activation (%lu)"), ::GetLastError());
            if (StyleGuard) ::UnhookWindowsHookEx(StyleGuard);
            if (ActivationGuard) ::UnhookWindowsHookEx(ActivationGuard);
            FPlatformMisc::RequestExit(false);
            return;
        }
        FCoreDelegates::OnPreExit.AddLambda([]()
        {
            ::UnhookWindowsHookEx(StyleGuard);
            StyleGuard = nullptr;
            ::UnhookWindowsHookEx(ActivationGuard);
            ActivationGuard = nullptr;
        });
    });
}
#endif

IMPLEMENT_PRIMARY_GAME_MODULE(FDefaultGameModuleImpl, LyraCinema, "LyraCinema");
