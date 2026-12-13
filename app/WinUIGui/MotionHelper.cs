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
/// 琉璃星镜 · GPU 合成层物理动效引擎（纯 WinUI 3 Composition API，零外部依赖）。
/// </summary>
internal static class MotionHelper
{
    private static readonly SolidColorBrush HoverGlowBrush = new(Color.FromArgb(0x88, 0x7C, 0xD6, 0xFF));
    private static readonly SolidColorBrush DefaultCardBorderBrush = new(Color.FromArgb(0x28, 0xA9, 0xD7, 0xFF));

    /// <summary>切页过渡：从下方 16px 伴随淡入轻盈浮现（约 240ms）。</summary>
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
            slide.InsertKeyFrame(0f, new Vector3(0f, 16f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(240);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(200);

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
            spring.DampingRatio = 0.72f;
            spring.Period = TimeSpan.FromMilliseconds(58);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>分段滑块（如扩展中心全部/已安装/可安装）水平弹性滑行。</summary>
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
            spring.DampingRatio = 0.76f;
            spring.Period = TimeSpan.FromMilliseconds(52);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>卡片悬停微距抬升 + 封面微放大 + 边缘微光（纯 GPU 合成层，不触发重排）。</summary>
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
            lift.FinalValue = hovered ? new Vector3(0f, -5f, 0f) : Vector3.Zero;
            lift.DampingRatio = 0.72f;
            lift.Period = TimeSpan.FromMilliseconds(54);
            visual.StartAnimation("Translation", lift);

            if (zoomTarget != null)
            {
                var zVis = ElementCompositionPreview.GetElementVisual(zoomTarget);
                float cx = (float)(zoomTarget.ActualWidth * 0.5);
                float cy = (float)(zoomTarget.ActualHeight * 0.5);
                if (cx > 0 && cy > 0) zVis.CenterPoint = new Vector3(cx, cy, 0f);

                var scale = comp.CreateSpringVector3Animation();
                scale.Target = "Scale";
                scale.FinalValue = hovered ? new Vector3(1.045f, 1.045f, 1f) : Vector3.One;
                scale.DampingRatio = 0.80f;
                scale.Period = TimeSpan.FromMilliseconds(60);
                zVis.StartAnimation("Scale", scale);
            }

            if (glowBorder != null)
            {
                glowBorder.BorderBrush = hovered ? HoverGlowBrush : (idleBorder ?? DefaultCardBorderBrush);
            }
        }
        catch { }
    }

    /// <summary>给按钮挂上弹性按压反馈（0.955x 缩进 + 弹簧回弹）。</summary>
    public static void AttachButtonSpring(ButtonBase? btn)
    {
        if (btn == null) return;
        btn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 0.955f, 0.78f, 38);
        }), true);
        btn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.62f, 48);
        }), true);
        btn.PointerExited += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.70f, 48);
        };
        btn.PointerCaptureLost += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.70f, 48);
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

    /// <summary>单张卡片错峰波浪入场（仅对首屏前 16 张生效）。</summary>
    public static void AnimateCardEntrance(UIElement? item, int index)
    {
        if (item == null || index < 0 || index >= 16) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(item, true);
            var visual = ElementCompositionPreview.GetElementVisual(item);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
            var delay = TimeSpan.FromMilliseconds(index * 22);

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 20f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(280);
            slide.DelayTime = delay;
            slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(240);
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Translation", slide);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>底层双极光光晕慢节奏呼吸浮动（纯 GPU，几乎零开销）。</summary>
    public static void StartAuroraBreathing(UIElement? orb1, UIElement? orb2)
    {
        StartSingleOrb(orb1, dx: 42f, dy: 26f, minOp: 0.72f, maxOp: 1.0f, seconds: 14);
        StartSingleOrb(orb2, dx: -36f, dy: -28f, minOp: 0.68f, maxOp: 1.0f, seconds: 18);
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
