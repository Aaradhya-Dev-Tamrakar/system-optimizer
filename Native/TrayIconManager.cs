using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using WinGovernor.Services;

namespace WinGovernor.Native
{
    public class TrayIconManager : IDisposable
    {
        private const int WM_USER = 0x0400;
        private const int WM_TRAYICON = WM_USER + 102;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;
        private const int NIN_BALLOONUSERCLICK = WM_USER + 5;

        private const uint NIM_ADD = 0x00000000;
        private const uint NIM_MODIFY = 0x00000001;
        private const uint NIM_DELETE = 0x00000002;

        private const uint NIF_MESSAGE = 0x00000001;
        private const uint NIF_ICON = 0x00000002;
        private const uint NIF_TIP = 0x00000004;
        private const uint NIF_INFO = 0x00000010;
        private const uint NIIF_USER = 0x00000004; // the app's own icon
        private const uint NIIF_LARGE_ICON = 0x00000020;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpdata);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr LoadImage(IntPtr hinst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern int ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, int nIcons);

        [DllImport("user32.dll", EntryPoint = "LoadIconW")]
        private static extern IntPtr Win32LoadIcon(IntPtr hInstance, IntPtr lpIconName);

        private const int SM_CXSMICON = 49;

        private readonly Window _window;
        private IntPtr _hWnd;
        private IntPtr _hIcon;
        private IntPtr _notifyIcon;
        private bool _isAdded;
        private ContextMenu _contextMenu;
        private HwndSource? _hwndSource;

        public event Action? OnQuickCleanRequested;
        public event Action<BoostProfile>? OnProfileRequested;
        public event Action? OnNotificationClicked;

        private TextBlock _statusText = new();
        private readonly System.Collections.Generic.Dictionary<BoostProfile, MenuItem> _profileItems = new();
        private BoostProfile _activeProfile = BoostProfile.None;
        private double _cpu = -1, _ram;

        public TrayIconManager(Window window)
        {
            _window = window;
            _contextMenu = CreateContextMenu();
            // A closed ContextMenu is outside every logical tree and misses theme resource updates, so rebuild it.
            ThemeService.ThemeChanged += OnThemeChanged;
        }

        private void OnThemeChanged(AppTheme _)
        {
            _contextMenu.IsOpen = false;
            _statusText = new TextBlock();
            _profileItems.Clear();
            _contextMenu = CreateContextMenu();
        }

        public void Initialize()
        {
            _hWnd = new WindowInteropHelper(_window).EnsureHandle();
            _hwndSource = HwndSource.FromHwnd(_hWnd);
            _hwndSource?.AddHook(WndProc);

            _hIcon = LoadIcon(GetSystemMetrics(SM_CXSMICON));
            AddTrayIcon();
        }

        private static IntPtr LoadIcon(int size)
        {
            try
            {
                if (size <= 0) size = 16;
                IntPtr icon = IntPtr.Zero;

                // 1. Primary: Assets folder in BaseDirectory
                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "icon.ico");
                if (File.Exists(iconPath))
                {
                    icon = LoadImage(IntPtr.Zero, iconPath, 1 /*IMAGE_ICON*/, size, size, 0x00000010 /*LR_LOADFROMFILE*/);
                    if (icon != IntPtr.Zero) return icon;
                }

                // 2. Fallback: Search parent directories (useful during dev / test runs)
                string? dir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 4 && dir != null; i++)
                {
                    string candidate = Path.Combine(dir, "Assets", "icon.ico");
                    if (File.Exists(candidate))
                    {
                        icon = LoadImage(IntPtr.Zero, candidate, 1, size, size, 0x00000010);
                        if (icon != IntPtr.Zero) return icon;
                    }
                    dir = Directory.GetParent(dir)?.FullName;
                }

