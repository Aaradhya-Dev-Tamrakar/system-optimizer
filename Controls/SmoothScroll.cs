using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WinGovernor.Controls
{
    /// <summary>
    /// Eased mouse-wheel scrolling. Attach to a ScrollViewer, or to a control that hosts one (DataGrid):
    /// <c>controls:SmoothScroll.IsEnabled="True"</c>. An inner scroll area that can still move in the
    /// wheel direction keeps the wheel; once it hits its top or bottom the outer area takes over.
    /// </summary>
    public static class SmoothScroll
    {
        // Exponential ease time constant; offset settles in about 3x this (~150 ms).
        private const double TauSeconds = 0.05;

        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(SmoothScroll),
                new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
        public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

        private sealed class State
        {
            public double Target;
            public double LastSet = double.NaN;
            public TimeSpan LastFrame;
            public EventHandler? Tick;
        }

        private static readonly ConditionalWeakTable<ScrollViewer, State> States = new();

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement el) return;
            el.PreviewMouseWheel -= OnPreviewMouseWheel;
            if ((bool)e.NewValue) el.PreviewMouseWheel += OnPreviewMouseWheel;
        }

        private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var host = (DependencyObject)sender;
            var sv = host as ScrollViewer ?? FindDescendant<ScrollViewer>(host);
            if (sv == null || sv.ScrollableHeight <= 0) return;

            if (InnerCanScroll(e.OriginalSource as DependencyObject, sv, e.Delta)) return;

            double step = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines * 16.0 : sv.ViewportHeight;
            var st = States.GetOrCreateValue(sv);
            double from = st.Tick != null ? st.Target : sv.VerticalOffset;
            st.Target = Math.Clamp(from - e.Delta / 120.0 * step, 0, sv.ScrollableHeight);
            e.Handled = true;

            // Honour the Windows "Show animations in Windows" setting.
            if (!SystemParameters.ClientAreaAnimation)
            {
                sv.ScrollToVerticalOffset(st.Target);
                return;
            }

            if (st.Tick != null) return;
            st.LastSet = sv.VerticalOffset;
            st.LastFrame = TimeSpan.Zero;
            st.Tick = (_, args) => Step(sv, st, ((RenderingEventArgs)args).RenderingTime);
            CompositionTarget.Rendering += st.Tick;
        }

        private static void Step(ScrollViewer sv, State st, TimeSpan now)
        {
            // Stop if the user moved the view another way (scrollbar drag, keyboard) mid-animation.
            if (Math.Abs(sv.VerticalOffset - st.LastSet) > 1.0 || !sv.IsLoaded) { Stop(st); return; }
            if (now == st.LastFrame) return; // Rendering can fire twice per frame.

            double dt = st.LastFrame == TimeSpan.Zero ? 1.0 / 60 : (now - st.LastFrame).TotalSeconds;
            st.LastFrame = now;

            double target = Math.Min(st.Target, sv.ScrollableHeight);
            double diff = target - sv.VerticalOffset;
            double next = Math.Abs(diff) < 0.5 ? target : sv.VerticalOffset + diff * (1 - Math.Exp(-dt / TauSeconds));

            sv.ScrollToVerticalOffset(next);
            st.LastSet = next;
            if (next == target) Stop(st);
        }

        private static void Stop(State st)
        {
            if (st.Tick == null) return;
            CompositionTarget.Rendering -= st.Tick;
            st.Tick = null;
        }

        /// <summary>True if a scroll area between the wheel source and <paramref name="outer"/> can still move that way.</summary>
        private static bool InnerCanScroll(DependencyObject? source, ScrollViewer outer, int delta)
        {
            for (var d = source; d != null && d != outer; d = Parent(d))
            {
                if (d is ScrollViewer inner && inner.ScrollableHeight > 0 &&
                    (delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight))
                    return true;
            }
            return false;
        }

        private static DependencyObject? Parent(DependencyObject d) =>
            d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

        private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) return match;
                if (FindDescendant<T>(child) is T deeper) return deeper;
            }
            return null;
        }
    }
}
