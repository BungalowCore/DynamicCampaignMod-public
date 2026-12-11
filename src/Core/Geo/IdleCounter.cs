namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 5: the map no longer rendered when nothing changed or when it is covered) Whether the campaign globe's
    // two game cameras may skip this frame's render: game-free and tested (GlobeIdleTests); UI/Map/GlobeIdle holds the one instance and
    // Game/Patches/GlobeIdlePatch asks it. Asleep while a window that covers the whole map is open, whatever the clock; else asleep only while
    // the clock stands, no fast-forward runs and no wake is still counting down. A wake keeps the map awake for the frame it comes in and the
    // next ones, `frames` in all (the frame decided first in Update, the wakes after it in the same frame drawn in it;
    // which wakes those are is UI/Map/GlobeIdle's matter: a mouse move and the game's MapStep, yes; a click, the wheel or a key come in
    // NoesisView.OnGUI, after the cameras, and are drawn from the next frame). A shorter wake never cuts a longer one short; uncovering wakes
    // like any change (what changed under the window is drawn then); so does the clock stopping or starting (a pause clicked after the frame
    // was decided: the frames after it drawn).
    public sealed class IdleCounter
    {
        private int _left;
        private bool _covered, _wasRunning;

        // ((Package 5) The clock or a fast-forward started or stopped at this frame's start: woken for AwakeFrames (counted by
        // UI/Map/GlobeIdle under "clock").)
        public bool ClockChanged { get; private set; }

        // The frames a change keeps the map awake (UI/Map/GlobeIdle.AwakeFrames).
        public int AwakeFrames { get; }

        // This frame's decision as it stands: the frame's start (Frame) sets it, a wake after it clears it.
        public bool Asleep { get; private set; }

        public bool Covered => _covered;

        public IdleCounter(int awakeFrames)
        {
            AwakeFrames = awakeFrames < 1 ? 1 : awakeFrames;
        }

        // Something changed that the cameras must draw: this frame and the next, `frames` in all. Covered, the map stays asleep (nothing of
        // it is seen; the uncovering wakes it).
        public void Wake(int frames)
        {
            if (frames > _left)
                _left = frames;
            Asleep = _covered;
        }

        // First thing in a frame (CampaignDriver.Update): one frame of the count gone, then the decision. `clockRunning`: the campaign clock not
        // paused; `fastForward`: a fast-forward running (it keeps the game's clock paused while the simulation runs).
        public bool Frame(bool clockRunning, bool fastForward)
        {
            if (_left > 0)
                _left--;
            bool running = clockRunning || fastForward;
            ClockChanged = running != _wasRunning;
            _wasRunning = running;
            if (ClockChanged && _left < AwakeFrames)
                _left = AwakeFrames;
            Asleep = _covered || !running && _left == 0;
            return Asleep;
        }

        // (A few times a second) A covering window open or not; closed: woken as for any change.
        public void Cover(bool covered)
        {
            if (covered == _covered)
                return;
            _covered = covered;
            if (covered)
                Asleep = true;
            else
                Wake(AwakeFrames);
        }

        // (The switch off, a new screen) Awake, nothing counting, nothing covering.
        public void Reset()
        {
            _left = 0;
            _covered = _wasRunning = ClockChanged = false;
            Asleep = false;
        }
    }
}
