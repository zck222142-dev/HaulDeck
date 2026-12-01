using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HaulDeck.Net
{
    /// <summary>
    /// Runs presets on the deck PC by sending the same tap/hold messages a key would.
    /// Repeating presets are toggled: first press starts the loop, next press stops it.
    /// Anything a preset is holding is released when it stops or the link drops.
    /// </summary>
    public sealed class PresetRunner
    {
        public event Action Changed;

        private readonly ClientService _client;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new ConcurrentDictionary<string, CancellationTokenSource>();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _dialLocks = new ConcurrentDictionary<string, SemaphoreSlim>();

        public PresetRunner(ClientService client) { _client = client; }

        public bool IsRunning(string id) => _running.ContainsKey(id);

        public IEnumerable<string> RunningIds => _running.Keys.ToArray();

        public static Preset Find(string id) => Settings.Current.Presets.FirstOrDefault(p => p.Id == id);

        /// <summary>Key pressed (button preset).</summary>
        public void Trigger(string id)
        {
            var p = Find(id);
            if (p == null || p.IsDial) return;

            if (_running.TryRemove(id, out var existing))
            {
                existing.Cancel();   // second press stops a running preset (repeat or long one-shot)
                Raise();
                return;
            }

            var cts = new CancellationTokenSource();
            if (!_running.TryAdd(id, cts)) return;
            Raise();

            var steps = p.Steps.Select(s => s.Clone()).ToList();
            var repeat = p.Repeat;
            _ = Task.Run(async () =>
            {
                var held = new HashSet<string>();
                try
                {
                    do
                    {
                        var started = DateTime.UtcNow;
                        await RunStepsAsync(steps, held, cts.Token).ConfigureAwait(false);
                        // A loop with no waits would flood the game: keep each round ≥ 100 ms.
                        var spent = DateTime.UtcNow - started;
                        if (repeat && spent < TimeSpan.FromMilliseconds(100))
                            await Task.Delay(TimeSpan.FromMilliseconds(100) - spent, cts.Token).ConfigureAwait(false);
                    }
                    while (repeat && !cts.IsCancellationRequested);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("Preset error: " + ex.Message); }
                finally
                {
                    foreach (var a in held) _client.Up(a);   // never leave anything held
                    if (_running.TryGetValue(id, out var current) && current == cts) _running.TryRemove(id, out _);
                    cts.Dispose();
                    Raise();
                }
            });
        }

        /// <summary>Dial turned: run its right/left steps once per click (queued, max 10 at a time).</summary>
        public void Turn(string id, int diff)
        {
            var p = Find(id);
            if (p == null || !p.IsDial || diff == 0) return;
            var steps = (diff > 0 ? p.Right : p.Left).Select(s => s.Clone()).ToList();
            var clicks = Math.Min(Math.Abs(diff), 10);
            var gate = _dialLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
            _ = Task.Run(async () =>
            {
                if (gate.CurrentCount == 0 && clicks > 3) clicks = 3;   // don't build up a long backlog
                await gate.WaitAsync().ConfigureAwait(false);
                var held = new HashSet<string>();
                try
                {
                    for (int i = 0; i < clicks; i++)
                    {
                        await RunStepsAsync(steps, held, CancellationToken.None).ConfigureAwait(false);
                        await Task.Delay(60).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { Log.Write("Dial error: " + ex.Message); }
                finally
                {
                    foreach (var a in held) _client.Up(a);
                    gate.Release();
                }
            });
        }

        /// <summary>Dial pressed.</summary>
        public void DialPress(string id)
        {
            var p = Find(id);
            if (p == null || !p.IsDial) return;
            var steps = p.Press.Select(s => s.Clone()).ToList();
            _ = Task.Run(async () =>
            {
                var held = new HashSet<string>();
                try { await RunStepsAsync(steps, held, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { Log.Write("Dial press error: " + ex.Message); }
                finally { foreach (var a in held) _client.Up(a); }
            });
        }

        public void StopAll()
        {
            foreach (var id in _running.Keys.ToArray())
                if (_running.TryRemove(id, out var cts)) cts.Cancel();
            Raise();
        }

        private async Task RunStepsAsync(List<PresetStep> steps, HashSet<string> held, CancellationToken ct)
        {
            foreach (var s in steps)
            {
                ct.ThrowIfCancellationRequested();
                if (!PresetLibrary.ConditionMet(s.Condition, _client.LastState)) continue;
                var ms = Math.Clamp(s.Ms, 20, 60000);
                switch (s.Kind)
                {
                    case StepKind.Tap:
                        _client.Press(s.Action, "preset");
                        await Task.Delay(120, ct).ConfigureAwait(false);   // let the game see it before the next step
                        break;
                    case StepKind.Hold:
                        _client.Down(s.Action, "preset");
                        held.Add(s.Action);
                        try { await Task.Delay(ms, ct).ConfigureAwait(false); }
                        finally { _client.Up(s.Action, "preset"); held.Remove(s.Action); }
                        break;
                    case StepKind.Down:
                        _client.Down(s.Action, "preset");
                        held.Add(s.Action);
                        break;
                    case StepKind.Up:
                        _client.Up(s.Action, "preset");
                        held.Remove(s.Action);
                        break;
                    case StepKind.Wait:
                        await Task.Delay(ms, ct).ConfigureAwait(false);
                        break;
                }
            }
        }

        private void Raise() { try { Changed?.Invoke(); } catch { } }
    }
}
