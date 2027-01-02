using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace MiManager.WinUI.Views.QuickPanel;

/// <summary>
/// Centralized Windows 11 Fluent motion system for Quick Settings (matching <c>microsoft-ui-xaml</c>
/// <c>ControlFastOutSlowInKeySpline</c>, <c>ControlFastAnimationDuration</c>, <c>ControlNormalAnimationDuration</c>,
/// and GPU-composited <see cref="SpringVector3NaturalMotionAnimation"/> physics).
/// </summary>
internal static class QuickPanelMotion
{
    public const double OpenDurationMs = 250.0;
    public const double CloseDurationMs = 167.0;
    public const double MorphDurationMs = 250.0;
    public const double SubPageDurationMs = 220.0;
    public const double FastStateMs = 167.0;
    public const double PressSquashMs = 90.0;
    public const double LiftDurationMs = 120.0;
    public const double RemoveExitMs = 140.0;
    public const double LongPressDragMs = 230.0;
    public const float SubPageSlideDip = 36f;

    public static CubicBezierEasingFunction CreateFastOutSlowIn(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f));

    public static CubicBezierEasingFunction CreateSlowOutFastIn(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(1f, 0f), new Vector2(1f, 1f));

    public static SpringVector3NaturalMotionAnimation CreateReorderSpring(Compositor c)
    {
        var spring = c.CreateSpringVector3Animation();
        spring.DampingRatio = 0.78f;
        spring.Period = TimeSpan.FromMilliseconds(45);
        return spring;
    }

    public static SpringVector3NaturalMotionAnimation CreateSettleSpring(Compositor c)
    {
        var spring = c.CreateSpringVector3Animation();
        spring.DampingRatio = 0.85f;
        spring.Period = TimeSpan.FromMilliseconds(40);
        return spring;
    }

    public static void EnsureCenterPoint(FrameworkElement el)
    {
        var vis = ElementCompositionPreview.GetElementVisual(el);
        vis.CenterPoint = new Vector3((float)(el.ActualWidth * 0.5), (float)(el.ActualHeight * 0.5), 0f);
    }

    public static void SetTranslation(UIElement el, float x, float y)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        var vis = ElementCompositionPreview.GetElementVisual(el);
        vis.Properties.InsertVector3("Translation", new Vector3(x, y, 0f));
    }

    public static void AnimateTranslationSpring(UIElement el, float toX, float toY, bool isSettle = false)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        var vis = ElementCompositionPreview.GetElementVisual(el);
        var c = vis.Compositor;

        var spring = isSettle ? CreateSettleSpring(c) : CreateReorderSpring(c);
        spring.FinalValue = new Vector3(toX, toY, 0f);
        vis.StartAnimation("Translation", spring);
    }

    public static void AnimateScale(FrameworkElement el, float toScale, double durationMs)
    {
        EnsureCenterPoint(el);
        var vis = ElementCompositionPreview.GetElementVisual(el);
        var c = vis.Compositor;
        var anim = c.CreateVector3KeyFrameAnimation();
        anim.InsertKeyFrame(1f, new Vector3(toScale, toScale, 1f), CreateFastOutSlowIn(c));
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        vis.StartAnimation("Scale", anim);
    }

    public static void AttachPressSquash(FrameworkElement el, float downScale = 0.965f)
    {
        el.SizeChanged += (_, _) => EnsureCenterPoint(el);
        el.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(el).Properties.IsLeftButtonPressed)
                AnimateScale(el, downScale, PressSquashMs);
        }), handledEventsToo: true);
        el.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
            AnimateScale(el, 1f, FastStateMs)), handledEventsToo: true);
        el.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) =>
            AnimateScale(el, 1f, FastStateMs)), handledEventsToo: true);
        el.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) =>
            AnimateScale(el, 1f, FastStateMs)), handledEventsToo: true);
    }

    public static void AnimateSlideAndFade(
        UIElement el,
        float fromX,
        float toX,
        float fromOpacity,
        float toOpacity,
        double durationMs = SubPageDurationMs,
        bool easeOut = true,
        Action? onCompleted = null)
    {
        // Keep XAML UIElement.Opacity at 1.0 so it never multiplies Composition Visual.Opacity down to 0.
        el.Opacity = 1.0;
        ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        var vis = ElementCompositionPreview.GetElementVisual(el);
        var c = vis.Compositor;
        var ease = easeOut ? CreateFastOutSlowIn(c) : CreateSlowOutFastIn(c);
        var dur = TimeSpan.FromMilliseconds(durationMs);

        vis.StopAnimation("Translation");
        vis.StopAnimation("Opacity");
        vis.Properties.InsertVector3("Translation", new Vector3(fromX, 0f, 0f));
        vis.Opacity = fromOpacity;

        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        var tx = c.CreateVector3KeyFrameAnimation();
        tx.InsertKeyFrame(0f, new Vector3(fromX, 0f, 0f));
        tx.InsertKeyFrame(1f, new Vector3(toX, 0f, 0f), ease);
        tx.Duration = dur;

        var op = c.CreateScalarKeyFrameAnimation();
        op.InsertKeyFrame(0f, fromOpacity);
        op.InsertKeyFrame(1f, toOpacity, ease);
        op.Duration = dur;

        vis.StartAnimation("Translation", tx);
        vis.StartAnimation("Opacity", op);
        batch.End();
        if (onCompleted is not null)
            batch.Completed += (_, _) => onCompleted();
    }

    public static void AnimateRemoveExit(FrameworkElement el, Action onCompleted)
    {
        EnsureCenterPoint(el);
        var vis = ElementCompositionPreview.GetElementVisual(el);
        var c = vis.Compositor;
        var ease = CreateSlowOutFastIn(c);
        var dur = TimeSpan.FromMilliseconds(RemoveExitMs);

        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        var sc = c.CreateVector3KeyFrameAnimation();
        sc.InsertKeyFrame(1f, new Vector3(0.86f, 0.86f, 1f), ease);
        sc.Duration = dur;

        var op = c.CreateScalarKeyFrameAnimation();
        op.InsertKeyFrame(1f, 0f, ease);
        op.Duration = dur;

        vis.StartAnimation("Scale", sc);
        vis.StartAnimation("Opacity", op);
        batch.End();
        batch.Completed += (_, _) => onCompleted();
    }
}
