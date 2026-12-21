import { useCallback, useEffect, useRef } from 'react';
import type { Sfx } from './types';

type Voice = { type: OscillatorType; f: number; to?: number; dur: number; gain: number; delay?: number };

// Single clean neutral monochrome WebAudio SFX set (synthesized, zero samples).
const SFX: Record<Sfx, Voice[]> = {
  move: [{ type: 'sine', f: 1080, to: 1140, dur: 0.032, gain: 0.036 }],
  confirm: [
    { type: 'sine', f: 760, dur: 0.07, gain: 0.045 },
    { type: 'sine', f: 1140, dur: 0.11, gain: 0.038, delay: 0.045 },
  ],
  back: [{ type: 'sine', f: 860, to: 540, dur: 0.09, gain: 0.04 }],
  tab: [{ type: 'triangle', f: 1320, dur: 0.03, gain: 0.03 }],
  boot: [
    { type: 'sine', f: 392, dur: 0.35, gain: 0.035 },
    { type: 'sine', f: 587.3, dur: 0.42, gain: 0.03, delay: 0.08 },
  ],
  error: [{ type: 'triangle', f: 320, to: 220, dur: 0.14, gain: 0.05 }],
};

// Gentle neutral ambient chords.
const PAD_CHORDS: number[][] = [
  [196.0, 246.94, 293.66, 369.99],
  [164.81, 246.94, 293.66, 329.63],
];

export function useHubAudio(opts: {
  sfxEnabled: boolean;
  bgmEnabled: boolean;
  bgmVolume: number;
  customBgmUrl?: string | null;
  paused: boolean;
}) {
  const ctxRef = useRef<AudioContext | null>(null);
  const optsRef = useRef(opts);
  optsRef.current = opts;

  const ctx = useCallback(() => {
    if (!ctxRef.current) ctxRef.current = new AudioContext();
    if (ctxRef.current.state === 'suspended') ctxRef.current.resume().catch(() => {});
    return ctxRef.current;
  }, []);

  useEffect(() => {
    if (!opts.paused) return;
    const id = window.setTimeout(() => { ctxRef.current?.suspend().catch(() => {}); }, 1600);
    return () => window.clearTimeout(id);
  }, [opts.paused]);

  useEffect(() => () => {
    const ac = ctxRef.current;
    ctxRef.current = null;
    ac?.close().catch(() => {});
  }, []);

  const play = useCallback(
    (kind: Sfx = 'move') => {
      const o = optsRef.current;
      if (!o.sfxEnabled) return;
      const voices = SFX[kind] ?? SFX.move;
      try {
        const ac = ctx();
        const t0 = ac.currentTime + 0.004;
        for (const v of voices) {
          const start = t0 + (v.delay ?? 0);
          const osc = ac.createOscillator();
          const g = ac.createGain();
          osc.type = v.type;
          osc.frequency.setValueAtTime(v.f, start);
          if (v.to) osc.frequency.exponentialRampToValueAtTime(v.to, start + v.dur);
          g.gain.setValueAtTime(0.0001, start);
          g.gain.exponentialRampToValueAtTime(v.gain, start + Math.min(0.01, v.dur / 4));
          g.gain.exponentialRampToValueAtTime(0.0001, start + v.dur);
          osc.connect(g).connect(ac.destination);
          osc.start(start);
          osc.stop(start + v.dur + 0.02);
        }
      } catch {
        // Audio is decorative; never interrupt navigation.
      }
    },
    [ctx]
  );

  // Optional gentle ambient pad or custom audio file. Paused while hidden or in-game.
  const volRef = useRef<{ set: (v: number) => void } | null>(null);
  useEffect(() => {
    const { bgmEnabled, paused, customBgmUrl } = opts;
    if (!bgmEnabled || paused) return;
    const vol0 = Math.max(0, Math.min(1, optsRef.current.bgmVolume / 100));

    if (customBgmUrl) {
      const el = new Audio(customBgmUrl);
      el.loop = true;
      el.volume = vol0 * 0.6;
      el.play().catch(() => {});
      volRef.current = { set: (v) => { el.volume = v * 0.6; } };
      return () => {
        volRef.current = null;
        el.pause();
        el.removeAttribute('src');
        el.load();
      };
    }

    const ac = ctx();
    const master = ac.createGain();
    master.gain.value = 0.0001;
    const filter = ac.createBiquadFilter();
    filter.type = 'lowpass';
    filter.frequency.value = 1100;
    master.connect(filter).connect(ac.destination);
    master.gain.exponentialRampToValueAtTime(0.045 * vol0 + 0.0001, ac.currentTime + 2);
    volRef.current = { set: (v) => master.gain.setTargetAtTime(0.045 * v + 0.0001, ac.currentTime, 0.25) };

    let step = 0;
    const chordLen = 6;
    const playChord = () => {
      const chord = PAD_CHORDS[step++ % PAD_CHORDS.length];
      const t = ac.currentTime;
      chord.forEach((f) => {
        const osc = ac.createOscillator();
        const g = ac.createGain();
        osc.type = 'sine';
        osc.frequency.value = f;
        g.gain.setValueAtTime(0.0001, t);
        g.gain.exponentialRampToValueAtTime(0.24, t + 1.5);
        g.gain.exponentialRampToValueAtTime(0.0001, t + chordLen + 1.5);
        osc.connect(g).connect(master);
        osc.start(t);
        osc.stop(t + chordLen + 1.6);
      });
    };
    playChord();
    const timer = window.setInterval(playChord, chordLen * 1000);
    return () => {
      volRef.current = null;
      window.clearInterval(timer);
      master.gain.cancelScheduledValues(ac.currentTime);
      master.gain.setTargetAtTime(0.0001, ac.currentTime, 0.3);
      window.setTimeout(() => { master.disconnect(); filter.disconnect(); }, 1500);
    };
  }, [opts.bgmEnabled, opts.paused, opts.customBgmUrl, ctx]);

  useEffect(() => {
    volRef.current?.set(Math.max(0, Math.min(1, opts.bgmVolume / 100)));
  }, [opts.bgmVolume]);

  return play;
}
