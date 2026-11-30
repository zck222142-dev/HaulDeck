using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HaulDeck.UI.Pages
{
    public abstract class PageBase : UserControl
    {
        protected readonly MainWindow Main;
        private DispatcherTimer _timer;

        protected PageBase(MainWindow main)
        {
            Main = main;
            Loaded += (_, __) => { OnShown(); Refresh(); };
            Unloaded += (_, __) => { _timer?.Stop(); OnHidden(); };
        }

        /// <summary>Hook service events here.</summary>
        protected virtual void OnShown() { }

        /// <summary>Unhook service events here.</summary>
        protected virtual void OnHidden() { }

        /// <summary>Redraw dynamic parts. Always runs on the UI thread.</summary>
        protected virtual void Refresh() { }

        /// <summary>Use as a service event handler: marshals to the UI thread and refreshes.</summary>
        protected void RefreshSoon()
        {
            if (Dispatcher.CheckAccess()) Refresh();
            else Dispatcher.BeginInvoke(new Action(Refresh));
        }

        /// <summary>Calls Refresh on a timer (for things that change without an event).</summary>
        protected void RefreshEvery(TimeSpan interval)
        {
            _timer = new DispatcherTimer { Interval = interval };
            _timer.Tick += (_, __) => Refresh();
            _timer.Start();
        }

        protected void Navigate(UIElement page) => Main.Show(page);
    }
}
