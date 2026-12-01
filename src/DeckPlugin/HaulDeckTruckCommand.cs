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
            HaulDeckActions.PressFromCommand(actionParameter);
        }

#if HAULDECK_HOLD
        protected override Boolean ProcessTouchEvent(String actionParameter, DeviceTouchEvent touchEvent)
        {
            if (!HaulDeckActions.ById.ContainsKey(actionParameter))
                return base.ProcessTouchEvent(actionParameter, touchEvent);

            switch (touchEvent.EventType)
            {
                case DeviceTouchEventType.TouchDown:
                    HaulDeckActions.TouchDown(actionParameter);
                    break;
                case DeviceTouchEventType.TouchUp:
                case DeviceTouchEventType.LongRelease:
                    HaulDeckActions.TouchUp(actionParameter);
                    break;
            }
            return true;   // handled here, so Loupedeck's own tap detection can't double-fire or miss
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
