import { useEffect, useRef, useState, type ReactNode } from 'react';
import {
  Camera, Circle, Save, Keyboard, MousePointer2, Mouse, Wifi, Bluetooth, Moon, RotateCcw, Power, Home, VolumeX, Volume2,
  Headphones, Zap, X, Sparkles, RefreshCw, Play,
} from 'lucide-react';
import { isMockHost, rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useT } from '../telemetry';
import { focusFirstVisible, padMode, useGlobalNav, useNavHandler } from '../nav';
import { Choice, Slider, Toggle } from '../sections/controls';
import { GameArt, LiveBattery, useClock, hhmm, minutesText } from '../themes/common';
import { useGameControls } from '../components/ConsoleFlow';
import { Toasts } from '../components/Overlays';
import type { DisplayAudioState, RecorderStatus } from '../types';

export function quickMenuDock(dock: string): 'bottom' | 'right' {
  return dock === 'bottom' ? 'bottom' : 'right';
}

function Tile({ icon: Icon, label, on, onClick, confirm }: { icon: any; label: string; on?: boolean; onClick: () => void; confirm?: string }) {
  const { sfx } = useApp();
  const [armed, setArmed] = useState(false);
  const timer = useRef<number | null>(null);
  useEffect(() => () => { if (timer.current) window.clearTimeout(timer.current); }, []);
  return (
    <button
      type="button"
      className="qs-tile"
      aria-pressed={on === undefined ? undefined : on}
      data-on={on ? 'true' : undefined}
      data-armed={armed ? 'true' : undefined}
      onClick={() => {
        if (confirm && !armed) {
          sfx('move');
          setArmed(true);
          timer.current = window.setTimeout(() => setArmed(false), 2500);
          return;
        }
        if (timer.current) window.clearTimeout(timer.current);
        setArmed(false);
        sfx('confirm');
        onClick();
      }}
    >
      <Icon aria-hidden />
      <span>{armed ? confirm : label}</span>
    </button>
  );
}

function Card({ title, className, children }: { title?: string; className?: string; children: ReactNode }) {
  return (
    <section className={`qs-group ${className ?? ''}`}>
      {title && <h3 className="qs-card-title">{title}</h3>}
      {children}
    </section>
  );
}

function Head() {
  const { command, capabilities } = useApp();
  const { locale, t } = useI18n();
  const now = useClock();
  const tel = useT((x) => ({ p: x.batteryPercent, ac: x.isPluggedIn, m: x.estimatedMinutesLeft, cw: x.chargeRateWatts, hold: x.chargeLimitHolding }));
  const batt = tel.ac
    ? tel.hold ? t('qm.battHold', { pct: tel.p })
      : tel.cw > 0.5 ? t('qm.battCharging', { pct: tel.p, w: Math.round(tel.cw) })
      : t('qm.battPlugged', { pct: tel.p })
    : tel.m > 0 ? t('qm.battLeft', { pct: tel.p, time: minutesText(tel.m, locale) }) : `${tel.p}%`;

  return (
    <header className="qs-head">
      <span className="qs-time">{hhmm(now)}</span>
      {capabilities.hasBattery && <span className="qs-batt"><LiveBattery />{batt}</span>}
      <span className="qs-head-actions">
        <button type="button" className="qs-home" aria-label={t('qm.openHome')} onClick={() => command('open_main')}><Home /></button>
        <button type="button" className="qs-home" aria-label={t('qm.close')} onClick={() => command('hide_sidebar')}><X /></button>
      </span>
    </header>
  );
}

