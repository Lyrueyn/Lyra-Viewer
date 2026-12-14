using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WinUIGui;

/// <summary>
/// 琉璃星镜 v2.10 · 立体光影与零溢出 GPU 合成动效引擎（纯 WinUI 3 Composition API）。
/// 特性：
/// - 精确圆角几何裁剪（CompositionGeometricClip）：封面放大永不溢出圆角边框
/// - 真实 GPU 悬停投影与立体抬升（Spring + DropShadow）
/// - 卡片操作按钮与中心播放徽章同步弹性淡入
/// - 自动尊重系统“显示动画”无障碍开关
/// </summary>
internal static class MotionHelper
{
    private static readonly UISettings UiSettings = new();
    private static readonly LinearGradientBrush HoverPrismBorderBrush = CreateHoverPrismBrush();
    private static readonly SolidColorBrush DefaultCardBorderBrush = new(Color.FromArgb(0x52, 0x8A, 0xE2, 0xFF));
    private static readonly ConditionalWeakTable<FrameworkElement, ClipState> ClipTable = new();
    private static readonly ConditionalWeakTable<FrameworkElement, ShadowState> ShadowTable = new();

    public static bool AnimationsEnabled
    {
        get { try { return UiSettings.AnimationsEnabled; } catch { return true; } }
    }

    private sealed class ClipState
    {
        public CompositionRoundedRectangleGeometry? Geometry;
        public float Radius;
        public bool Hooked;
    }

    private sealed class ShadowState
    {
        public DropShadow? Shadow;
        public SpriteVisual? Visual;
        public bool Hooked;
    }

