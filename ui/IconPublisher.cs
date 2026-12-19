using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Threading.Tasks;

namespace BetterMonitor
{
    // One writer on the WPF dispatcher. All file access and decoding happens off it.
    internal sealed class IconPublisher
    {
        public const int MapSize = 128 + 24 + 64 * 64 * 4;
        private readonly MemoryMappedViewAccessor _view;
        private readonly Stopwatch _time = Stopwatch.StartNew();
        private Preferences _current;
        private IconSource _source;
        private Task<IconSource> _pending;
        private Preferences _loading;
        private long _nextCheck, _finishedUntil, _started;
        private bool _failed, _active, _dirty;
        private string _state;
        private byte[] _last;

        public IconPublisher(MemoryMappedViewAccessor view) { _view = view; }

        // A negative index holds the first idle pose. Keep animation speed
        // separate from the real-time pause so changing speed cannot shorten it.
        internal static int WorkingIndex(WorkingPlayback mode, int pauseMinutes, int speed, long elapsed, int frames)
        {
            if (mode == WorkingPlayback.Off) return -1;
            if (frames == 1) return 0;
            long duration = (frames * 10000L + speed - 1) / speed;
            if (mode == WorkingPlayback.Loop) return (int)(elapsed * speed / 10000 % frames);
            if (mode == WorkingPlayback.Timed) elapsed %= duration + pauseMinutes * 60000L;
            return elapsed >= duration ? -1 : (int)(elapsed * speed / 10000);
        }

        // Preserve the control block size. The low byte retains the original
        // ring/sweep mode, followed by custom icon layer and opacity.
        internal static int RingStyle(bool show, bool sweep, PetLayer layout, int opacity)
        {
            return show ? (sweep ? 1 : 2) | ((int)layout << 8) | (opacity << 16) : 0;
        }

        public void Update(Preferences prefs, int count, bool animate)
        {
            long now = _time.ElapsedMilliseconds;
            if (prefs != _current) {
                _current = prefs;
                _nextCheck = 0;
                _failed = false;
                _source = null;
                _dirty = true;
            }
            if (_pending != null && _pending.IsCompleted) {
                var error = _pending.Exception;
                if (_loading == prefs) {
                    _failed = error != null;
                    if (!_failed) {
                        if (_source != _pending.Result) _started = now;
                        _source = _pending.Result;
                    }
                    else Trace.WriteLine("Icon reload failed. " + error.GetBaseException().Message);
                    _nextCheck = now + (_failed ? 10000 : 1500);
                }
                _pending = null;
            }
            if (_pending == null && now >= _nextCheck && (_nextCheck == 0 || prefs.IconAutoReload)
                && (prefs.UseSpriteSheet || !String.IsNullOrEmpty(prefs.IconPath) || !String.IsNullOrEmpty(prefs.WorkingIconPath))) {
                _loading = prefs;
                var previous = _source;
                _pending = Task.Run(() => previous != null && !previous.Changed()
                    ? previous : IconSource.Load(prefs));
            }

            if (_active && count == 0) _finishedUntil = now + 2000;
            _active = count > 0;
            string state = _failed ? "error" : count < 0 ? "waiting" : _active ? "working" :
                now < _finishedUntil ? "finished" : "idle";
            if (_state != state) { _state = state; _started = now; }
            var frames = _source == null ? null : _source.Clip(state);
            int index = !animate || frames == null ? 0 : (int)(((now - _started) * prefs.IconSpeed / 10000) % frames.Length);
            if (state == "working" && frames != null) {
                index = WorkingIndex(prefs.WorkingMode, prefs.WorkingPauseMinutes, prefs.IconSpeed,
                    animate ? now - _started : 0, frames.Length);
                if (index < 0) {
                    frames = _source.Clip("idle") ?? frames;
                    index = 0;
                }
            }
            var pixels = frames == null ? null : frames[index];
            if (!_dirty && pixels == _last) return;

            // Sequence is odd during a write. The DLL never waits for the helper.
            int seq = _view.ReadInt32(124) | 1;
            _view.Write(124, seq);
            Thread.MemoryBarrier();
            int rgb = Convert.ToInt32(prefs.GlowColor.Substring(1), 16);
            _view.Write(120, prefs.IconSize);
            _view.Write(128, (rgb >> 16) | (rgb & 0xff00) | ((rgb & 255) << 16));
            _view.Write(132, prefs.GlowIntensity);
            _view.Write(136, prefs.GlowRadius);
            _view.Write(140, RingStyle(prefs.ShowQuotaRing, prefs.ShowActivitySweep, prefs.PetLayout, prefs.PetRingOpacity));
            _view.Write(144, prefs.IconSpeed);
            _view.Write(148, pixels == null ? 0 : 1);
            if (pixels != null) _view.WriteArray(152, pixels, 0, pixels.Length);
            Thread.MemoryBarrier();
            _view.Write(124, unchecked(seq + 1));
            _last = pixels;
            _dirty = false;
        }
    }
}