function NowPlaying() {
  const { games, config, boot, capabilities, patch, toast } = useApp();
  const { t } = useI18n();
  const tel = useT((x) => ({
    id: x.activeGameId, title: x.activeGameTitle, fps: x.liveFps, low: x.fpsLow1, w: x.currentTdpWatts, c: x.cpuTempC,
    gpu: x.gpuUsagePercent, note: x.autoTuneNote, status: x.optimizerStatus,
  }));
  const game = tel.id ? games.find((g) => g.id === tel.id) : undefined;
  const ctl = useGameControls();

  const capOptions = [
    { v: -1, l: t('common.auto') }, { v: 30, l: '30' }, { v: 40, l: '40' }, { v: 45, l: '45' }, { v: 60, l: '60' }, { v: 0, l: t('common.off') },
  ];

  if (!tel.id) {
    return (
      <Card className="qs-now qs-now-idle">
        <span className="qs-now-k"><Sparkles aria-hidden /> {t('qm.autoOptTitle')}</span>
        <span className="qs-now-title">{t('qm.autoOptIdle')}</span>
        {capabilities.supportsTdp && tel.status && <span className="qs-now-sub">{tel.status}</span>}
        {capabilities.supportsTdp && <OneClick />}
      </Card>
    );
  }
  const prof = config.perGameProfiles[tel.id];
  const cap = prof?.fpsCapOverride == null ? -1 : prof.fpsCapOverride;
  const meta = [
    capabilities.supportsTdp && tel.w > 0 ? `${Math.round(tel.w)}W` : '',
    tel.c > 0 ? `${Math.round(tel.c)}°C` : '',
    tel.gpu > 0 ? `GPU ${Math.round(tel.gpu)}%` : '',
  ].filter(Boolean).join('  ');

  return (
    <Card className="qs-now">
      {game && <GameArt game={game} kind="header" className="qs-now-art" />}
      <div className="qs-now-body">
        <span className="qs-now-title">{game?.title ?? tel.title}</span>
        <span className="qs-now-fps">
          <b>{tel.fps > 0 ? tel.fps : '—'}</b><small>fps</small>
          {tel.low > 0 && <em>1% {tel.low}</em>}
        </span>
        {meta && <span className="qs-now-sub">{meta}</span>}
        {capabilities.supportsTdp && tel.note && <span className="qs-now-note"><Sparkles aria-hidden />{tel.note}</span>}
      </div>
      {capabilities.supportsTdp && <OneClick gameId={tel.id} />}
      <div className="qs-now-actions">
        <button type="button" className="qs-now-btn" data-tone="primary" onClick={ctl.resume}><Play aria-hidden />{t('flow.resume')}</button>
        <button type="button" className="qs-now-btn" data-stage={ctl.quitStage} onClick={ctl.quit}><Power aria-hidden />{ctl.quitLabel}</button>
      </div>
      <Choice
        label={t('qm.fpsLimit')}
        sub={boot.rtssInstalled ? undefined : t('qm.rtssRequired')}
        wrap
        value={cap}
        options={capOptions}
        onChange={async (v) => {
          const r = await patch('perf.setSessionCap', { fps: v });
          if (r) toast(r.message, r.applied ? 'success' : 'error');
        }}
      />
      {capabilities.supportsTdp && (
        <button
          type="button"
          className="qs-link"
          onClick={async () => { if (await patch('perf.resetLearning', { gameId: tel.id })) toast(t('qm.resetLearningToast'), 'success'); }}
        >
          <RefreshCw aria-hidden /> {t('qm.resetLearning')}
        </button>
      )}
    </Card>
  );
}

function OneClick({ gameId }: { gameId?: string }) {
  const { patch, toast, sfx } = useApp();
  const { t } = useI18n();
  const [busy, setBusy] = useState(false);
  return (
    <button
      type="button"
      className="qs-oneclick"
      data-busy={busy || undefined}
      onClick={async () => {
        if (busy) return;
        setBusy(true);
        sfx('confirm');
        const r = await patch('perf.oneClick', { gameId: gameId ?? '' });
        setBusy(false);
        if (r?.message) toast(r.message, 'success');
      }}
    >
      <Sparkles aria-hidden />
      <span><b>{t('qm.oneClickTitle')}</b><small>{busy ? t('qm.oneClickBusy') : t('qm.oneClickSub')}</small></span>
    </button>
  );
}

function BtAudio() {
  const { toast } = useApp();
  const { t } = useI18n();
  type Dev = { id: string; name: string; connected: boolean };
  const [list, setList] = useState<Dev[] | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  useEffect(() => { rpc<Dev[]>('bluetooth.list').then(setList).catch(() => setList([])); }, []);
  if (!list || list.length === 0) return null;
  return (
    <Card title={t('qm.btAudio')} className="qs-bt">
      {list.map((d) => (
        <button
          key={d.id}
          type="button"
          className="qs-bt-row"
          data-on={d.connected ? 'true' : undefined}
          aria-disabled={busy === d.id || undefined}
          onClick={async () => {
            if (busy) return;
            setBusy(d.id);
            try {
              const r = await rpc<{ ok: boolean; devices: Dev[] }>('bluetooth.connect', { id: d.id, connect: !d.connected });
              if (Array.isArray(r?.devices)) setList(r.devices);
              if (!r?.ok) toast(t(d.connected ? 'qm.btDisconnectFailed' : 'qm.btConnectFailed', { name: d.name }), 'error');
            } catch (e: any) {
              toast(t('qm.btConnectError', { name: d.name, msg: e?.message ?? '' }), 'error');
            } finally { setBusy(null); }
          }}
        >
          <Headphones aria-hidden />
          <span className="qs-bt-name">{d.name}</span>
          <span className="qs-bt-state">{busy === d.id ? '…' : t(d.connected ? 'qm.btConnected' : 'qm.btConnect')}</span>
        </button>
      ))}
    </Card>
  );
}

