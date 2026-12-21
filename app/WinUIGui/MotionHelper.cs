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
/// 璃鸢镜 v3.5 · 「天穹虹璃 · Celestial Prism Couture」高华丽 GPU 合成动效引擎（纯 WinUI 3 Composition API）。
/// 特性：
/// - 精确 GPU 圆角几何裁剪（CompositionGeometricClip）：封面 1.07x 缩放与全息扫光严丝合缝零溢出
/// - 彩色宝石环境光弥散投影（DropShadow 悬停切换为炫彩极光青紫辉光 + 深度扩散）
/// - 卡片悬停全息流光横扫 + 双环水晶播放球徽弹性浮现与呼吸脉冲
/// - 双层反向旋转星轨天球仪 + 闪烁星芒粒子群 + 多层极光丝带慢漂
/// - 悬浮液态琉璃播放控制舱丝滑滑入/收起 + 弹性滑轨指示器 + 按钮流光横扫
/// - 自动尊重系统“显示动画”无障碍开关
/// </summary>
internal static class MotionHelper
{
    private static readonly UISettings UiSettings = new();
    private static readonly LinearGradientBrush HoverPrismBorderBrush = CreateHoverPrismBrush();
    private static readonly LinearGradientBrush DefaultCardBorderBrush = CreateIdlePrismBrush();
    private static readonly ConditionalWeakTable<FrameworkElement, ClipState> ClipTable = new();
    private static readonly ConditionalWeakTable<FrameworkElement, ShadowState> ShadowTable = new();
    private static readonly ConditionalWeakTable<FrameworkElement, TiltState> TiltTable = new();

