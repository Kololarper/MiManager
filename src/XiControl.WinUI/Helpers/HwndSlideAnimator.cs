using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using XiControl.Extensions;

namespace XiControl.WinUI.Helpers;

/// <summary>
/// VSync-synchronized Win32 <c>HWND</c> motion &amp; morph animator driven strictly by <see cref="CompositionTarget.Rendering"/>
/// with a watchdog-only <see cref="DispatcherQueueTimer"/> backup (zero beat-frequency jitter between VSync and timer ticks).
/// Animates position (X, Y), dimensions (Width, Height), and opacity (Alpha) as one unified DWM surface.
/// </summary>
public sealed class HwndSlideAnimator : IDisposable
{
    private static readonly double ExpNorm9 = 1.0 - Math.Pow(2.0, -9.0);

    private readonly nint _hwnd;
    private readonly UIElement _keepAliveElement;
    private readonly Action<int, int>? _onResized;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _watchdogTimer;

    private bool _running;
    private bool _disposed;
    private int _stepQueued;
    private long _startTimestamp;
    private long _lastStepTimestamp;
    private double _durationMs;

    private int _fromX, _toX, _currentX;
    private int _fromY, _toY, _currentY;
    private int _fromW, _toW, _currentW;
    private int _fromH, _toH, _currentH;
    private byte _fromAlpha = 255, _toAlpha = 255, _currentAlpha = 255;

    private bool _easeOut;
    private bool _easeInOut;
    private bool _behindTaskbar;
    private bool _anchorBottom;
    private int _anchorBottomY;
    private bool _preserveCenterX;
    private nint _hMon;
    private Action? _onCompleted;

    public bool IsAnimating => _running;
    public int CurrentX => _currentX;
    public int CurrentY => _currentY;
    public int CurrentWidthPx => _currentW;
    public int CurrentHeightPx => _currentH;
    public byte CurrentAlpha => _currentAlpha;
    public int TargetY => _toY;