    private static LinearGradientBrush CreateHoverPrismBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0x86, 0xF2, 0xFF), Offset = 0.0 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xEE, 0x9C, 0xAA, 0xFF), Offset = 0.52 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0xF2, 0x96, 0xFF), Offset = 1.0 });
        return b;
    }

    /// <summary>
    /// 给封面外框挂上精确的 GPU 圆角几何裁剪（跟随尺寸变化），彻底杜绝封面放大时冲出边框。
    /// </summary>
    public static void EnsureRoundedClip(FrameworkElement? clipHost, float cornerRadius)
    {
        if (clipHost == null) return;
        try
        {
            var state = ClipTable.GetOrCreateValue(clipHost);
            state.Radius = cornerRadius;
            ApplyRoundedClipSize(clipHost, state);
            if (!state.Hooked)
            {
                state.Hooked = true;
                clipHost.SizeChanged += (s, _) =>
                {
                    if (s is FrameworkElement fe && ClipTable.TryGetValue(fe, out var st))
                        ApplyRoundedClipSize(fe, st);
                };
            }
        }
        catch { }
    }

    private static void ApplyRoundedClipSize(FrameworkElement clipHost, ClipState state)
    {
        float w = (float)clipHost.ActualWidth;
        float h = (float)clipHost.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var visual = ElementCompositionPreview.GetElementVisual(clipHost);
        var comp = visual.Compositor;
        if (state.Geometry == null)
        {
            state.Geometry = comp.CreateRoundedRectangleGeometry();
            visual.Clip = comp.CreateGeometricClip(state.Geometry);
        }
        state.Geometry.Size = new Vector2(w, h);
        state.Geometry.CornerRadius = new Vector2(state.Radius, state.Radius);
    }

    /// <summary>
    /// 给卡片或悬浮壳层挂上真实的 GPU DropShadow（悬停时可动态扩散、染色，拉出真实 Z 轴纵深）。
    /// </summary>
    public static void EnsureCardShadow(FrameworkElement? shadowHost, bool hovered = false)
    {
        if (shadowHost == null) return;
        try
        {
            var state = ShadowTable.GetOrCreateValue(shadowHost);
            if (state.Shadow == null)
            {
                var hostVisual = ElementCompositionPreview.GetElementVisual(shadowHost);
                var comp = hostVisual.Compositor;
                var shadow = comp.CreateDropShadow();
                shadow.Color = Color.FromArgb(0xAA, 0x02, 0x07, 0x16);
                shadow.BlurRadius = 18f;
                shadow.Offset = new Vector3(0f, 7f, 0f);
                shadow.Opacity = 0.65f;

                var sprite = comp.CreateSpriteVisual();
                sprite.Shadow = shadow;
                ElementCompositionPreview.SetElementChildVisual(shadowHost, sprite);

                state.Shadow = shadow;
                state.Visual = sprite;
                UpdateShadowSize(shadowHost, state);
                if (!state.Hooked)
                {
                    state.Hooked = true;
                    shadowHost.SizeChanged += (s, _) =>
                    {
                        if (s is FrameworkElement fe && ShadowTable.TryGetValue(fe, out var st))
                            UpdateShadowSize(fe, st);
                    };
                }
            }
            AnimateShadowState(state, hovered);
        }
        catch { }
    }

    private static void UpdateShadowSize(FrameworkElement host, ShadowState state)
    {
        if (state.Visual == null) return;
        float w = (float)host.ActualWidth;
        float h = (float)host.ActualHeight;
        if (w > 0 && h > 0) state.Visual.Size = new Vector2(w, h);
    }

    private static void AnimateShadowState(ShadowState state, bool hovered)
    {
        if (state.Shadow == null) return;
        var shadow = state.Shadow;
        if (!AnimationsEnabled)
        {
            shadow.BlurRadius = hovered ? 32f : 18f;
            shadow.Offset = hovered ? new Vector3(0f, 12f, 0f) : new Vector3(0f, 7f, 0f);
            shadow.Opacity = hovered ? 0.92f : 0.62f;
            shadow.Color = hovered ? Color.FromArgb(0xB8, 0x18, 0x4E, 0x90) : Color.FromArgb(0xAA, 0x02, 0x07, 0x16);
            return;
        }
        var comp = shadow.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        var dur = TimeSpan.FromMilliseconds(220);

        var blur = comp.CreateScalarKeyFrameAnimation();
        blur.InsertKeyFrame(1f, hovered ? 32f : 18f, ease);
        blur.Duration = dur;

        var offset = comp.CreateVector3KeyFrameAnimation();
        offset.InsertKeyFrame(1f, hovered ? new Vector3(0f, 12f, 0f) : new Vector3(0f, 7f, 0f), ease);
        offset.Duration = dur;

        var op = comp.CreateScalarKeyFrameAnimation();
        op.InsertKeyFrame(1f, hovered ? 0.92f : 0.62f, ease);
        op.Duration = dur;

        shadow.Color = hovered ? Color.FromArgb(0xB0, 0x14, 0x44, 0x82) : Color.FromArgb(0xAA, 0x02, 0x07, 0x16);
        shadow.StartAnimation("BlurRadius", blur);
        shadow.StartAnimation("Offset", offset);
        shadow.StartAnimation("Opacity", op);
    }

    /// <summary>切页过渡：平滑淡入 + 轻盈上浮 14px。</summary>
    public static void AnimatePageEnter(UIElement? element)
    {
        if (element == null || !AnimationsEnabled) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 14f, 0f));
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

    /// <summary>侧栏虹彩光柱物理弹簧滑行到指定 Y 坐标。</summary>
    public static void AnimateIndicatorY(UIElement? indicator, float targetY, bool instant = false)
    {
        if (indicator == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(indicator, true);
            var visual = ElementCompositionPreview.GetElementVisual(indicator);
            var comp = visual.Compositor;
            if (instant || !AnimationsEnabled)
            {
                visual.Properties.InsertVector3("Translation", new Vector3(0f, targetY, 0f));
                return;
            }
            var spring = comp.CreateSpringVector3Animation();
            spring.Target = "Translation";
            spring.FinalValue = new Vector3(0f, targetY, 0f);
            spring.DampingRatio = 0.68f;
            spring.Period = TimeSpan.FromMilliseconds(52);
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
            if (instant || !AnimationsEnabled)
            {
                visual.Properties.InsertVector3("Translation", new Vector3(targetX, 0f, 0f));
                return;
            }
            var spring = comp.CreateSpringVector3Animation();
            spring.Target = "Translation";
            spring.FinalValue = new Vector3(targetX, 0f, 0f);
            spring.DampingRatio = 0.72f;
            spring.Period = TimeSpan.FromMilliseconds(48);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>
    /// 完整卡片悬停组合动画（零溢出）：
    /// - 卡体优雅上浮 -5px（留足 8px 顶部缓冲区，永不裁切）
    /// - 封面容器挂精确圆角几何裁剪，封面图平滑微放大 1.055x（严丝合缝零溢出）
    /// - 真实 GPU 投影同步扩散抬升
    /// - 可选中心播放圆徽弹性浮现
    /// - 描边点亮为虹彩折射光边
    /// </summary>
    public static void SetCardHoverState(
        FrameworkElement? card,
        FrameworkElement? coverClipHost,
        FrameworkElement? zoomTarget,
        Border? glowBorder,
        FrameworkElement? shadowHost,
        FrameworkElement? playBadge,
        bool hovered,
        Brush? idleBorder = null,
        float coverClipRadius = 15f)
    {
        if (card == null) return;
        try
        {
            if (coverClipHost != null) EnsureRoundedClip(coverClipHost, coverClipRadius);
            if (shadowHost != null) EnsureCardShadow(shadowHost, hovered);

            ElementCompositionPreview.SetIsTranslationEnabled(card, true);
            var visual = ElementCompositionPreview.GetElementVisual(card);
            var comp = visual.Compositor;

            if (AnimationsEnabled)
            {
                var lift = comp.CreateSpringVector3Animation();
                lift.Target = "Translation";
                lift.FinalValue = hovered ? new Vector3(0f, -5f, 0f) : Vector3.Zero;
                lift.DampingRatio = 0.72f;
                lift.Period = TimeSpan.FromMilliseconds(50);
                visual.StartAnimation("Translation", lift);
            }
            else
            {
                visual.Properties.InsertVector3("Translation", hovered ? new Vector3(0f, -5f, 0f) : Vector3.Zero);
            }

            if (zoomTarget != null)
            {
                var zVis = ElementCompositionPreview.GetElementVisual(zoomTarget);
                float cx = (float)(zoomTarget.ActualWidth * 0.5);
                float cy = (float)(zoomTarget.ActualHeight * 0.5);
                if (cx > 0 && cy > 0) zVis.CenterPoint = new Vector3(cx, cy, 0f);

                if (AnimationsEnabled)
                {
                    var scale = comp.CreateSpringVector3Animation();
                    scale.Target = "Scale";
                    scale.FinalValue = hovered ? new Vector3(1.055f, 1.055f, 1f) : Vector3.One;
                    scale.DampingRatio = 0.78f;
                    scale.Period = TimeSpan.FromMilliseconds(56);
                    zVis.StartAnimation("Scale", scale);
                }
                else
                {
                    zVis.Scale = hovered ? new Vector3(1.055f, 1.055f, 1f) : Vector3.One;
                }
            }

            if (playBadge != null)
            {
                AnimateFadePop(playBadge, hovered);
            }

            if (glowBorder != null)
            {
                glowBorder.BorderBrush = hovered ? HoverPrismBorderBrush : (idleBorder ?? DefaultCardBorderBrush);
            }
        }
        catch { }
    }

    /// <summary>简洁重载（扩展列表卡等无封面缩放的卡片）。</summary>
    public static void SetSimpleCardHover(Border? card, FrameworkElement? shadowHost, bool hovered, Brush? idleBorder = null)
    {
        SetCardHoverState(card, null, null, card, shadowHost, null, hovered, idleBorder);
    }

    /// <summary>悬停浮现控件（播放圆徽、角标按钮）平滑淡入 + 弹性缩放，告别瞬间闪现。</summary>
    public static void AnimateFadePop(FrameworkElement? el, bool show)
    {
        if (el == null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(el);
            float cx = (float)(el.ActualWidth * 0.5);
            float cy = (float)(el.ActualHeight * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            el.Opacity = 1; // 由 Composition Visual Opacity 统一驱动，避免双重相乘

            if (!AnimationsEnabled)
            {
                visual.Opacity = show ? 1f : 0f;
                visual.Scale = Vector3.One;
                return;
            }
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1f, show ? 1f : 0f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(show ? 180 : 140);
            visual.StartAnimation("Opacity", fade);

            var pop = comp.CreateSpringVector3Animation();
            pop.Target = "Scale";
            pop.FinalValue = show ? Vector3.One : new Vector3(0.82f, 0.82f, 1f);
            pop.DampingRatio = 0.70f;
            pop.Period = TimeSpan.FromMilliseconds(44);
            visual.StartAnimation("Scale", pop);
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
        if (!AnimationsEnabled) return;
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

    /// <summary>单张卡片克制错峰入场（仅首屏前 12 张，且起始偏移收敛到 14px，不溢出不乱闪）。</summary>
    public static void AnimateCardEntrance(UIElement? item, int index)
    {
        if (item == null || index < 0 || index >= 12 || !AnimationsEnabled) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(item, true);
            var visual = ElementCompositionPreview.GetElementVisual(item);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
            var delay = TimeSpan.FromMilliseconds(index * 22);

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 14f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(260);
            slide.DelayTime = delay;
            slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(220);
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Translation", slide);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>光棱流光横扫动画（自动对父容器设圆角裁剪，保证扫光绝不溢出页头边框）。</summary>
    public static void StartShimmerSweep(FrameworkElement? clipHost, FrameworkElement? sheen, float startX = -320f, float endX = 1680f, int seconds = 7, float cornerRadius = 20f)
    {
        if (sheen == null || !AnimationsEnabled) return;
        try
        {
            if (clipHost != null) EnsureRoundedClip(clipHost, cornerRadius);
            ElementCompositionPreview.SetIsTranslationEnabled(sheen, true);
            var visual = ElementCompositionPreview.GetElementVisual(sheen);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f));

            var sweep = comp.CreateVector3KeyFrameAnimation();
            sweep.InsertKeyFrame(0f, new Vector3(startX, 0f, 0f));
            sweep.InsertKeyFrame(0.30f, new Vector3(endX, 0f, 0f), ease);
            sweep.InsertKeyFrame(1f, new Vector3(endX, 0f, 0f));
            sweep.Duration = TimeSpan.FromSeconds(seconds);
            sweep.IterationBehavior = AnimationIterationBehavior.Forever;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(0.08f, 0.85f);
            fade.InsertKeyFrame(0.24f, 0.85f);
            fade.InsertKeyFrame(0.32f, 0f);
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
        if (glow == null || !AnimationsEnabled) return;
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

    /// <summary>星芒装饰环极慢自转。</summary>
    public static void StartSlowSpin(FrameworkElement? ornament, int seconds = 32)
    {
        if (ornament == null || !AnimationsEnabled) return;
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

    /// <summary>多层星云极光慢节奏飘逸浮动。</summary>
    public static void StartAuroraBreathing(UIElement? orb1, UIElement? orb2, UIElement? orb3 = null, UIElement? orb4 = null)
    {
        if (!AnimationsEnabled) return;
        StartSingleOrb(orb1, dx: 52f, dy: 30f, minOp: 0.78f, maxOp: 1.0f, seconds: 12);
        StartSingleOrb(orb2, dx: -44f, dy: -32f, minOp: 0.74f, maxOp: 1.0f, seconds: 15);
        StartSingleOrb(orb3, dx: -34f, dy: 38f, minOp: 0.65f, maxOp: 0.96f, seconds: 17);
        StartSingleOrb(orb4, dx: 36f, dy: -26f, minOp: 0.60f, maxOp: 0.92f, seconds: 19);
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
