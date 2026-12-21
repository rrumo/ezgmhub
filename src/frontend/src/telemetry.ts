import { useCallback, useRef, useSyncExternalStore } from 'react';
import type { HardwareSnapshot } from './types';

// Telemetry arrives every second. Keeping it out of the main app state means a tick re-renders only the
// handful of components that display a number, not every shell, tile and section on screen.

// Until the host answers, components read zeros instead of crashing on null.
let current: HardwareSnapshot = {
  deviceManufacturer: '', deviceModel: '', cpuName: '', gpuName: '', gpuDriverVersion: '', isAyaneoDevice: false, isAmdApu: false,
  isElevated: false, pawnIoReady: false, ryzenAdjReady: false, simulationMode: true, cpuUsagePercent: 0, gpuUsagePercent: 0,
  cpuTempC: 0, gpuTempC: 0, gpuClockMhz: 0, currentTdpWatts: 0, targetTdpWatts: 0, fanPercent: 0, fanAuto: true,
  acpiEcReady: false, hardwareNote: '', ramUsedMb: 0, ramTotalMb: 0, batteryPercent: 100, isPluggedIn: true,
  batteryMinutesRemaining: 0, batteryRemainingWh: 0, batteryFullWh: 0, dischargeRateWatts: 0, estimatedMinutesLeft: 0,
  activePowerScenario: '', foregroundProcess: '', foregroundTitle: '', foregroundIsFullscreen: false, optimizerStatus: '',
  mouseModeActive: false, liveFps: 0, fpsLow1: 0, fpsSource: '', chargeRateWatts: 0, chargeLimitHolding: false, refreshRate: 0,
  autoTuneNote: '', activeGameId: '', activeGameTitle: '', activeGameMinutes: 0, timestampUtc: '',
};
const subs = new Set<() => void>();

export function setTelemetry(t: HardwareSnapshot) {
  current = t;
  subs.forEach((fn) => fn());
}

export function getTelemetry(): HardwareSnapshot {
  return current;
}

function subscribe(fn: () => void) {
  subs.add(fn);
  return () => subs.delete(fn);
}

/** Whole snapshot: re-renders on every tick. Use in small leaf components only. */
export function useTelemetry(): HardwareSnapshot {
  return useSyncExternalStore(subscribe, getTelemetry);
}

/** A slice of telemetry; the component re-renders only when the selected value changes. */
export function useT<R>(select: (t: HardwareSnapshot) => R): R {
  const selRef = useRef(select);
  selRef.current = select;
  const cache = useRef<{ src: HardwareSnapshot; sel: (t: HardwareSnapshot) => R; val: R } | null>(null);
  const get = useCallback(() => {
    const src = getTelemetry();
    const sel = selRef.current;
    // a selector that closes over props (e.g. "is this game running") must re-run when it changes, not wait for the next tick
    if (cache.current && cache.current.src === src && cache.current.sel === sel) return cache.current.val;
    const next = sel(src);
    if (cache.current && shallowEqual(cache.current.val, next)) {
      cache.current = { src, sel, val: cache.current.val };
      return cache.current.val;
    }
    cache.current = { src, sel, val: next };
    return next;
  }, []);
  return useSyncExternalStore(subscribe, get);
}

function shallowEqual(a: unknown, b: unknown): boolean {
  if (Object.is(a, b)) return true;
  if (typeof a !== 'object' || typeof b !== 'object' || !a || !b) return false;
  const ka = Object.keys(a as object);
  const kb = Object.keys(b as object);
  if (ka.length !== kb.length) return false;
  return ka.every((k) => Object.is((a as any)[k], (b as any)[k]));
}