    public HwndSlideAnimator(Window window, UIElement keepAliveElement, Action<int, int>? onResized = null)
    {
        _hwnd = WindowInterop.GetHwnd(window);
        _keepAliveElement = keepAliveElement;
        _onResized = onResized;
        _dispatcher = window.DispatcherQueue;

        // Watchdog-only fallback (~60Hz) that ONLY advances if VSync rendering stalls (e.g. off-screen occluded start)
        _watchdogTimer = _dispatcher.CreateTimer();
        _watchdogTimer.Interval = TimeSpan.FromMilliseconds(16);
        _watchdogTimer.IsRepeating = true;
        _watchdogTimer.Tick += (_, _) =>
        {
            if (!_running) return;
            double sinceLastMs = (Stopwatch.GetTimestamp() - _lastStepTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (sinceLastMs >= 22.0)
                StepFrame();
        };
    }

    public void SetPositionAndSize(
        int x,
        int y,
        int widthPx,
        int heightPx,
        bool behindTaskbar = false,
        nint hMon = 0,
        byte alpha = 255)
    {
        Stop();
        _anchorBottom = false;
        _currentX = _toX = x;
        _currentY = _toY = y;
        _currentW = _toW = widthPx;
        _currentH = _toH = heightPx;
        _behindTaskbar = behindTaskbar;
        _hMon = hMon;

        if (_currentAlpha != alpha)
        {
            _currentAlpha = alpha;
            WindowInterop.SetWindowAlpha(_hwnd, alpha);
        }
        WindowInterop.MoveAndResizeFast(_hwnd, x, y, widthPx, heightPx, behindTaskbar, hMon);
        _onResized?.Invoke(_currentW, _currentH);
    }

    /// <summary>
    /// Smoothly morphs the visible window's position and size from its current dimensions to new target dimensions
    /// (preserving current velocity/trajectory if already mid-flight!).
    /// </summary>
    public void SmoothTransitionTo(
        int toX,
        int toY,
        int toWidthPx,
        int toHeightPx,
        double durationMs = 195,
        bool behindTaskbar = false,
        nint hMon = 0)
    {
        if (_disposed) return;

        int startX = _currentX == 0 && _currentW == 0 ? toX : _currentX;
        int startY = _currentY == 0 && _currentH == 0 ? toY : _currentY;
        int startW = _currentW > 0 ? _currentW : toWidthPx;
        int startH = _currentH > 0 ? _currentH : toHeightPx;

        AnimateCore(
            startX, toX,
            startY, toY,
            startW, toWidthPx,
            startH, toHeightPx,
            _currentAlpha, 255,
            durationMs, easeOut: true,
            behindTaskbar, hMon, onCompleted: null);
    }

    /// <summary>
    /// Expands or contracts the window's height smoothly while keeping its bottom edge pixel-locked to
    /// <paramref name="bottomY"/> on every VSync frame (never touching DWM Z-order).
    /// </summary>
    public void MorphHeightAnchored(
        int x,
        int bottomY,
        int widthPx,
        int toHeightPx,
        double durationMs = 230,
        bool easeOut = true,
        Action? onCompleted = null,
        bool easeInOut = false)
    {
        if (_disposed) return;

        bool liveOk = false;
        int liveX = 0, liveY = 0, liveW = 0, liveH = 0;
        if (!_running && WindowInterop.TryGetWindowRectPx(_hwnd, out liveX, out liveY, out liveW, out liveH))
        {
            liveOk = true;
            _currentX = liveX;
            _currentY = liveY;
            _currentW = liveW;
            _currentH = liveH;
        }

        int fromH = _currentH > 0 ? _currentH : toHeightPx;
        int fromW = _currentW > 0 ? _currentW : widthPx;
        int fromX = _currentW > 0 ? _currentX : x;
        int fromY = bottomY - fromH;
        int toY = bottomY - toHeightPx;
        bool alreadyAtStart = liveOk && liveX == fromX && liveY == fromY && liveW == fromW && liveH == fromH;

        AnimateCore(
            fromX, x,
            fromY, toY,
            fromW, widthPx,
            fromH, toHeightPx,
            _currentAlpha, 255,
            durationMs, easeOut,
            behindTaskbar: false, hMon: 0, onCompleted,
            anchorBottom: true, anchorBottomY: bottomY, noZOrder: true, easeInOut: easeInOut,
            skipInitialMoveIfUnchanged: alreadyAtStart);
    }

    public void AdjustTargetSizeAndRestY(int x, int newToY, int newWidthPx, int newHeightPx, bool behindTaskbar = false, nint hMon = 0)
    {
        if (_disposed) return;
        _behindTaskbar = behindTaskbar;
        _hMon = hMon;

        if (_running)
        {
            _toX = x;
            _toY = newToY;
            _toW = newWidthPx;
            _toH = newHeightPx;
            _currentW = newWidthPx;
            _currentH = newHeightPx;
            WindowInterop.ResizeAndMoveFast(_hwnd, _currentX, _currentY, _currentW, _currentH);
            _onResized?.Invoke(_currentW, _currentH);
        }
        else if (_currentX != x || _currentY != newToY || _currentW != newWidthPx || _currentH != newHeightPx)
        {
            bool sizeChanged = _currentW != newWidthPx || _currentH != newHeightPx;
            _currentX = _toX = x;
            _currentY = _toY = newToY;
            _currentW = _toW = newWidthPx;
            _currentH = _toH = newHeightPx;
            WindowInterop.MoveAndResizeFast(_hwnd, x, newToY, newWidthPx, newHeightPx, behindTaskbar, hMon);
            if (sizeChanged)
                _onResized?.Invoke(_currentW, _currentH);
        }
    }

    public void SlideY(
        int x,
        int fromY,
        int toY,
        int widthPx,
        int heightPx,
        double durationMs,
        bool easeOut,
        bool continueFromCurrent = false,
        bool behindTaskbar = false,
        nint hMon = 0,
        Action? onCompleted = null) =>
        Animate(x, x, fromY, toY, 255, 255, widthPx, heightPx, durationMs, easeOut,
            continueFromCurrent, behindTaskbar, hMon, onCompleted);

    public void SlideX(
        int fromX,
        int toX,
        int y,
        int widthPx,
        int heightPx,
        double durationMs,
        bool easeOut,
        bool continueFromCurrent = false,
        bool behindTaskbar = false,
        nint hMon = 0,
        Action? onCompleted = null) =>
        Animate(fromX, toX, y, y, 255, 255, widthPx, heightPx, durationMs, easeOut,
            continueFromCurrent, behindTaskbar, hMon, onCompleted);

    public void FadeAndFloatY(
        int x,
        int fromY,
        int toY,
        byte fromAlpha,
        byte toAlpha,
        int widthPx,
        int heightPx,
        double durationMs,
        bool easeOut,
        bool continueFromCurrent = false,
        Action? onCompleted = null) =>
        Animate(x, x, fromY, toY, fromAlpha, toAlpha, widthPx, heightPx, durationMs, easeOut,
            continueFromCurrent, behindTaskbar: false, hMon: 0, onCompleted);

    public void Animate(
        int fromX,
        int toX,
        int fromY,
        int toY,
        byte fromAlpha,
        byte toAlpha,
        int widthPx,
        int heightPx,
        double durationMs,
        bool easeOut,
        bool continueFromCurrent = false,
        bool behindTaskbar = false,
        nint hMon = 0,
        Action? onCompleted = null)
    {
        if (_disposed) return;

        bool canContinue = continueFromCurrent && _running;
        int actualFromX = canContinue ? _currentX : fromX;
        int actualFromY = canContinue ? _currentY : fromY;
        int actualFromW = canContinue && _currentW > 0 ? _currentW : widthPx;
        int actualFromH = canContinue && _currentH > 0 ? _currentH : heightPx;
        byte actualFromAlpha = canContinue ? _currentAlpha : fromAlpha;

        AnimateCore(
            actualFromX, toX,
            actualFromY, toY,
            actualFromW, widthPx,
            actualFromH, heightPx,
            actualFromAlpha, toAlpha,
            durationMs, easeOut, behindTaskbar, hMon, onCompleted);
    }

    private void AnimateCore(
        int fromX, int toX,
        int fromY, int toY,
        int fromW, int toW,
        int fromH, int toH,
        byte fromAlpha, byte toAlpha,
        double durationMs,
        bool easeOut,
        bool behindTaskbar,
        nint hMon,
        Action? onCompleted,
        bool anchorBottom = false,
        int anchorBottomY = 0,
        bool noZOrder = false,
        bool easeInOut = false,
        bool skipInitialMoveIfUnchanged = false)
    {
        _onCompleted = null;

        bool alphaChanged = _currentAlpha != fromAlpha;
        _fromX = _currentX = fromX; _toX = toX;
        _fromY = _currentY = fromY; _toY = toY;
        _fromW = _currentW = fromW; _toW = toW;
        _fromH = _currentH = fromH; _toH = toH;
        _fromAlpha = _currentAlpha = fromAlpha; _toAlpha = toAlpha;

        _durationMs = Math.Max(16.0, durationMs);
        _easeOut = easeOut;
        _easeInOut = easeInOut;
        _behindTaskbar = behindTaskbar;
        _anchorBottom = anchorBottom;
        _anchorBottomY = anchorBottomY;
        _preserveCenterX = !anchorBottom && fromW != toW && Math.Abs((fromX * 2 + fromW) - (toX * 2 + toW)) <= 1;
        _hMon = hMon;
        _onCompleted = onCompleted;
        long now = Stopwatch.GetTimestamp();
        _startTimestamp = now;
        _lastStepTimestamp = now;

        if (alphaChanged)
            WindowInterop.SetWindowAlpha(_hwnd, _currentAlpha);
        if (!skipInitialMoveIfUnchanged)
        {
            if (noZOrder)
                WindowInterop.ResizeAndMoveFast(_hwnd, _currentX, _currentY, _currentW, _currentH);
            else
                WindowInterop.MoveAndResizeFast(_hwnd, _currentX, _currentY, _currentW, _currentH, _behindTaskbar, _hMon);
            if (_currentW > 0 && _currentH > 0)
                _onResized?.Invoke(_currentW, _currentH);
        }

        if (_fromX == _toX && _fromY == _toY && _fromW == _toW && _fromH == _toH && _fromAlpha == _toAlpha)
        {
            Stop();
            onCompleted?.Invoke();
            return;
        }

        if (!_running)
        {
            _running = true;
            CompositionTarget.Rendering += OnVSyncFrame;
            _watchdogTimer.Start();
        }
        _keepAliveElement.InvalidateArrange();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _onCompleted = null;
        Interlocked.Exchange(ref _stepQueued, 0);
        CompositionTarget.Rendering -= OnVSyncFrame;
        _watchdogTimer.Stop();
    }

    private void OnVSyncFrame(object? sender, object e)
    {
        if (!_running || _disposed)
        {
            Stop();
            return;
        }

        if (_anchorBottom)
        {
            // Post SetWindowPos immediately after CompositionTarget.Rendering so WM_SIZE -> XAML layout -> DComp commit align in the same VSync
            if (Interlocked.CompareExchange(ref _stepQueued, 1, 0) != 0)
                return;
            if (!_dispatcher.TryEnqueue(DispatcherQueuePriority.High, () =>
                {
                    Interlocked.Exchange(ref _stepQueued, 0);
                    StepFrame();
                }))
            {
                Interlocked.Exchange(ref _stepQueued, 0);
            }
            return;
        }

        StepFrame();
    }

    private void StepFrame()
    {
        if (!_running || _disposed)
        {
            Stop();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        _lastStepTimestamp = now;

        double elapsedMs = (now - _startTimestamp) * 1000.0 / Stopwatch.Frequency;
        double t = Math.Clamp(elapsedMs / _durationMs, 0.0, 1.0);

        // Windows 11 Fluent motion curves:
        // - S-curve (CubicEaseInOut) for anchored height expansion/contraction (zero-velocity start & landing)
        // - Entrance / Morph: normalized exponential ease-out (silky deceleration with crisp attack, never hits zero slope abruptly)
        // - Exit: smooth gravity curve t^2.4
        double eased = _easeInOut
            ? (t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) * 0.5)
            : _easeOut
                ? (1.0 - Math.Pow(2.0, -9.0 * t)) / ExpNorm9
                : Math.Pow(t, 2.4);

        int nextW;
        int nextX;
        int nextH;
        int nextY;
        if (_anchorBottom)
        {
            bool lockedX = _fromX == _toX && _fromW == _toW;
            nextW = lockedX ? _toW : (int)Math.Round(_fromW + (_toW - _fromW) * eased);
            nextX = lockedX ? _toX : (int)Math.Round(_fromX + (_toX - _fromX) * eased);
            (nextY, nextH) = DisplayGeometry.ComputeBottomAnchoredFrame(_anchorBottomY, _fromH, _toH, eased);
        }
        else
        {
            nextW = (int)Math.Round(_fromW + (_toW - _fromW) * eased);
            nextX = _preserveCenterX
                ? (int)Math.Round((_fromX + _fromW * 0.5) - nextW * 0.5)
                : (int)Math.Round(_fromX + (_toX - _fromX) * eased);
            nextH = (int)Math.Round(_fromH + (_toH - _fromH) * eased);
            nextY = (int)Math.Round(_fromY + (_toY - _fromY) * eased);
        }
        byte nextAlpha = (byte)Math.Clamp((int)Math.Round(_fromAlpha + (_toAlpha - _fromAlpha) * eased), 0, 255);

        bool sizeChanged = nextW != _currentW || nextH != _currentH;
        bool posChanged = nextX != _currentX || nextY != _currentY;

        if (sizeChanged)
        {
            _currentX = nextX;
            _currentY = nextY;
            _currentW = nextW;
            _currentH = nextH;
            // SWP_NOZORDER eliminates DWM Z-order recomputation flicker during size morphs!
            WindowInterop.ResizeAndMoveFast(_hwnd, _currentX, _currentY, _currentW, _currentH);
            _onResized?.Invoke(_currentW, _currentH);
        }
        else if (posChanged)
        {
            _currentX = nextX;
            _currentY = nextY;
            WindowInterop.MoveFast(_hwnd, _currentX, _currentY);
        }

        if (nextAlpha != _currentAlpha)
        {
            _currentAlpha = nextAlpha;
            WindowInterop.SetWindowAlpha(_hwnd, _currentAlpha);
        }

        if (t >= 1.0)
        {
            if (_anchorBottom)
                _toY = _anchorBottomY - _toH;
            if (_currentW != _toW || _currentH != _toH)
            {
                _currentX = _toX; _currentY = _toY; _currentW = _toW; _currentH = _toH;
                WindowInterop.ResizeAndMoveFast(_hwnd, _currentX, _currentY, _currentW, _currentH);
                _onResized?.Invoke(_currentW, _currentH);
            }
            else if (_currentX != _toX || _currentY != _toY)
            {
                _currentX = _toX; _currentY = _toY;
                WindowInterop.MoveFast(_hwnd, _currentX, _currentY);
            }
            if (_currentAlpha != _toAlpha)
            {
                _currentAlpha = _toAlpha;
                WindowInterop.SetWindowAlpha(_hwnd, _currentAlpha);
            }
            var cb = _onCompleted;
            Stop();
            cb?.Invoke();
            return;
        }

        _keepAliveElement.InvalidateArrange();
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
