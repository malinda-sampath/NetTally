using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NetTally
{
    /// <summary>
    /// Dark colour palette and a few theming helpers. The accent colours match the tray icon
    /// (blue download arrow, amber upload arrow) drawn in AppIcon.cs.
    /// </summary>
    internal static class Theme
    {
        public static readonly Color Window = Color.FromArgb(22, 27, 36);
        public static readonly Color Header = Color.FromArgb(17, 22, 30);
        public static readonly Color RowEven = Color.FromArgb(28, 35, 47);
        public static readonly Color RowOdd = Color.FromArgb(24, 30, 41);
        public static readonly Color RowSelected = Color.FromArgb(37, 54, 77);
        public static readonly Color Bar = Color.FromArgb(56, 189, 248);   // usage bar / download accent
        public static readonly Color Amber = Color.FromArgb(251, 191, 36);  // upload accent
        public static readonly Color Text = Color.FromArgb(228, 232, 238);
        public static readonly Color TextDim = Color.FromArgb(143, 154, 170);
        public static readonly Color DownText = Color.FromArgb(125, 202, 246);
        public static readonly Color UpText = Color.FromArgb(243, 202, 123);
        public static readonly Color Grid = Color.FromArgb(42, 52, 68);
        public static readonly Color Control = Color.FromArgb(37, 45, 59);
        public static readonly Color ControlChecked = Color.FromArgb(41, 74, 110);

        /// <summary>Semi-transparent fill for the in-row usage bar.</summary>
        public static Color BarFill { get { return Color.FromArgb(48, Bar); } }

        /// <summary>Paints the window's title bar dark on Windows 10 1809+ / Windows 11.</summary>
        public static void ApplyDarkTitleBar(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            int on = 1;
            try
            {
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE on current builds; 19 on 1809/1903.
                if (DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref on, sizeof(int));
            }
            catch (DllNotFoundException)
            {
                // dwmapi missing (very old/!desktop) -- the title bar just stays light.
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