    private sealed class TiltState
    {
        public long LastTickMs;
        public double LastX;
        public double LastY;
        public bool Active;
    }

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
        public DropShadow? ContactShadow;
        public SpriteVisual? ContactVisual;
        public DropShadow? AmbientShadow;
        public SpriteVisual? AmbientVisual;
        public ContainerVisual? Container;
        public bool Hooked;
    }

    /// <summary>悬停物理定向柔光玻璃棱边（左上主光高亮 → 中段通透衰减 → 右下紫金漫反射，告别生硬霓虹线框）。</summary>
    private static LinearGradientBrush CreateHoverPrismBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xEC, 0xD8, 0xFC, 0xFF), Offset = 0.0 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xB4, 0x7A, 0xE6, 0xFF), Offset = 0.24 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x52, 0xB8, 0x9C, 0xFF), Offset = 0.56 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xA4, 0xFF, 0x9E, 0xDC), Offset = 0.86 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xBE, 0xFF, 0xE8, 0xB0), Offset = 1.0 });
        return b;
    }

    private static LinearGradientBrush CreateIdlePrismBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x78, 0xDC, 0xF4, 0xFF), Offset = 0.0 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x28, 0x94, 0xC6, 0xFF), Offset = 0.34 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x16, 0x96, 0x84, 0xD8), Offset = 0.68 });
        b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x40, 0xFF, 0xA4, 0xDE), Offset = 1.0 });
        return b;
    }

    /// <summary>精确 GPU 圆角几何裁剪（自动跟随尺寸变化），杜绝缩放与扫光溢出。</summary>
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
    /// 双层摄影级立体 GPU 阴影（底层近距暗接触影 + 广域柔和环境色漫反射光晕），打造真实悬浮物理厚度。
    /// </summary>
    public static void EnsureCardShadow(FrameworkElement? shadowHost, bool hovered = false)
    {
        if (shadowHost == null) return;
        try
        {
            var state = ShadowTable.GetOrCreateValue(shadowHost);
            if (state.Container == null)
            {
                var hostVisual = ElementCompositionPreview.GetElementVisual(shadowHost);
                var comp = hostVisual.Compositor;

                var ambient = comp.CreateDropShadow();
                ambient.Color = Color.FromArgb(0xA4, 0x0A, 0x16, 0x42);
                ambient.BlurRadius = 34f;
                ambient.Offset = new Vector3(0f, 14f, 0f);
                ambient.Opacity = 0.74f;
                var ambVis = comp.CreateSpriteVisual();
                ambVis.Shadow = ambient;

                var contact = comp.CreateDropShadow();
                contact.Color = Color.FromArgb(0xE8, 0x02, 0x05, 0x12);
                contact.BlurRadius = 14f;
                contact.Offset = new Vector3(0f, 6f, 0f);
                contact.Opacity = 0.86f;
                var conVis = comp.CreateSpriteVisual();
                conVis.Shadow = contact;

                var container = comp.CreateContainerVisual();
                container.Children.InsertAtBottom(ambVis);
                container.Children.InsertAtTop(conVis);
                ElementCompositionPreview.SetElementChildVisual(shadowHost, container);

                state.AmbientShadow = ambient;
                state.AmbientVisual = ambVis;
                state.ContactShadow = contact;
                state.ContactVisual = conVis;
                state.Container = container;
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
        float w = (float)host.ActualWidth;
        float h = (float)host.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var sz = new Vector2(w, h);
        if (state.Container != null) state.Container.Size = sz;
        if (state.AmbientVisual != null) state.AmbientVisual.Size = sz;
        if (state.ContactVisual != null) state.ContactVisual.Size = sz;
    }

    private static void AnimateShadowState(ShadowState state, bool hovered)
    {
        if (state.AmbientShadow == null || state.ContactShadow == null) return;
        var amb = state.AmbientShadow;
        var con = state.ContactShadow;
        var ambColor = hovered
            ? Color.FromArgb(0xD8, 0x3A, 0x7E, 0xFF)
            : Color.FromArgb(0xA4, 0x0A, 0x16, 0x42);

        if (!AnimationsEnabled)
        {
            amb.BlurRadius = hovered ? 54f : 34f;
            amb.Offset = hovered ? new Vector3(0f, 24f, 0f) : new Vector3(0f, 14f, 0f);
            amb.Opacity = hovered ? 0.95f : 0.74f;
            amb.Color = ambColor;
            con.BlurRadius = hovered ? 22f : 14f;
            con.Offset = hovered ? new Vector3(0f, 12f, 0f) : new Vector3(0f, 6f, 0f);
            con.Opacity = hovered ? 0.92f : 0.86f;
            return;
        }
        var comp = amb.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        var dur = TimeSpan.FromMilliseconds(260);

        var ambBlur = comp.CreateScalarKeyFrameAnimation();
        ambBlur.InsertKeyFrame(1f, hovered ? 54f : 34f, ease);
        ambBlur.Duration = dur;

        var ambOff = comp.CreateVector3KeyFrameAnimation();
        ambOff.InsertKeyFrame(1f, hovered ? new Vector3(0f, 24f, 0f) : new Vector3(0f, 14f, 0f), ease);
        ambOff.Duration = dur;

        var ambOp = comp.CreateScalarKeyFrameAnimation();
        ambOp.InsertKeyFrame(1f, hovered ? 0.95f : 0.74f, ease);
        ambOp.Duration = dur;

        var conBlur = comp.CreateScalarKeyFrameAnimation();
        conBlur.InsertKeyFrame(1f, hovered ? 22f : 14f, ease);
        conBlur.Duration = dur;

        var conOff = comp.CreateVector3KeyFrameAnimation();
        conOff.InsertKeyFrame(1f, hovered ? new Vector3(0f, 12f, 0f) : new Vector3(0f, 6f, 0f), ease);
        conOff.Duration = dur;

        amb.Color = ambColor;
        amb.StartAnimation("BlurRadius", ambBlur);
        amb.StartAnimation("Offset", ambOff);
        amb.StartAnimation("Opacity", ambOp);
        con.StartAnimation("BlurRadius", conBlur);
        con.StartAnimation("Offset", conOff);
    }

    /// <summary>
    /// 真 GPU 3D 透视倾斜 + 跟随光标的高光镜面反射光斑（16ms 帧率节流 + 2px 死区，彻底杜绝高频指针事件卡顿）。
    /// </summary>
    public static void UpdateCard3DTilt(FrameworkElement? card, FrameworkElement? glareLayer, Windows.Foundation.Point localPos, float maxTiltDeg = 6.0f)
    {
        if (card == null || !AnimationsEnabled) return;
        try
        {
            var st = TiltTable.GetOrCreateValue(card);
            long now = Environment.TickCount64;
            if (st.Active && (now - st.LastTickMs < 16 || (Math.Abs(localPos.X - st.LastX) < 2.0 && Math.Abs(localPos.Y - st.LastY) < 2.0)))
                return;
            st.LastTickMs = now;
            st.LastX = localPos.X;
            st.LastY = localPos.Y;

            float w = (float)card.ActualWidth;
            float h = (float)card.ActualHeight;
            if (w < 10f || h < 10f) return;

            float nx = Math.Clamp(((float)localPos.X / w) * 2f - 1f, -1f, 1f);
            float ny = Math.Clamp(((float)localPos.Y / h) * 2f - 1f, -1f, 1f);
            float radY = nx * maxTiltDeg * (MathF.PI / 180f);
            float radX = -ny * maxTiltDeg * (MathF.PI / 180f);

            float cx = w * 0.5f;
            float cy = h * 0.5f;
            var perspective = Matrix4x4.Identity;
            perspective.M34 = -1f / 980f;

            var m = Matrix4x4.CreateTranslation(-cx, -cy, 0f)
                  * Matrix4x4.CreateScale(1.02f, 1.02f, 1f)
                  * Matrix4x4.CreateRotationX(radX)
                  * Matrix4x4.CreateRotationY(radY)
                  * perspective
                  * Matrix4x4.CreateTranslation(cx, cy, 0f);

            var visual = ElementCompositionPreview.GetElementVisual(card);
            if (!st.Active) visual.StopAnimation("TransformMatrix");
            visual.TransformMatrix = m;

            if (glareLayer != null)
            {
                if (!st.Active)
                {
                    glareLayer.Opacity = 1;
                    ElementCompositionPreview.SetIsTranslationEnabled(glareLayer, true);
                }
                var gVis = ElementCompositionPreview.GetElementVisual(glareLayer);
                float gw = (float)(glareLayer.ActualWidth > 0 ? glareLayer.ActualWidth : glareLayer.Width);
                float gh = (float)(glareLayer.ActualHeight > 0 ? glareLayer.ActualHeight : glareLayer.Height);
                gVis.Properties.InsertVector3("Translation", new Vector3((float)localPos.X - gw * 0.5f, (float)localPos.Y - gh * 0.5f, 0f));
                if (!st.Active)
                {
                    gVis.StopAnimation("Opacity");
                    gVis.Opacity = 0.62f;
                }
            }
            st.Active = true;
        }
        catch { }
    }

    /// <summary>移出卡片时优雅回弹 3D 透视矩阵与高光光斑。</summary>
    public static void ResetCard3DTilt(FrameworkElement? card, FrameworkElement? glareLayer)
    {
        if (card == null) return;
        try
        {
            if (TiltTable.TryGetValue(card, out var st)) st.Active = false;
            var visual = ElementCompositionPreview.GetElementVisual(card);
            visual.StopAnimation("TransformMatrix");
            visual.TransformMatrix = Matrix4x4.Identity;

            if (glareLayer != null)
            {
                var gVis = ElementCompositionPreview.GetElementVisual(glareLayer);
                if (!AnimationsEnabled)
                {
                    gVis.Opacity = 0f;
                }
                else
                {
                    var comp = gVis.Compositor;
                    var fade = comp.CreateScalarKeyFrameAnimation();
                    fade.InsertKeyFrame(1f, 0f, comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f)));
                    fade.Duration = TimeSpan.FromMilliseconds(200);
                    gVis.StartAnimation("Opacity", fade);
                }
            }
        }
        catch { }
    }

    /// <summary>给任意立面卡片/海报挂上交互式 3D 倾斜 + 光标镜面追光 + 双层浮影。</summary>
    public static void AttachInteractive3DTilt(FrameworkElement? host, FrameworkElement? tiltTarget, FrameworkElement? glareLayer, FrameworkElement? shadowHost, float maxTiltDeg = 6.0f)
    {
        if (host == null || tiltTarget == null) return;
        if (shadowHost != null) EnsureCardShadow(shadowHost, false);
        host.PointerEntered += (_, _) =>
        {
            if (shadowHost != null) EnsureCardShadow(shadowHost, true);
        };
        host.PointerMoved += (_, e) =>
        {
            var pt = e.GetCurrentPoint(tiltTarget).Position;
            UpdateCard3DTilt(tiltTarget, glareLayer, pt, maxTiltDeg);
        };
        host.PointerExited += (_, _) =>
        {
            ResetCard3DTilt(tiltTarget, glareLayer);
            if (shadowHost != null) EnsureCardShadow(shadowHost, false);
        };
    }

    /// <summary>3D 实景光影画布微幅深呼吸（纯 GPU 纹理微缩放，无重绘/无模糊重算，性能近乎零开销）。</summary>
    public static void StartBackdropBreathing(FrameworkElement? backdrop)
    {
        if (backdrop == null || !AnimationsEnabled) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(backdrop);
            float cx = (float)(backdrop.ActualWidth * 0.5);
            float cy = (float)(backdrop.ActualHeight * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0.05f), new Vector2(0.55f, 0.95f));
            var sc = comp.CreateVector3KeyFrameAnimation();
            sc.InsertKeyFrame(0f, new Vector3(1.02f, 1.02f, 1f));
            sc.InsertKeyFrame(0.5f, new Vector3(1.06f, 1.06f, 1f), ease);
            sc.InsertKeyFrame(1f, new Vector3(1.02f, 1.02f, 1f), ease);
            sc.Duration = TimeSpan.FromSeconds(26);
            sc.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale", sc);
        }
        catch { }
    }

    /// <summary>单次卡片悬停全息流光横扫（掠过整张封面，严丝合缝裁剪在圆角内）。</summary>
    public static void TriggerHoverSheen(FrameworkElement? sheen, float startX = -190f, float endX = 340f)
    {
        if (sheen == null || !AnimationsEnabled) return;
        try
        {
            sheen.Opacity = 1;
            ElementCompositionPreview.SetIsTranslationEnabled(sheen, true);
            var visual = ElementCompositionPreview.GetElementVisual(sheen);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.20f, 1f), new Vector2(0.34f, 1f));

            var sweep = comp.CreateVector3KeyFrameAnimation();
            sweep.InsertKeyFrame(0f, new Vector3(startX, 0f, 0f));
            sweep.InsertKeyFrame(1f, new Vector3(endX, 0f, 0f), ease);
            sweep.Duration = TimeSpan.FromMilliseconds(580);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(0.20f, 0.92f, ease);
            fade.InsertKeyFrame(0.72f, 0.65f, ease);
            fade.InsertKeyFrame(1f, 0f);
            fade.Duration = TimeSpan.FromMilliseconds(580);

            visual.StartAnimation("Translation", sweep);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>切页过渡：丝滑淡入 + 轻盈上浮 16px + 景深微缩落位。</summary>
    public static void AnimatePageEnter(UIElement? element)
    {
        if (element == null || !AnimationsEnabled) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            if (element is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
                visual.CenterPoint = new Vector3((float)(fe.ActualWidth * 0.5), (float)(fe.ActualHeight * 0.14), 0f);

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 16f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(280);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(220);

            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.986f, 0.986f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(280);

            visual.StartAnimation("Translation", slide);
            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Scale", scale);
        }
        catch { }
    }

    /// <summary>合集横幅背景切换时的电影感微缩渐显。</summary>
    public static void AnimateBannerReveal(FrameworkElement? bannerBg, float targetOpacity = 0.48f)
    {
        if (bannerBg == null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(bannerBg);
            if (!AnimationsEnabled)
            {
                visual.Opacity = targetOpacity;
                visual.Scale = Vector3.One;
                return;
            }
            float cx = (float)(bannerBg.ActualWidth * 0.5);
            float cy = (float)(bannerBg.ActualHeight * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(1.06f, 1.06f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(500);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, targetOpacity, ease);
            fade.Duration = TimeSpan.FromMilliseconds(380);

            bannerBg.Opacity = 1;
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>视频窗口悬浮液态琉璃控制舱丝滑滑入/收起。</summary>
    public static void AnimateControlBar(FrameworkElement? bar, bool show)
    {
        if (bar == null) return;
        try
        {
            bar.IsHitTestVisible = show;
            ElementCompositionPreview.SetIsTranslationEnabled(bar, true);
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            bar.Opacity = 1;

            if (!AnimationsEnabled)
            {
                visual.Opacity = show ? 1f : 0f;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                return;
            }
            var comp = visual.Compositor;
            var ease = show
                ? comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f))
                : comp.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(1f, 1f));
            var dur = TimeSpan.FromMilliseconds(show ? 240 : 180);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1f, show ? 1f : 0f, ease);
            fade.Duration = dur;

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(1f, show ? Vector3.Zero : new Vector3(0f, 14f, 0f), ease);
            slide.Duration = dur;

            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Translation", slide);
        }
        catch { }
    }

    /// <summary>侧栏全息虹彩光柱物理弹簧滑行到指定 Y 坐标（带轻盈过冲弹性）。</summary>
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
            spring.DampingRatio = 0.60f;
            spring.Period = TimeSpan.FromMilliseconds(46);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>分段滑块或标签底线水平弹性滑行。</summary>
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
            spring.DampingRatio = 0.64f;
            spring.Period = TimeSpan.FromMilliseconds(44);
            visual.StartAnimation("Translation", spring);
        }
        catch { }
    }

    /// <summary>平滑弹簧旋转（例如抽屉箭头 0° ↔ 180°）。</summary>
    public static void AnimateRotate(FrameworkElement? el, float angleDeg, bool instant = false)
    {
        if (el == null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(el);
            float cx = (float)(el.ActualWidth > 0 ? el.ActualWidth * 0.5 : el.Width * 0.5);
            float cy = (float)(el.ActualHeight > 0 ? el.ActualHeight * 0.5 : el.Height * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            if (instant || !AnimationsEnabled)
            {
                visual.RotationAngleInDegrees = angleDeg;
                return;
            }
            var spring = visual.Compositor.CreateSpringScalarAnimation();
            spring.Target = "RotationAngleInDegrees";
            spring.FinalValue = angleDeg;
            spring.DampingRatio = 0.66f;
            spring.Period = TimeSpan.FromMilliseconds(48);
            visual.StartAnimation("RotationAngleInDegrees", spring);
        }
        catch { }
    }

    /// <summary>
    /// 华丽液态琉璃卡片悬停组合动效（零溢出）：
    /// - 卡体轻盈上浮 -7px（配合 12px 顶部缓冲区绝不裁切）
    /// - 封面图精确圆角裁剪 + 1.07x 视差缩放
    /// - 底层 GPU 彩色宝石阴影瞬间扩散绽放极光辉光
    /// - 全息斜向扫光掠过封面 + 双环水晶播放球徽弹性浮现
    /// - 描边点亮为极光青→冰紫→樱玫→晨金全息虹彩边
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
        float coverClipRadius = 17f,
        FrameworkElement? hoverSheen = null)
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
                lift.FinalValue = hovered ? new Vector3(0f, -7f, 0f) : Vector3.Zero;
                lift.DampingRatio = 0.68f;
                lift.Period = TimeSpan.FromMilliseconds(46);
                visual.StartAnimation("Translation", lift);
            }
            else
            {
                visual.Properties.InsertVector3("Translation", hovered ? new Vector3(0f, -7f, 0f) : Vector3.Zero);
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
                    scale.FinalValue = hovered ? new Vector3(1.07f, 1.07f, 1f) : Vector3.One;
                    scale.DampingRatio = 0.74f;
                    scale.Period = TimeSpan.FromMilliseconds(52);
                    zVis.StartAnimation("Scale", scale);
                }
                else
                {
                    zVis.Scale = hovered ? new Vector3(1.07f, 1.07f, 1f) : Vector3.One;
                }
            }

            if (playBadge != null)
            {
                AnimateFadePop(playBadge, hovered);
            }

            if (hovered && hoverSheen != null)
            {
                TriggerHoverSheen(hoverSheen);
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

    /// <summary>悬停浮现控件（播放球徽、角标按钮）弹性淡入缩放。</summary>
    public static void AnimateFadePop(FrameworkElement? el, bool show)
    {
        if (el == null) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(el);
            float cx = (float)(el.ActualWidth * 0.5);
            float cy = (float)(el.ActualHeight * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            el.Opacity = 1;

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
            pop.FinalValue = show ? Vector3.One : new Vector3(0.76f, 0.76f, 1f);
            pop.DampingRatio = 0.62f;
            pop.Period = TimeSpan.FromMilliseconds(42);
            visual.StartAnimation("Scale", pop);
        }
        catch { }
    }

    /// <summary>按钮微弹触感：悬停轻盈放大 + 按下弹性压缩 + 释放回弹。</summary>
    public static void AttachButtonSpring(ButtonBase? btn)
    {
        if (btn == null) return;
        btn.PointerEntered += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1.045f, 0.66f, 42);
        };
        btn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 0.935f, 0.74f, 34);
        }), true);
        btn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1.03f, 0.56f, 44);
        }), true);
        btn.PointerExited += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.64f, 44);
        };
        btn.PointerCaptureLost += (s, _) =>
        {
            if (s is FrameworkElement fe) AnimateScale(fe, 1f, 0.64f, 44);
        };
    }

    public static void AnimateScale(FrameworkElement fe, float targetScale, float damping = 0.68f, int periodMs = 46)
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

    /// <summary>首屏流光涟漪错峰入场（前 18 张卡片如晶砖般梯次落位）。</summary>
    public static void AnimateCardEntrance(UIElement? item, int index)
    {
        if (item == null || index < 0 || index >= 18 || !AnimationsEnabled) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(item, true);
            var visual = ElementCompositionPreview.GetElementVisual(item);
            if (item is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
                visual.CenterPoint = new Vector3((float)(fe.ActualWidth * 0.5), (float)(fe.ActualHeight * 0.5), 0f);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
            var delay = TimeSpan.FromMilliseconds(index * 24);

            var slide = comp.CreateVector3KeyFrameAnimation();
            slide.InsertKeyFrame(0f, new Vector3(0f, 22f, 0f));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(320);
            slide.DelayTime = delay;
            slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var scale = comp.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.94f, 0.94f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(320);
            scale.DelayTime = delay;
            scale.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(250);
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Translation", slide);
            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>全息流光横扫动画（自动对父容器挂精确圆角裁剪，绝不溢出边框）。</summary>
    public static void StartShimmerSweep(FrameworkElement? clipHost, FrameworkElement? sheen, float startX = -340f, float endX = 1850f, int seconds = 6, float cornerRadius = 22f)
    {
        if (sheen == null || !AnimationsEnabled) return;
        try
        {
            if (clipHost != null) EnsureRoundedClip(clipHost, cornerRadius);
            ElementCompositionPreview.SetIsTranslationEnabled(sheen, true);
            var visual = ElementCompositionPreview.GetElementVisual(sheen);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.22f, 0.1f), new Vector2(0.25f, 1f));

            var sweep = comp.CreateVector3KeyFrameAnimation();
            sweep.InsertKeyFrame(0f, new Vector3(startX, 0f, 0f));
            sweep.InsertKeyFrame(0.36f, new Vector3(endX, 0f, 0f), ease);
            sweep.InsertKeyFrame(1f, new Vector3(endX, 0f, 0f));
            sweep.Duration = TimeSpan.FromSeconds(seconds);
            sweep.IterationBehavior = AnimationIterationBehavior.Forever;

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(0.08f, 0.88f);
            fade.InsertKeyFrame(0.28f, 0.88f);
            fade.InsertKeyFrame(0.38f, 0f);
            fade.InsertKeyFrame(1f, 0f);
            fade.Duration = TimeSpan.FromSeconds(seconds);
            fade.IterationBehavior = AnimationIterationBehavior.Forever;

            visual.StartAnimation("Translation", sweep);
            visual.StartAnimation("Opacity", fade);
        }
        catch { }
    }

    /// <summary>光环/星芒柔和呼吸脉冲。</summary>
    public static void StartGlowPulse(UIElement? glow, float minOp = 0.50f, float maxOp = 1.0f, int seconds = 4)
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

    /// <summary>星芒粒子闪烁 + 轻微悬浮呼吸。</summary>
    public static void StartStarTwinkle(FrameworkElement? star, float floatY = -8f, int seconds = 5, int delayMs = 0)
    {
        if (star == null || !AnimationsEnabled) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(star, true);
            var visual = ElementCompositionPreview.GetElementVisual(star);
            float cx = (float)(star.ActualWidth > 0 ? star.ActualWidth * 0.5 : star.Width * 0.5);
            float cy = (float)(star.ActualHeight > 0 ? star.ActualHeight * 0.5 : star.Height * 0.5);
            if (cx > 0 && cy > 0) visual.CenterPoint = new Vector3(cx, cy, 0f);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0.05f), new Vector2(0.55f, 0.95f));
            var delay = TimeSpan.FromMilliseconds(delayMs);

            var op = comp.CreateScalarKeyFrameAnimation();
            op.InsertKeyFrame(0f, 0.25f);
            op.InsertKeyFrame(0.5f, 1.0f, ease);
            op.InsertKeyFrame(1f, 0.25f, ease);
            op.Duration = TimeSpan.FromSeconds(seconds);
            op.DelayTime = delay;
            op.IterationBehavior = AnimationIterationBehavior.Forever;

            var sc = comp.CreateVector3KeyFrameAnimation();
            sc.InsertKeyFrame(0f, new Vector3(0.82f, 0.82f, 1f));
            sc.InsertKeyFrame(0.5f, new Vector3(1.18f, 1.18f, 1f), ease);
            sc.InsertKeyFrame(1f, new Vector3(0.82f, 0.82f, 1f), ease);
            sc.Duration = TimeSpan.FromSeconds(seconds);
            sc.DelayTime = delay;
            sc.IterationBehavior = AnimationIterationBehavior.Forever;

            var tr = comp.CreateVector3KeyFrameAnimation();
            tr.InsertKeyFrame(0f, Vector3.Zero);
            tr.InsertKeyFrame(0.5f, new Vector3(0f, floatY, 0f), ease);
            tr.InsertKeyFrame(1f, Vector3.Zero, ease);
            tr.Duration = TimeSpan.FromSeconds(seconds);
            tr.DelayTime = delay;
            tr.IterationBehavior = AnimationIterationBehavior.Forever;

            visual.StartAnimation("Opacity", op);
            visual.StartAnimation("Scale", sc);
            visual.StartAnimation("Translation", tr);
        }
        catch { }
    }

    /// <summary>星轨天球仪装饰环匀速自转（支持正反转）。</summary>
    public static void StartSlowSpin(FrameworkElement? ornament, int seconds = 28, bool reverse = false)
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
            spin.InsertKeyFrame(1f, reverse ? -360f : 360f, linear);
            spin.Duration = TimeSpan.FromSeconds(seconds);
            spin.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("RotationAngleInDegrees", spin);
        }
        catch { }
    }

    /// <summary>统一宝石深靛蓝标题栏（用于视频窗、节点图、登录窗与扩展窗）。</summary>
    public static void ApplyDarkTitleBar(Window? window)
    {
        if (window == null) return;
        try
        {
            var bar = window.AppWindow?.TitleBar;
            if (bar == null) return;
            var bg = Color.FromArgb(255, 0x10, 0x1B, 0x3D);
            var inactiveBg = Color.FromArgb(255, 0x0C, 0x14, 0x2E);
            var fg = Color.FromArgb(255, 0xEE, 0xF7, 0xFF);
            var inactiveFg = Color.FromArgb(255, 0x8C, 0xA8, 0xD2);
            bar.BackgroundColor = bg;
            bar.InactiveBackgroundColor = inactiveBg;
            bar.ForegroundColor = fg;
            bar.InactiveForegroundColor = inactiveFg;
            bar.ButtonBackgroundColor = bg;
            bar.ButtonInactiveBackgroundColor = inactiveBg;
            bar.ButtonForegroundColor = fg;
            bar.ButtonInactiveForegroundColor = inactiveFg;
            bar.ButtonHoverBackgroundColor = Color.FromArgb(255, 0x26, 0x3E, 0x7A);
            bar.ButtonHoverForegroundColor = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
            bar.ButtonPressedBackgroundColor = Color.FromArgb(255, 0x38, 0x56, 0x9C);
            bar.ButtonPressedForegroundColor = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        }
        catch { }
    }

    /// <summary>多层天穹极光星云丝带流动。</summary>
    public static void StartAuroraBreathing(UIElement? orb1, UIElement? orb2, UIElement? orb3 = null, UIElement? orb4 = null, UIElement? orb5 = null)
    {
        if (!AnimationsEnabled) return;
        StartSingleOrb(orb1, dx: 64f, dy: 36f, minOp: 0.78f, maxOp: 1.0f, seconds: 11);
        StartSingleOrb(orb2, dx: -56f, dy: -38f, minOp: 0.74f, maxOp: 1.0f, seconds: 14);
        StartSingleOrb(orb3, dx: -44f, dy: 46f, minOp: 0.68f, maxOp: 0.98f, seconds: 16);
        StartSingleOrb(orb4, dx: 48f, dy: -32f, minOp: 0.65f, maxOp: 0.96f, seconds: 18);
        StartSingleOrb(orb5, dx: 38f, dy: 42f, minOp: 0.62f, maxOp: 0.95f, seconds: 15);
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

    /// <summary>停止环境装饰。未启用位移的元素没有 Translation，先处理通用属性。</summary>
    public static void StopAmbientAnimations(params UIElement?[] elements)
    {
        foreach (var el in elements)
        {
            if (el == null) continue;
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(el);
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Scale");
                visual.StopAnimation("RotationAngleInDegrees");
                visual.StopAnimation("Translation");
            }
            catch { }
        }
    }

    // 只改变装饰图层的明暗；用单次关键帧而非指针移动定时器。
    public static void FadeDetail(FrameworkElement detail, float target)
    {
        var visual = ElementCompositionPreview.GetElementVisual(detail);
        if (!AnimationsEnabled) { visual.Opacity = target; return; }
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, target);
        fade.Duration = TimeSpan.FromMilliseconds(230);
        visual.StartAnimation("Opacity", fade);
    }
}
