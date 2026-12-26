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
        private Preferences _loadedMedia;
        private IconSource _source;
        private Task<IconSource> _pending;
        private Preferences _loading;
        private long _nextCheck, _finishedUntil, _started;
        private bool _failed, _active, _dirty;
        private string _state;
        private byte[] _last;
        internal byte[] CurrentPixels { get { return _last; } }

        private static bool HasMedia(Preferences prefs)
        {
            if (prefs.UseSpriteSheet) return !String.IsNullOrWhiteSpace(prefs.Sheet == null ? null : prefs.Sheet.Path);
            return !String.IsNullOrWhiteSpace(prefs.IconPath) || !String.IsNullOrWhiteSpace(prefs.WorkingIconPath) ||
                (prefs.IdleGifs != null && prefs.IdleGifs.Length > 0) ||
                (prefs.WorkingGifs != null && prefs.WorkingGifs.Length > 0);
        }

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
                bool wasAutoReload = _current != null && _current.IconAutoReload;
                bool mediaChanged = !IconSource.SameConfiguration(_current, prefs);
                _current = prefs;
                if (mediaChanged || (!wasAutoReload && prefs.IconAutoReload)) _nextCheck = 0;
                _dirty = true;
                if (mediaChanged) {
                    _failed = false;
                    _source = null;
                    _loadedMedia = null;
                    _finishedUntil = 0;
                }
            }
            if (_pending != null && _pending.IsCompleted) {
                var error = _pending.Exception;
                if (IconSource.SameConfiguration(_loading, prefs)) {
                    if (error == null) {
                        if (_source == null || !IconSource.SameConfiguration(_loadedMedia, _loading)) _started = now;
                        _source = _pending.Result;
                        _loadedMedia = _loading;
                        _failed = false;
                    } else {
                        _failed = true;
                        Trace.WriteLine("Icon reload failed. " + error.GetBaseException().Message);
                    }
                    _nextCheck = now + (_failed ? 10000 : 1500);
                }
                _pending = null;
            }
            if (_pending == null && now >= _nextCheck && (_nextCheck == 0 || prefs.IconAutoReload) && HasMedia(prefs)) {
                _loading = prefs.Clone();
                var previous = _source;
                var previousMedia = _loadedMedia;
                bool sameMedia = previous != null && IconSource.SameConfiguration(previousMedia, _loading);
                var request = _loading;
                _pending = Task.Run(() => sameMedia && !previous.Changed()
                    ? previous : IconSource.Load(request, true));
            }

            if (_active && count == 0) _finishedUntil = _source != null && _source.HasFinished ? now + 2000 : 0;
            _active = count > 0;
            string state = _failed && _source != null && _source.HasError ? "error" : count < 0 ? "waiting" : _active ? "working" :
                now < _finishedUntil ? "finished" : "idle";
            if (_state != state) { _state = state; _started = now; }
            var pixels = _source == null ? null : _source.Frame(state, animate ? now - _started : 0,
                prefs.IconSpeed, prefs.WorkingMode, prefs.WorkingPauseMinutes);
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