export function SidebarApp() {
  const { config, boot, capabilities, patch, setDisplay, setRecorder, command, toast, sfx } = useApp();
  const { t } = useI18n();
  const scrollRef = useRef<HTMLDivElement>(null);
  const mouseOn = useT((x) => x.mouseModeActive);
  const plugged = useT((x) => x.isPluggedIn);
  const perf = config.performance;
  const da = boot.displayAudio;
  const rec = boot.recorder;
  const on = (id: string) => config.sidebarWidgets.find((w) => w.id === id)?.enabled ?? true;
  const mode = perf.autoOptimizeEnabled ? 'auto' : perf.manualPreset;
  const dock = quickMenuDock(config.theme.quickMenuDock);
  const alpha = Math.min(100, Math.max(30, config.theme.quickMenuOpacity ?? 84)) / 100;

  useGlobalNav(sfx);
  useNavHandler((k) => {
    if (k === 'b' || k === 'y') { command('hide_sidebar'); return true; }
    return false;
  });

  // Restore focus cleanly when Quick Menu window gains focus or becomes visible.
  useEffect(() => {
    const restore = () => {
      rpc<DisplayAudioState>('display.getState').then(setDisplay).catch(() => {});
      if (padMode) {
        window.setTimeout(() => {
          const a = document.activeElement;
          if (!a || a === document.body || !a.isConnected) focusFirstVisible(scrollRef.current);
        }, 40);
      }
    };
    restore();
    const onVis = () => { if (!document.hidden) restore(); };
    window.addEventListener('focus', restore);
    document.addEventListener('visibilitychange', onVis);
    return () => {
      window.removeEventListener('focus', restore);
      document.removeEventListener('visibilitychange', onVis);
    };
  }, [setDisplay]);

  useEffect(() => {
    document.documentElement.dataset.dock = dock;
  }, [dock]);

  const disp = async (method: string, params: object) => {
    try {
      const d = await rpc<DisplayAudioState>(method, params);
      if (d) setDisplay(d);
    } catch (e: any) { toast(t('app.changeFailed', { msg: e?.message ?? '' }), 'error'); }
  };
  const run = (p: Promise<unknown>, fail: string) => p.catch((e: any) => toast(`${fail} ${e?.message ?? ''}`.trim(), 'error'));
  const hzOptions = [...new Set([da.currentRefreshRate, ...da.availableRefreshRates.slice(0, 4)])].filter((h) => h > 0).sort((a, b) => a - b);
  const macros = config.macros ?? [];

  const mockBg = isMockHost ? boot.games[0]?.heroUrl : undefined;
  const showPerfCard = (on('power_presets') && capabilities.supportsTdp) || (on('battery_guard') && capabilities.hasBattery && !plugged && capabilities.supportsTdp);
  const showHwCard = on('fan_rgb') && (capabilities.supportsFanControl || capabilities.supportsRgb || capabilities.supportsChargeLimit);

  return (
    <>
      {mockBg && <div className="qs-mockbg" style={{ backgroundImage: `url("${mockBg}")` }} aria-hidden />}
      <div
        className="qs"
        data-mock={isMockHost ? 'true' : undefined}
        data-dock={dock}
        data-sidebar-layout={config.theme.sidebarLayout}
        style={{ ['--qm-alpha' as any]: alpha }}
      >
        <Head />

        <div ref={scrollRef} className="qs-scroll" data-scroll-root="true" data-scroll-main data-nav-root>
          <i className="focus-glide" aria-hidden />
          {on('now_playing') && <NowPlaying />}

          {showPerfCard && (
            <Card title={t('qm.perfTitle')} className="qs-perf">
              {on('power_presets') && capabilities.supportsTdp && (
                <Choice
                  label={t('qm.mode')}
                  value={mode}
                  options={[
                    { v: 'auto', l: t('qm.modeAuto') },
                    { v: 'eco', l: t('qm.modeEco') },
                    { v: 'balanced', l: t('qm.modeBalanced') },
                    { v: 'performance', l: t('qm.modePerf') },
                    { v: 'turbo', l: t('qm.modeTurbo') },
                    ...(mode === 'custom' ? [{ v: 'custom', l: t('qm.modeCustom', { w: perf.customTdpWatts }) }] : []),
                  ]}
                  onChange={(v) => patch('perf.set', v === 'auto' ? { autoOptimizeEnabled: true, manualPreset: 'auto' } : { autoOptimizeEnabled: false, manualPreset: v })}
                  wrap
                />
              )}
              {on('battery_guard') && capabilities.hasBattery && capabilities.supportsTdp && !plugged && (
                <Choice
                  label={t('qm.batteryTarget')}
                  value={perf.targetPlaytimeMinutes}
                  options={[
                    { v: 0, l: t('common.off') },
                    { v: 60, l: t('qm.h1') },
                    { v: 120, l: t('qm.h2') },
                    { v: 180, l: t('qm.h3') },
                  ]}
                  onChange={(v) => patch('perf.setBatteryGuard', { targetPlaytimeMinutes: v })}
                />
              )}
            </Card>
          )}

          {on('display_audio') && (
            <Card title={t('qm.displayAudio')} className="qs-display">
              {da.brightnessSupported && <Slider label={t('qm.brightness')} value={da.brightness} min={5} max={100} unit="%" onCommit={(v) => disp('display.setBrightness', { value: v })} />}
              <Slider label={t('qm.volume')} value={da.volume} min={0} max={100} unit="%" onCommit={(v) => disp('audio.setVolume', { value: v })} />
              <Slider
                label={t('qm.panelOpacity')}
                value={config.theme.quickMenuOpacity ?? 84}
                min={30}
                max={100}
                step={5}
                unit="%"
                onCommit={(v) => patch('config.setTheme', { quickMenuOpacity: v })}
              />
              {da.availableRefreshRates.length > 1 && (
                <Choice
                  label={t('qm.refreshRate')}
                  value={da.currentRefreshRate}
                  options={hzOptions.map((hz) => ({ v: hz, l: `${hz}Hz` }))}
                  onChange={(v) => {
                    const [w, h] = da.currentResolution.split('x').map(Number);
                    disp('display.setMode', { width: w, height: h, hz: v });
                  }}
                />
              )}
            </Card>
          )}

          <Card className="qs-tiles-card">
            <div className="qs-tiles">
              {on('recorder') && (
                <>
                  <Tile icon={Camera} label={t('qm.screenshot')} onClick={() => run((async () => {
                    const r = await rpc<{ file: string | null; status: RecorderStatus }>('recorder.screenshot');
                    if (r?.status) setRecorder(r.status);
                    toast(r?.file ? t('app.screenshotSaved') : t('qm.screenshotFailed'), r?.file ? 'success' : 'error');
                  })(), t('qm.screenshotFailed'))} />
                  <Tile
                    icon={Circle}
                    label={rec.isRecording ? t('qm.recording', { dur: `${Math.floor(rec.elapsedSeconds / 60)}:${String(rec.elapsedSeconds % 60).padStart(2, '0')}` }) : t('qm.record')}
                    on={rec.isRecording}
                    onClick={async () => {
                      if (!rec.ffmpegAvailable) { toast(t('qm.ffmpegNeeded'), 'error'); return; }
                      await run(rpc<RecorderStatus>('recorder.toggleRecord').then((s) => { if (s) setRecorder(s); }), t('qm.recordToggleFailed'));
                    }}
                  />
                  {rec.isReplayActive && (
                    <Tile icon={Save} label={t('qm.saveReplay')} onClick={() => run(rpc<{ file: string | null }>('recorder.saveReplay').then((r) => toast(r?.file ? t('qm.replaySaved') : t('qm.replayEmpty'), r?.file ? 'success' : 'error')), t('qm.replayFailed'))} />
                  )}
                </>
              )}
              {on('mouse_mode') && (
                <>
                  <Tile icon={Keyboard} label={t('qm.keyboard')} onClick={() => command('osk_toggle')} />
                  <Tile icon={MousePointer2} label={t('qm.touchpad')} onClick={() => command('touchpad_toggle')} />
                  <Tile icon={Mouse} label={t('qm.mouseMode')} on={mouseOn} onClick={() => run(rpc('controller.toggleMouse'), t('qm.mouseToggleFailed'))} />
                </>
              )}
              {on('connectivity') && (
                <>
                  {da.wifiAvailable && <Tile icon={Wifi} label={t('qm.wifi')} on={da.wifiEnabled} onClick={() => disp('system.toggleRadio', { kind: 'wifi', enabled: !da.wifiEnabled })} />}
                  {da.bluetoothAvailable && <Tile icon={Bluetooth} label={t('qm.bluetooth')} on={da.bluetoothEnabled} onClick={() => disp('system.toggleRadio', { kind: 'bluetooth', enabled: !da.bluetoothEnabled })} />}
                  <Tile icon={da.muted ? VolumeX : Volume2} label={t(da.muted ? 'qm.muted' : 'qm.soundOn')} on={!da.muted} onClick={() => disp('audio.setMute', { muted: !da.muted })} />
                </>
              )}
              {on('macros') && macros.map((m) => (
                <Tile key={m.id} icon={Zap} label={m.name || t('qm.macro')} onClick={() => rpc('macros.run', { id: m.id }).catch(() => toast(t('qm.macroFailed'), 'error'))} />
              ))}
            </div>
          </Card>

          {on('bt_audio') && da.bluetoothAvailable && da.bluetoothEnabled && <BtAudio />}

          {showHwCard && (
            <Card title={t('qm.hwTitle')} className="qs-hw">
              {capabilities.supportsFanControl && (
                <Choice
                  label={t('qm.fan')}
                  value={perf.fanMode}
                  options={[
                    { v: 'auto', l: t('qm.fanAuto') },
                    { v: 'quiet', l: t('qm.fanQuiet') },
                    { v: 'balanced', l: t('qm.fanBalanced') },
                    { v: 'cool', l: t('qm.fanCool') },
                    ...(perf.fanCurve?.length ? [{ v: 'custom', l: t('qm.fanCustom') }] : []),
                    ...(perf.fanMode === 'manual' ? [{ v: 'manual', l: t('qm.fanManual', { pct: perf.manualFanPercent }) }] : []),
                  ]}
                  onChange={(v) => patch('perf.set', { fanMode: v })}
                  wrap
                />
              )}
              {capabilities.supportsRgb && (
                <Toggle label={t('qm.stickRgb')} checked={config.controller.rgbMode !== 'off'} onChange={(v) => patch('controller.set', { rgbMode: v ? 'solid' : 'off' })} />
              )}
              {capabilities.supportsChargeLimit && capabilities.hasBattery && (
                <>
                  <Toggle
                    label={t('qm.chargeLimit')}
                    sub={perf.chargeLimitEnabled ? t('qm.chargeLimitOnSub', { pct: perf.chargeLimitPercent }) : t('qm.chargeLimitOffSub')}
                    checked={perf.chargeLimitEnabled}
                    onChange={(v) => patch('perf.set', { chargeLimitEnabled: v })}
                  />
                  {plugged && (
                    <Toggle label={t('qm.bypassCharge')} sub={t('qm.bypassChargeSub')} checked={perf.chargeBypassEnabled} onChange={(v) => patch('perf.set', { chargeBypassEnabled: v })} />
                  )}
                </>
              )}
            </Card>
          )}

          {on('upscaler') && (
            <Card className="qs-up">
              <Toggle label={t('qm.autoUpscale')} checked={config.upscaler.autoUpscaleEnabled} onChange={(v) => patch('upscaler.set', { autoUpscaleEnabled: v })} />
            </Card>
          )}

          {on('connectivity') && (
            <div className="qs-tiles qs-power">
              <Tile icon={Moon} label={t('qm.sleep')} onClick={() => run(rpc('system.powerAction', { action: 'sleep' }), t('qm.sleepFailed'))} />
              <Tile icon={RotateCcw} label={t('qm.reboot')} confirm={t('qm.rebootConfirm')} onClick={() => run(rpc('system.powerAction', { action: 'reboot' }), t('qm.rebootFailed'))} />
              <Tile icon={Power} label={t('qm.shutdown')} confirm={t('qm.shutdownConfirm')} onClick={() => run(rpc('system.powerAction', { action: 'shutdown' }), t('qm.shutdownFailed'))} />
            </div>
          )}
        </div>
        <Toasts />
      </div>
    </>
  );
}