                // 3. Fallback: Extract from embedded WPF resource safely
                try
                {
                    var sri = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"));
                    if (sri != null)
                    {
                        string tempFile = Path.Combine(Path.GetTempPath(), $"GovernorTray_{Guid.NewGuid():N}.ico");
                        try
                        {
                            using (var src = sri.Stream)
                            using (var dst = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                src.CopyTo(dst);
                            }

                            icon = LoadImage(IntPtr.Zero, tempFile, 1, size, size, 0x00000010 /*LR_LOADFROMFILE*/);
                        }
                        finally
                        {
                            try
                            {
                                if (File.Exists(tempFile)) File.Delete(tempFile);
                            }
                            catch { }
                        }

                        if (icon != IntPtr.Zero) return icon;
                    }
                }
                catch { }

                // 4. Fallback: Extract embedded icon from executable PE resource
                string? procPath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(procPath) && File.Exists(procPath))
                {
                    ExtractIconEx(procPath, 0, out IntPtr hLarge, out IntPtr hSmall, 1);
                    icon = hSmall != IntPtr.Zero ? hSmall : hLarge;
                    if (hLarge != IntPtr.Zero && hLarge != icon)
                    {
                        DestroyIcon(hLarge);
                    }
                    if (icon != IntPtr.Zero) return icon;
                }

                // 5. Ultimate fallback: System application icon
                return Win32LoadIcon(IntPtr.Zero, (IntPtr)32512 /* IDI_APPLICATION */);
            }
            catch { return IntPtr.Zero; }
        }

        private void AddTrayIcon()
        {
            uint flags = NIF_MESSAGE | NIF_TIP;
            if (_hIcon != IntPtr.Zero)
            {
                flags |= NIF_ICON;
            }

            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                hWnd = _hWnd,
                uID = 1001,
                uFlags = flags,
                uCallbackMessage = WM_TRAYICON,
                hIcon = _hIcon,
                szTip = "WinGovernor — High-Perf System Optimizer"
            };

            _isAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        }

        public void UpdateTooltip(string tooltip)
        {
            if (!_isAdded) return;
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                hWnd = _hWnd,
                uID = 1001,
                uFlags = NIF_TIP,
                szTip = tooltip.Length > 127 ? tooltip.Substring(0, 127) : tooltip
            };
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }

        /// <summary>Shows a Windows notification, for when the window is hidden. Clicking it raises <see cref="OnNotificationClicked"/>.</summary>
        public void Notify(string title, string text)
        {
            if (!_isAdded) return;
            if (_notifyIcon == IntPtr.Zero) _notifyIcon = LoadIcon(64); // the size Windows draws at 150% scaling; it shrinks 128 and 256 with jagged edges. shortcut: slightly soft above 150%, pick by DPI if that matters
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                hWnd = _hWnd,
                uID = 1001,
                uFlags = NIF_INFO,
                szInfoTitle = title,
                szInfo = text,
                dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON,
                hBalloonIcon = _notifyIcon
            };
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }

        private static readonly (BoostProfile Profile, string Name, string Glyph)[] Profiles =
        [
            (BoostProfile.None, "Standard (no boost)", ""),
            (BoostProfile.GameMode, "Game Boost", ""),
            (BoostProfile.WorkMode, "Work / Dev Boost", ""),
            (BoostProfile.StudyMode, "Study Mode", ""),
            (BoostProfile.CallMode, "Online Call Boost", ""),
            (BoostProfile.IdleMode, "Idle State Boost", ""),
        ];

        private ContextMenu CreateContextMenu()
        {
            var menu = new ContextMenu();
            menu.SetResourceReference(FrameworkElement.StyleProperty, "TrayMenu");

            var header = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            header.Children.Add(new TextBlock { Text = "WinGovernor", FontWeight = FontWeights.SemiBold });
            _statusText.FontSize = 11.5;
            _statusText.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            header.Children.Add(_statusText);
            // Status row: display only, never clickable or focusable.
            menu.Items.Add(Item(header, "", null, i => { i.IsHitTestVisible = false; i.Focusable = false; }));
            menu.Items.Add(Separator());

            menu.Items.Add(Item("Open WinGovernor", "", ShowWindow, i => i.FontWeight = FontWeights.SemiBold));
            menu.Items.Add(Item("Quick RAM Clean", "", () => OnQuickCleanRequested?.Invoke()));

            var boost = Item("Boost profile", "", null);
            foreach (var (profile, name, glyph) in Profiles)
            {
                var item = Item(name, glyph, () => OnProfileRequested?.Invoke(profile));
                _profileItems[profile] = item;
                boost.Items.Add(item);
            }
            menu.Items.Add(boost);
            menu.Items.Add(Separator());

            menu.Items.Add(Item("Exit", "", () =>
            {
                Dispose();
                Application.Current.Shutdown();
            }));

            SetActiveProfile(_activeProfile);
            return menu;
        }

        private static MenuItem Item(object header, string glyph, Action? onClick, Action<MenuItem>? configure = null)
        {
            var item = new MenuItem { Header = header, Tag = glyph };
            item.SetResourceReference(FrameworkElement.StyleProperty, "TrayMenuItem");
            if (onClick != null) item.Click += (s, e) => onClick();
            configure?.Invoke(item);
            return item;
        }

        private static Separator Separator()
        {
            var sep = new Separator();
            sep.SetResourceReference(FrameworkElement.StyleProperty, "TraySeparator");
            return sep;
        }

        /// <summary>Checks the active profile in the Boost submenu and refreshes the status row.</summary>
        public void SetActiveProfile(BoostProfile profile)
        {
            _activeProfile = profile;
            foreach (var (p, item) in _profileItems) item.IsChecked = p == profile;
            RefreshStatus();
        }

        /// <summary>Live CPU/RAM for the status row and the tray tooltip.</summary>
        public void UpdateStatus(double cpu, double ramPercent)
        {
            _cpu = cpu;
            _ram = ramPercent;
            RefreshStatus();
            UpdateTooltip($"WinGovernor — {ModeName(_activeProfile)} · CPU {cpu:F0}% · RAM {ramPercent:F0}%");
        }

        private void RefreshStatus() =>
            _statusText.Text = _cpu < 0
                ? ModeName(_activeProfile)
                : $"{ModeName(_activeProfile)} · CPU {_cpu:F0}% · RAM {_ram:F0}%";

        private static string ModeName(BoostProfile profile) =>
            profile == BoostProfile.None ? "Standard" : Array.Find(Profiles, x => x.Profile == profile).Name;

        private void ShowWindow()
        {
            _window.Show();
            _window.WindowState = WindowState.Normal;
            _window.Activate();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_TRAYICON)
            {
                int mouseMsg = lParam.ToInt32();
                if (mouseMsg == WM_LBUTTONUP)
                {
                    ShowWindow();
                    handled = true;
                }
                else if (mouseMsg == NIN_BALLOONUSERCLICK)
                {
                    OnNotificationClicked?.Invoke();
                    handled = true;
                }
                else if (mouseMsg == WM_RBUTTONUP)
                {
                    SetForegroundWindow(_hWnd);
                    _contextMenu.IsOpen = true;
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                ThemeService.ThemeChanged -= OnThemeChanged;
                if (_hwndSource != null)
                {
                    try
                    {
                        _hwndSource.RemoveHook(WndProc);
                    }
                    catch { }
                    _hwndSource = null;
                }
            }

            if (_isAdded)
            {
                var data = new NOTIFYICONDATA
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                    hWnd = _hWnd,
                    uID = 1001
                };
                Shell_NotifyIcon(NIM_DELETE, ref data);
                _isAdded = false;
            }

            if (_hIcon != IntPtr.Zero)
            {
                DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
            }

            if (_notifyIcon != IntPtr.Zero)
            {
                DestroyIcon(_notifyIcon);
                _notifyIcon = IntPtr.Zero;
            }
        }

        ~TrayIconManager()
        {
            Dispose(false);
        }
    }
}
