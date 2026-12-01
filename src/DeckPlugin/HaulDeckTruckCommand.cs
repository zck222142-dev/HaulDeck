namespace Loupedeck.HaulDeckPlugin
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Every truck control as a single deck key, for people who want to place keys themselves.
    /// (Most people just use the "HaulDeck Layout" page.) Green = on, grey = off,
    /// dark red = game not connected. Touch and hold = hold the control.
    /// </summary>
    public class HaulDeckTruckCommand : PluginDynamicCommand
    {
        private readonly Dictionary<String, Boolean> _drawn = new Dictionary<String, Boolean>();
        private readonly Dictionary<String, DateTime> _touchedAt = new Dictionary<String, DateTime>();
        private Boolean _lastOnline;

        public HaulDeckTruckCommand() : base()
        {
            foreach (var a in HaulDeckActions.All)
                this.AddParameter(a.Id, a.Label, a.Group);

            HaulDeckLink.StateChanged += this.OnStateChanged;
            HaulDeckLink.EnsureStarted();
        }

        protected override void RunCommand(String actionParameter)
        {
            if (!HaulDeckActions.ById.ContainsKey(actionParameter)) return;
            lock (this._touchedAt)
            {
                if (this._touchedAt.TryGetValue(actionParameter, out var t) && (DateTime.UtcNow - t).TotalMilliseconds < 1500)
                    return;   // the touch handler already sent down/up
            }
            HaulDeckLink.Press(actionParameter);
        }

#if HAULDECK_HOLD
        protected override Boolean ProcessTouchEvent(String actionParameter, DeviceTouchEvent touchEvent)
        {
            if (HaulDeckActions.ById.ContainsKey(actionParameter))
            {
                if (touchEvent.EventType == DeviceTouchEventType.TouchDown)
                {
                    lock (this._touchedAt) this._touchedAt[actionParameter] = DateTime.UtcNow;
                    HaulDeckLink.Down(actionParameter);
                }
                else if (touchEvent.EventType == DeviceTouchEventType.TouchUp)
                {
                    lock (this._touchedAt) this._touchedAt[actionParameter] = DateTime.UtcNow;
                    HaulDeckLink.Up(actionParameter);
                }
            }
            return base.ProcessTouchEvent(actionParameter, touchEvent);
        }
#endif

        protected override BitmapImage GetCommandImage(String actionParameter, PluginImageSize imageSize) =>
            HaulDeckActions.DrawAction(actionParameter, imageSize);

        private void OnStateChanged()
        {
            var online = HaulDeckLink.GameRunning;
            var all = online != this._lastOnline;
            this._lastOnline = online;

            foreach (var a in HaulDeckActions.All)
            {
                var on = HaulDeckActions.IsOn(a.Id);
                if (all || !this._drawn.TryGetValue(a.Id, out var was) || was != on)
                {
                    this._drawn[a.Id] = on;
                    this.ActionImageChanged(a.Id);
                }
            }
        }
    }
}
