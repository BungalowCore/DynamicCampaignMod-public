using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using UnityEngine;
using UnityEngine.Audio;

namespace DynamicCampaignMod.UI.Viewer
{
    // (0.26, battle viewer) The viewer's cues played with the game's own clips (Unity Resources, as the game loads them), on the game's Sfx
    // mixer group (its volume setting), at Volume; at most one sound every MinGap seconds (a band's salvos would otherwise rattle), one of
    // ours lost always heard. A clip not found is told once in the log and that cue stays silent.
    // ((0.26, battle viewer redesign; 10c, 9: the interface clicks of before removed, the game's
    // own combat sounds (missile launch, explosion) instead, quiet) Its anti-ship missile launch for a salvo going off, a distant medium explosion for
    // a hit arriving, a distant large one for one of ours lost: paths read from the game's Resources table (globalgamemanagers'
    // ResourceManager, "audio/weapons/ssm_medium", "audio/explosions/explosion_medium_distant", "audio/explosions/explosion_large_distant").)
    internal sealed class ViewerSounds : IDisposable
    {
        // (A launch at most one a second (Core heard only for missiles and strikes), any sound at most MinGap apart; no
        // clip above the source's quiet volume.)
        public const float Volume = 0.12f, MinGap = 0.25f, MinLaunchGap = 1f;
        private static readonly Dictionary<BattleViewer.Cue, (string Clip, float Volume)> Clips = new Dictionary<BattleViewer.Cue, (string, float)>
        {
            [BattleViewer.Cue.Launch] = ("audio/weapons/ssm_medium", 0.6f),
            [BattleViewer.Cue.Hit] = ("audio/explosions/explosion_medium_distant", 0.8f),
            [BattleViewer.Cue.Alert] = ("audio/explosions/explosion_large_distant", 1f),
        };
        private float _lastLaunch = -10;

        private readonly GameObject _host;
        private readonly AudioSource _source;
        private readonly Dictionary<string, AudioClip> _loaded = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> Missing = new HashSet<string>();
        private float _last = -10;

        public ViewerSounds()
        {
            _host = new GameObject("DCM battle viewer sounds");
            _source = _host.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0;
            _source.volume = Volume;
            try
            {
                AudioMixer mixer = Resources.Load<AudioMixer>("audio/Master");
                AudioMixerGroup[] groups = mixer?.FindMatchingGroups("Sfx");
                if (groups != null && groups.Length > 0)
                    _source.outputAudioMixerGroup = groups[0];
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle viewer: the Sfx mixer not found ({e.Message}).");
            }
        }

        public void Play(IEnumerable<BattleViewer.Cue> cues)
        {
            float now = Time.unscaledTime;
            foreach (BattleViewer.Cue cue in cues)
            {
                // (One of ours lost goes before the rest, whatever the gap.)
                if (cue != BattleViewer.Cue.Alert && now - _last < MinGap || cue == BattleViewer.Cue.Launch && now - _lastLaunch < MinLaunchGap)
                    continue;
                AudioClip clip = ClipOf(Clips[cue].Clip);
                if (clip == null)
                    continue;
                _last = now;
                if (cue == BattleViewer.Cue.Launch)
                    _lastLaunch = now;
                _source.PlayOneShot(clip, Clips[cue].Volume);
            }
        }

        private AudioClip ClipOf(string path)
        {
            if (_loaded.TryGetValue(path, out AudioClip clip))
                return clip;
            clip = Resources.Load<AudioClip>(path);
            _loaded[path] = clip;
            if (clip == null && Missing.Add(path))
                Plugin.Log.LogWarning($"Battle viewer: the game's sound {path} not found; that cue stays silent.");
            return clip;
        }

        public void Dispose()
        {
            if (_host != null)
                UnityEngine.Object.Destroy(_host);
        }
    }
}
