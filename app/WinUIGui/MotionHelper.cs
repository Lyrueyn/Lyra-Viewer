using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Numerics;
using Windows.UI;

namespace WinUIGui;

/// <summary>
/// 琉璃星镜 · 光棱极光 GPU 合成层动效引擎（纯 WinUI 3 Composition API，零外部依赖）。
/// </summary>
internal static class MotionHelper
{
    private static readonly LinearGradientBrush HoverPrismBorderBrush = CreateHoverPrismBrush();
    private static readonly SolidColorBrush DefaultCardBorderBrush = new(Color.FromArgb(0x52, 0x8A, 0xE2, 0xFF));

    private static LinearGradientBrush CreateHoverPrismBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xEE, 0x7E, 0xEC, 0xFF), Offset = 0.0 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xDD, 0x9E, 0xA8, 0xFF), Offset = 0.52 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xEE, 0xF0, 0x93, 0xFB), Offset = 1.0 });
        return b;
    }

    /// <summary>切页过渡：从下方 18px 伴随微缩放与淡入华丽浮现。</summary>
    public static void AnimatePageEnter(UIElement? element)
    {
        if (element == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 18f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(260);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(220);

            visual.StartAnimation("Translation", slide);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>侧栏天依蓝光柱物理弹簧滑行到指定 Y 坐标。</summary>
    public static void AnimateIndicatorY(UIElement? indicator, float targetY, bool instant = false)
    {
        if (indicator == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(indicator, true);
            var visual = ElementCompositionPreview.GetElementVisual(indicator);
            var comp = visual.Compositor;
            if (instant)
            {
                visual.Properties.InsertVector3("Translation", new Vector3(0f, targetY, 0f));
                return;
            }
            var spring = comp.CreateSpringVector3Animation();
            spring.Target = "Translation";
            spring.FinalValue = new Vector3(0f, targetY, 0f);
            spring.DampingRatio = 0.66f;
            spring.Period = TimeSpan.FromMilliseconds(54);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>分段滑块水平弹性滑行。</summary>
    public static void AnimateSegmentX(FrameworkElement? pill, float targetX, double targetWidth, bool instant = false)
    {
        if (pill == null) return;
        try
        {
            if (targetWidth > 0) pill.Width = targetWidth;
            ElementCompositionPreview.SetIsTranslationEnabled(pill, true);
            var visual = ElementCompositionPreview.GetElementVisual(pill);
            var comp = visual.Compositor;
            if (instant)
            {
                visual.Properties.InsertVector3("Translation", new Vector3(targetX, 0f, 0f));
                return;
            }
            var spring = comp.CreateSpringVector3Animation();
            spring.Target = "Translation";
            spring.FinalValue = new Vector3(targetX, 0f, 0f);
            spring.DampingRatio = 0.72f;
            spring.Period = TimeSpan.FromMilliseconds(50);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>卡片悬停微距抬升（-6px）+ 封面微放大（1.05x）+ 虹彩流光描边。</summary>
    public static void SetCardHoverState(FrameworkElement? card, FrameworkElement? zoomTarget, Border? glowBorder, bool hovered, Brush? idleBorder = null)
    {
        if (card == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(card, true);
            var visual = ElementCompositionPreview.GetElementVisual(card);
            var comp = visual.Compositor;

            var lift = comp.CreateSpringVector3Animation();
            lift.Target = "Translation";
            lift.FinalValue = hovered ? new Vector3(0f, -6f, 0f) : Vector3.Zero;
            lift.DampingRatio = 0.68f;
            lift.Period = TimeSpan.FromMilliseconds(52);
            visual.StartAnimation("Translation", lift);

            if (zoomTarget != null)
            {
                var zVis = ElementCompositionPreview.GetElementVisual(zoomTarget);
                float cx = (float)(zoomTarget.ActualWidth * 0.5);
                float cy = (float)(zoomTarget.ActualHeight * 0.5);
                if (cx > 0 && cy > 0) zVis.CenterPoint = new Vector3(cx, cy, 0f);

                var scale = comp.CreateSpringVector3Animation();
                scale.Target = "Scale";
                scale.FinalValue = hovered ? new Vector3(1.052f, 1.052f, 1f) : Vector3.One;
                scale.DampingRatio = 0.76f;
                scale.Period = TimeSpan.FromMilliseconds(56);
                zVis.StartAnimation("Scale", scale);
            }

            if (glowBorder != null)
            {
                glowBorder.BorderBrush = hovered ? HoverPrismBorderBrush : (idleBorder ?? DefaultCardBorderBrush);
            }
        }
        catch { }
    }

    /// <summary>按钮悬停微亮放大 + 按下弹性缩进回弹。</summary>
    public static void AttachButtonSpring(ButtonBase? btn)
    {
        if (btn == null) return;
        btn.PointerEntered += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1.03f, 0.72f, 44);
        };
        btn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 0.95f, 0.76f, 36);
        }), true);
        btn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1.02f, 0.60f, 46);
        }), true);
        btn.PointerExited += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.68f, 48);
        };
        btn.PointerCaptureLost += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.68f, 48);
        };
    }

    public static void AnimateScale(FrameworkElement fe, float targetScale, float damping = 0.72f, int periodMs = 50)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            float cx = (float)(fe.ActualWidth * 0.5);
            float cy = (float)(fe.ActualHeight * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.Target = "Scale";
            spring.FinalValue = new Vector3(targetScale, targetScale, 1f);
            spring.DampingRatio = damping;
            spring.Period = TimeSpan.FromMilliseconds(periodMs);
            visual.StartAnimation("Scale", spring);
        }
        catch { }
    }

    /// <summary>单张卡片错峰波浪入场（首屏前 16 张）。</summary>
    public static void AnimateCardEntrance(UIElement? item, int index)
    {
        if (item == null || index < 0 || index >= 16) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(item, true);
            var visual = ElementCompositionPreview.GetElementVisual(item);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
            var delay = TimeSpan.FromMilliseconds(index * 24);

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 22f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(300);
            slide.DelayTime = delay;
            slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(260);
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Translation", slide);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>光棱流光横扫动画：每 6 秒有一道柔和的玻璃折射高光掠过页头。</summary>
    public static void StartShimmerSweep(FrameworkElement? sheen, float startX = -320f, float endX = 1680f, int seconds = 7)
    {
        if (sheen == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(sheen, true);
            var visual = ElementCompositionPreview.GetElementVisual(sheen);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f));

            var sweep = comp.CreateVector3KeyFrameAnimation();
            sweep.InsertKeyFrame(0f, new Vector3(startX, 0f, 0f));
            sweep.InsertKeyFrame(0.32f, new Vector3(endX, 0f, 0f), ease);
            sweep.InsertKeyFrame(1f, new Vector3(endX, 0f, 0f));
            sweep.Duration = TimeSpan.FromSeconds(seconds);
            sweep.IterationBehavior = AnimationIterationBehavior.Forever;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(0.08f, 0.9f);
            fade.InsertKeyFrame(0.26f, 0.9f);
            fade.InsertKeyFrame(0.34f, 0f);
            fade.InsertKeyFrame(1f, 0f);
            fade.Duration = TimeSpan.FromSeconds(seconds);
            fade.IterationBehavior = AnimationIterationBehavior.Forever;

            visual.StartAnimation("Translation", sweep);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>徽章/光环柔和呼吸脉冲。</summary>
    public static void StartGlowPulse(UIElement? glow, float minOp = 0.55f, float maxOp = 1.0f, int seconds = 4)
    {
        if (glow == null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(glow);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0.05f), new Vector2(0.55f, 0.95f));
            var pulse = comp.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0f, minOp);
            pulse.InsertKeyFrame(0.5f, maxOp, ease);
            pulse.InsertKeyFrame(1f, minOp, ease);
            pulse.Duration = TimeSpan.FromSeconds(seconds);
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", pulse);
        }
        catch { }
    }

    /// <summary>菱形星芒/装饰星环极慢自转。</summary>
    public static void StartSlowSpin(FrameworkElement? ornament, int seconds = 28)
    {
        if (ornament == null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(ornament);
            float cx = (float)(ornament.ActualWidth > 0 ? ornament.ActualWidth * 0.5 : ornament.Width * 0.5);
            float cy = (float)(ornament.ActualHeight > 0 ? ornament.ActualHeight * 0.5 : ornament.Height * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            var comp = visual.Compositor;
            var linear = comp.CreateLinearEasingFunction();
            var spin = comp.CreateScalarKeyFrameAnimation();
            spin.InsertKeyFrame(0f, 0f);
            spin.InsertKeyFrame(1f, 360f, linear);
            spin.Duration = TimeSpan.FromSeconds(seconds);
            spin.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("RotationAngleInDegrees", spin);
        }
        catch { }
    }

    /// <summary>多层星云极光慢节奏飘逸浮动（4 层彩色光晕，明快华丽不沉重）。</summary>
    public static void StartAuroraBreathing(UIElement? orb1, UIElement? orb2, UIElement? orb3 = null, UIElement? orb4 = null)
    {
        StartSingleOrb(orb1, dx: 56f, dy: 34f, minOp: 0.78f, maxOp: 1.0f, seconds: 12);
        StartSingleOrb(orb2, dx: -48f, dy: -36f, minOp: 0.74f, maxOp: 1.0f, seconds: 15);
        StartSingleOrb(orb3, dx: -38f, dy: 42f, minOp: 0.65f, maxOp: 0.96f, seconds: 17);
        StartSingleOrb(orb4, dx: 40f, dy: -28f, minOp: 0.60f, maxOp: 0.92f, seconds: 19);
    }

    private static void StartSingleOrb(UIElement? orb, float dx, float dy, float minOp, float maxOp, int seconds)
    {
        if (orb == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(orb, true);
            var visual = ElementCompositionPreview.GetElementVisual(orb);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0.05f), new Vector2(0.55f, 0.95f));

            var drift = comp.CreateVector3KeyFrameAnimation();
            drift.InsertKeyFrame(0f, Vector3.Zero);
            drift.InsertKeyFrame(0.5f, new Vector3(dx, dy, 0f), ease);
            drift.InsertKeyFrame(1f, Vector3.Zero, ease);
            drift.Duration = TimeSpan.FromSeconds(seconds);
            drift.IterationBehavior = AnimationIterationBehavior.Forever;

            var pulse = comp.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0f, minOp);
            pulse.InsertKeyFrame(0.5f, maxOp, ease);
            pulse.InsertKeyFrame(1f, minOp, ease);
            pulse.Duration = TimeSpan.FromSeconds(seconds);
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;

            visual.StartAnimation("Translation", drift);
            visual.StartAnimation("Opacity", pulse);
        }
        catch { }
    }
}
