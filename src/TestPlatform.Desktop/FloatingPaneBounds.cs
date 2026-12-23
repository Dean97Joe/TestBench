using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TestPlatform;

// AvalonDock uses native top-level windows. Apply limits in screen pixels before
// Windows commits a move, including keyboard moves and the first drag out of a pane.
internal sealed class FloatingPaneBounds
{
    const int WmWindowPosChanging = 0x0046, WmMoving = 0x0216, WmSizing = 0x0214;
    const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 16;
    readonly Window owner;
    readonly FrameworkElement host;
    readonly Window pane;
    HwndSource? source;
    Bounds? previous;

    [StructLayout(LayoutKind.Sequential)]
    struct Bounds
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;

        public readonly Bounds Fit(int x, int y, int width, int height)
        {
            width = Math.Clamp(width, 1, Width);
            height = Math.Clamp(height, 1, Height);
            x = Math.Clamp(x, Left, Right - width);
            y = Math.Clamp(y, Top, Bottom - height);
            return new Bounds { Left = x, Top = y, Right = x + width, Bottom = y + height };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPos
    {
        public nint Handle, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint hwnd, out Bounds rect);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    public static void Attach(Window owner, FrameworkElement host, Window pane)
        => _ = new FloatingPaneBounds(owner, host, pane);

    FloatingPaneBounds(Window owner, FrameworkElement host, Window pane)
    {
        this.owner = owner;
        this.host = host;
        this.pane = pane;
        pane.Closed += Detach;
        if (new WindowInteropHelper(pane).Handle == 0) pane.SourceInitialized += Initialize;
        else Initialize(null, EventArgs.Empty);
    }

    void Initialize(object? sender, EventArgs e)
    {
        source = HwndSource.FromHwnd(new WindowInteropHelper(pane).Handle);
        source?.AddHook(Filter);
        owner.LocationChanged += Refit;
        owner.StateChanged += Refit;
        host.SizeChanged += Refit;
        pane.IsVisibleChanged += VisibilityChanged;
        Refit(null, EventArgs.Empty);
    }

    void Detach(object? sender, EventArgs e)
    {
        owner.LocationChanged -= Refit;
        owner.StateChanged -= Refit;
        host.SizeChanged -= Refit;
        pane.IsVisibleChanged -= VisibilityChanged;
        if (source is { IsDisposed: false }) source.RemoveHook(Filter);
    }

    void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (pane.IsVisible) Refit(null, EventArgs.Empty);
    }

    Bounds? Workspace()
    {
        if (!host.IsVisible || owner.WindowState == WindowState.Minimized || PresentationSource.FromVisual(host) == null)
            return null;
        var start = host.PointToScreen(new Point());
        var end = host.PointToScreen(new Point(host.ActualWidth, host.ActualHeight));
        var area = new Bounds
        {
            Left = (int)Math.Ceiling(start.X), Top = (int)Math.Ceiling(start.Y),
            Right = (int)Math.Floor(end.X), Bottom = (int)Math.Floor(end.Y)
        };
        return area.Width > 0 && area.Height > 0 ? area : null;
    }

    void Refit(object? sender, EventArgs e)
    {
        if (source is not { IsDisposed: false } || Workspace() is not { } area ||
            !GetWindowRect(source.Handle, out var rect)) return;
        var old = previous ?? area;
        previous = area;
        var fit = area.Fit(rect.Left + area.Left - old.Left, rect.Top + area.Top - old.Top, rect.Width, rect.Height);
        if (!rect.Equals(fit))
            SetWindowPos(source.Handle, 0, fit.Left, fit.Top, fit.Width, fit.Height, NoZOrder | NoActivate);
    }

    nint Filter(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is not (WmWindowPosChanging or WmMoving or WmSizing) || lParam == 0 ||
            Workspace() is not { } area) return 0;
        if (message == WmWindowPosChanging)
        {
            var pos = Marshal.PtrToStructure<WindowPos>(lParam);
            if ((pos.Flags & (NoMove | NoSize)) == (NoMove | NoSize) || !GetWindowRect(hwnd, out var rect)) return 0;
            var fit = area.Fit((pos.Flags & NoMove) != 0 ? rect.Left : pos.X,
                (pos.Flags & NoMove) != 0 ? rect.Top : pos.Y,
                (pos.Flags & NoSize) != 0 ? rect.Width : pos.Width,
                (pos.Flags & NoSize) != 0 ? rect.Height : pos.Height);
            if (rect.Left != fit.Left || rect.Top != fit.Top) pos.Flags &= ~NoMove;
            if (rect.Width != fit.Width || rect.Height != fit.Height) pos.Flags &= ~NoSize;
            (pos.X, pos.Y, pos.Width, pos.Height) = (fit.Left, fit.Top, fit.Width, fit.Height);
            Marshal.StructureToPtr(pos, lParam, false);
            return 0;
        }

        var next = Marshal.PtrToStructure<Bounds>(lParam);
        if (message == WmMoving)
            next = area.Fit(next.Left, next.Top, next.Width, next.Height);
        else
        {
            next.Left = Math.Max(area.Left, next.Left);
            next.Top = Math.Max(area.Top, next.Top);
            next.Right = Math.Min(area.Right, next.Right);
            next.Bottom = Math.Min(area.Bottom, next.Bottom);
        }
        Marshal.StructureToPtr(next, lParam, false);
        // Keep the message visible to AvalonDock's drag and drop handler.
        return 0;
    }
}
