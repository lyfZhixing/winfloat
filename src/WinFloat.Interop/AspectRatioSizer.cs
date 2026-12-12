using System.Runtime.InteropServices;

namespace WinFloat.Interop;

/// <summary>
/// Adjusts WM_SIZING rectangles to strictly preserve the captured content aspect ratio
/// while enforcing sensible minimum window dimensions.
/// </summary>
public sealed class AspectRatioSizer
{
    public const int WMSZ_LEFT = 1;
    public const int WMSZ_RIGHT = 2;
    public const int WMSZ_TOP = 3;
    public const int WMSZ_TOPLEFT = 4;
    public const int WMSZ_TOPRIGHT = 5;
    public const int WMSZ_BOTTOM = 6;
    public const int WMSZ_BOTTOMLEFT = 7;
    public const int WMSZ_BOTTOMRIGHT = 8;

    private double _aspectRatio = 16.0 / 9.0;

    public int MinWidth { get; set; } = 160;
    public int MinHeight { get; set; } = 90;

    public double AspectRatio
    {
        get => _aspectRatio;
        set
        {
            if (double.IsFinite(value) && value > 0.05)
            {
                _aspectRatio = value;
            }
        }
    }

    public void SetAspectRatioFromSize(double width, double height)
    {
        if (width > 0 && height > 0)
        {
            AspectRatio = width / height;
        }
    }

    /// <summary>
    /// Mutates the Win32 RECT pointed to by <paramref name="lParam"/> during a WM_SIZING message.
    /// </summary>
    public unsafe void Apply(nint wParam, nint lParam)
    {
        if (lParam == 0)
        {
            return;
        }

        var rectPtr = (NativeMethods.RECT*)lParam;
        *rectPtr = ComputeAdjustedRect((int)wParam, *rectPtr);
    }

    /// <summary>Computes an aspect-ratio-locked rectangle for the specified WMSZ_* resize edge.</summary>
    public NativeMethods.RECT ComputeAdjustedRect(int edge, NativeMethods.RECT rect)
    {
        double aspect = _aspectRatio;
        int width = Math.Max(MinWidth, rect.Width);
        int height = Math.Max(MinHeight, rect.Height);

        // Enforce minimum dimensions consistent with aspect ratio.
        if (width / aspect < MinHeight)
        {
            width = (int)Math.Ceiling(MinHeight * aspect);
        }

        if (height * aspect < MinWidth)
        {
            height = (int)Math.Ceiling(MinWidth / aspect);
        }

        switch (edge)
        {
            case WMSZ_LEFT:
                height = Math.Max(MinHeight, (int)Math.Round(width / aspect));
                rect.Left = rect.Right - width;
                rect.Bottom = rect.Top + height;
                break;

            case WMSZ_RIGHT:
                height = Math.Max(MinHeight, (int)Math.Round(width / aspect));
                rect.Right = rect.Left + width;
                rect.Bottom = rect.Top + height;
                break;

            case WMSZ_TOP:
                width = Math.Max(MinWidth, (int)Math.Round(height * aspect));
                rect.Top = rect.Bottom - height;
                rect.Right = rect.Left + width;
                break;

            case WMSZ_BOTTOM:
                width = Math.Max(MinWidth, (int)Math.Round(height * aspect));
                rect.Bottom = rect.Top + height;
                rect.Right = rect.Left + width;
                break;

            case WMSZ_TOPLEFT:
                height = Math.Max(MinHeight, (int)Math.Round(width / aspect));
                rect.Left = rect.Right - width;
                rect.Top = rect.Bottom - height;
                break;

            case WMSZ_TOPRIGHT:
                height = Math.Max(MinHeight, (int)Math.Round(width / aspect));
                rect.Right = rect.Left + width;
                rect.Top = rect.Bottom - height;
                break;

            case WMSZ_BOTTOMLEFT:
                height = Math.Max(MinHeight, (int)Math.Round(width / aspect));
                rect.Left = rect.Right - width;
                rect.Bottom = rect.Top + height;
                break;

            case WMSZ_BOTTOMRIGHT:
                height = Math.Max(MinHeight, (int)Math.Round(width / aspect));
                rect.Right = rect.Left + width;
                rect.Bottom = rect.Top + height;
                break;
        }

        return rect;
    }
}
