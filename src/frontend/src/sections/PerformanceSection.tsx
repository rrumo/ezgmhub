import { memo } from 'react';
import { Sparkles } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useT, useTelemetry } from '../telemetry';
import { Action, Btn, Choice, Group, Info, Meter, Slider, Toggle } from './controls';
import { HardwareBanner } from './HardwareBanner';
import { FanCurveEditor } from './FanCurveEditor';
import { BatteryGraph } from './BatteryGraph';

type Mode = 'auto' | 'eco' | 'balanced' | 'performance' | 'turbo' | 'custom';

const LiveMeters = memo(function LiveMeters({ thermalCap }: { thermalCap: number }) {
  const { capabilities } = useApp();
  const { t } = useI18n();
  const tel = useTelemetry();
  const hot = tel.cpuTempC >= thermalCap - 3;

  return (
    <>
      <div className="sys-meters">
        {capabilities.supportsTdp ? (
          <Meter label={t('perf.meterPower')} value={Math.round(tel.currentTdpWatts)} max={30} unit="W" />
        ) : (
          <Meter label={t('perf.meterCpu')} value={Math.round(tel.cpuUsagePercent)} max={100} unit="%" />
        )}
        <Meter
          label={t('perf.meterTemp')}
          value={Math.round(tel.cpuTempC)}
          max={100}
          unit="°C"
          display={tel.cpuTempC > 0 ? undefined : '—'}
          tone={hot ? 'bad' : tel.cpuTempC > 75 ? 'warn' : 'ok'}
        />
        {capabilities.supportsFanControl ? (
          <Meter
            label={t('perf.meterFan')}
            value={tel.fanAuto ? 0 : tel.fanPercent}
            max={100}
            unit="%"
            display={tel.fanAuto ? t('common.auto') : undefined}
          />
        ) : (
          <Meter label={t('perf.meterGpu')} value={Math.round(tel.gpuUsagePercent)} max={100} unit="%" />
        )}
        {tel.liveFps > 0 || !capabilities.hasBattery ? (
          <Meter
            label={t('perf.meterFps')}
            value={tel.liveFps}
            max={120}
            unit=""
            display={tel.liveFps > 0 ? (tel.fpsLow1 > 0 ? `${tel.liveFps} · 1% ${tel.fpsLow1}` : `${tel.liveFps}`) : '—'}
            tone="ok"
          />
        ) : (
          <Meter
            label={t('perf.meterBattery')}
            value={tel.batteryPercent}
            max={100}
            unit="%"
            tone={tel.batteryPercent <= 15 && !tel.isPluggedIn ? 'bad' : 'ok'}
          />
        )}
      </div>
      {capabilities.supportsTdp && tel.optimizerStatus && <p className="sys-status-line">{tel.optimizerStatus}</p>}
    </>
  );
});

function AutoTuneNow() {
  const note = useT((x) => x.autoTuneNote);
  const gameId = useT((x) => x.activeGameId);
  const { games, capabilities } = useApp();
  const { t } = useI18n();
  if (!capabilities.supportsTdp || !gameId) return null;
  const g = games.find((x) => x.id === gameId);
  return (
    <div className="autotune-now" role="status">
      <Sparkles aria-hidden />
      <span><b>{g?.title ?? t('perf.runningGame')}</b> {note}</span>
    </div>
  );
}

function ChargingInfo() {
  const { t } = useI18n();
  const c = useT((x) => ({ plugged: x.isPluggedIn, w: x.chargeRateWatts, hold: x.chargeLimitHolding, drain: x.dischargeRateWatts }));
  if (!c.plugged) return null;
  let value = c.hold ? t('perf.chargeHold') : c.w > 0 ? t('perf.chargeRate', { w: c.w.toFixed(0) }) : t('perf.chargeConnected');
  let tone: 'warn' | undefined;
  let sub: string | undefined;
  if (!c.hold && c.w > 0 && c.w < 15) { tone = 'warn'; sub = t('perf.chargerWeak'); }
  if (!c.hold && c.drain > 0) { tone = 'warn'; sub = t('perf.chargerDrain'); value = t('perf.chargerLowPower'); }
  return <Info label={t('perf.charging')} value={value} tone={tone} sub={sub} />;
}

export function PerformanceSection() {
  const { config, capabilities, patch, boot, games, toast } = useApp();
  const { t } = useI18n();
  const activeId = useT((x) => x.activeGameId);
  const perf = config.performance;
  const mode: Mode = perf.autoOptimizeEnabled ? 'auto' : (perf.manualPreset as Mode);
  const rtss = boot.rtssInstalled ?? boot.tools.find((x) => x.id === 'rtss')?.installed;
  const magpie = boot.tools.find((x) => x.id === 'magpie')?.installed;
  const fpsOk = boot.fpsMonitor === '작동 중' || boot.fpsMonitor === 'Active';
  const learned = games
    .map((g) => ({ g, a: config.perGameProfiles[g.id]?.autoTune }))
    .filter((x) => x.a?.state === 'tuned');

  const modes: { v: Mode; l: string }[] = [
    { v: 'auto', l: t('common.auto') },
    { v: 'eco', l: t('perf.modeEco') },
    { v: 'balanced', l: t('perf.modeBalanced') },
    { v: 'performance', l: t('perf.modePerf') },
    { v: 'turbo', l: t('perf.modeTurbo') },
    { v: 'custom', l: t('perf.modeCustom') },
  ];

  const fanModes: { v: string; l: string }[] = [
    { v: 'auto', l: t('perf.fanAuto') },
    { v: 'quiet', l: t('perf.fanQuiet') },
    { v: 'balanced', l: t('perf.fanBalanced') },
    { v: 'cool', l: t('perf.fanCool') },
    { v: 'custom', l: t('perf.fanCustom') },
    { v: 'manual', l: t('perf.fanManual') },
  ];

  const fanSubs: Record<string, string> = {
    auto: t('perf.fanSubAuto'),
    quiet: t('perf.fanSubQuiet'),
    balanced: t('perf.fanSubBalanced'),
    cool: t('perf.fanSubCool'),
    custom: t('perf.fanSubCustom'),
    manual: t('perf.fanSubManual'),
  };

  const setMode = (m: Mode) =>
    patch('perf.set', m === 'auto' ? { autoOptimizeEnabled: true, manualPreset: 'auto' } : { autoOptimizeEnabled: false, manualPreset: m });

  return (
    <div className="sys-section" data-section="performance">
      <LiveMeters thermalCap={perf.thermalCapCelsius} />
      <HardwareBanner />
      <AutoTuneNow />

      {capabilities.supportsTdp && (
        <Group>
          <Action
            label={t('qm.oneClickTitle')}
            tone="primary"
            sub={t('perf.oneClickSub')}
            onClick={async () => { const r = await patch('perf.oneClick', { gameId: activeId }); if (r?.message) toast(r.message, 'success'); }}
          ><Sparkles /></Action>
        </Group>
      )}

      <Group
        title={t('perf.autoOptGroup')}
        note={!fpsOk && !rtss && capabilities.supportsTdp ? t('perf.autoOptNote') : undefined}
      >
        {capabilities.supportsTdp && (
          <Toggle
            label={t('perf.autoTuneLabel')}
            sub={t('perf.autoTuneSub')}
            checked={perf.autoTuneEnabled}
            onChange={(v) => patch('perf.set', { autoTuneEnabled: v, ...(v ? { autoOptimizeEnabled: true, manualPreset: 'auto' } : {}) })}
          />
        )}
        {(!capabilities.supportsTdp || perf.autoTuneEnabled) && (
          <>
            {capabilities.supportsTdp && (
              <Choice
                label={t('perf.targetFps')}
                value={perf.targetFpsAutopilot}
                options={[{ v: 0, l: t('common.auto') }, { v: 30, l: '30' }, { v: 40, l: '40' }, { v: 60, l: '60' }]}
                onChange={(v) => patch('perf.set', { targetFpsAutopilot: v })}
              />
            )}
            <Toggle label={t('perf.autoRefresh')} sub={t('perf.autoRefreshSub')} checked={perf.autoRefreshRate} onChange={(v) => patch('perf.set', { autoRefreshRate: v })} />
            <Toggle label={t('perf.autoFpsCap')} sub={rtss ? t('perf.autoFpsCapOk') : t('perf.autoFpsCapNeedRtss')} checked={perf.autoFpsCap} onChange={(v) => patch('perf.set', { autoFpsCap: v })} />
            {capabilities.supportsTdp && (
              <Toggle label={t('perf.autoRes')} sub={t('perf.autoResSub')} checked={perf.autoResolution} onChange={(v) => patch('perf.set', { autoResolution: v })} />
            )}
          </>
        )}
      </Group>

      {capabilities.supportsTdp && learned.length > 0 && (
        <Group title={t('perf.learnedGroup')}>
          {learned.map(({ g, a }) => (
            <div key={g.id} className="sys-row learned-row">
              <span className="sys-row-text">
                <span className="sys-label">{g.title}</span>
                <span className="sys-sub">
                  {t('perf.learnedMeta', { fps: a!.targetFps, batt: a!.tdpBattery, ac: a!.tdpAc })}
                  {a!.refreshHz ? ` · ${a!.refreshHz}Hz` : ''}
                  {a!.fpsCap ? t('perf.learnedCap') : ''}
                  {a!.avgFps ? t('perf.learnedAvg', { fps: a!.avgFps }) : ''}
                </span>
              </span>
              <Btn onClick={() => patch('perf.resetLearning', { gameId: g.id })}>{t('perf.remeasure')}</Btn>
            </div>
          ))}
        </Group>
      )}

      {capabilities.supportsTdp && (
        <Group title={t('perf.powerGroup')}>
          <Choice label={t('qm.mode')} sub={mode === 'auto' ? t('perf.modeSubAuto') : t('perf.modeSubManual')} value={mode} options={modes} onChange={setMode} wrap />
          {mode === 'custom' && (
            <Slider label={t('perf.tdp')} value={perf.customTdpWatts} min={5} max={30} unit="W" onCommit={(v) => patch('perf.set', { customTdpWatts: v })} />
          )}
          {capabilities.hasBattery && (
            <Slider label={t('perf.batteryTdpCap')} value={perf.batteryTdpCapWatts} min={8} max={30} unit="W" onCommit={(v) => patch('perf.set', { batteryTdpCapWatts: v })} />
          )}
          <Slider label={t('perf.thermalCap')} sub={t('perf.thermalCapSub')} value={perf.thermalCapCelsius} min={65} max={95} unit="°C" onCommit={(v) => patch('perf.set', { thermalCapCelsius: v })} />
          <Choice
            label={t('perf.cpuBoost')}
            sub={perf.cpuBoostMode === 'auto' ? t('perf.cpuBoostAutoSub') : undefined}
            value={perf.cpuBoostMode}
            options={[{ v: 'auto', l: t('common.auto') }, { v: 'on', l: t('common.on') }, { v: 'off', l: t('common.off') }]}
            onChange={(v) => patch('perf.set', { cpuBoostMode: v })}
          />
          <Slider
            label={t('perf.gpuClockCap')}
            sub={t('perf.gpuClockCapSub')}
            value={perf.gpuClockCapMhz || 2200}
            min={800}
            max={2200}
            step={100}
            format={(v) => (v >= 2200 ? t('perf.unlimited') : `${v}MHz`)}
            onCommit={(v) => patch('perf.set', { gpuClockCapMhz: v >= 2200 ? 0 : v })}
          />
        </Group>
      )}

      {capabilities.supportsFanControl && (
        <Group title={t('perf.fanGroup')}>
          <Choice label={t('perf.fanCurve')} sub={fanSubs[perf.fanMode] ?? ''} value={perf.fanMode} options={fanModes} onChange={(v) => patch('perf.set', { fanMode: v })} wrap />
          {perf.fanMode === 'custom' && <FanCurveEditor curve={perf.fanCurve} />}
          {perf.fanMode === 'manual' && (
            <Slider label={t('perf.fanManualSpeed')} value={perf.manualFanPercent} min={20} max={100} unit="%" onCommit={(v) => patch('perf.set', { manualFanPercent: v })} />
          )}
        </Group>
      )}

      {capabilities.hasBattery && (
        <Group title={t('perf.batteryGroup')}>
          <BatteryGraph />
          {capabilities.supportsChargeLimit && (
            <>
              <Toggle
                label={t('qm.chargeLimit')}
                sub={t('perf.chargeLimitSub')}
                checked={perf.chargeLimitEnabled}
                onChange={(v) => patch('perf.set', { chargeLimitEnabled: v })}
              />
              {perf.chargeLimitEnabled && (
                <Slider label={t('perf.chargeLimitTarget')} value={perf.chargeLimitPercent} min={50} max={100} unit="%" onCommit={(v) => patch('perf.set', { chargeLimitPercent: v })} />
              )}
              <ChargingInfo />
              <Toggle label={t('qm.bypassCharge')} sub={t('qm.bypassChargeSub')} checked={perf.chargeBypassEnabled} onChange={(v) => patch('perf.set', { chargeBypassEnabled: v })} />
            </>
          )}
          {capabilities.supportsTdp && (
            <Choice
              label={t('qm.batteryTarget')}
              sub={perf.targetPlaytimeMinutes > 0 ? t('perf.targetPlaytimeSub') : undefined}
              value={perf.targetPlaytimeMinutes}
              options={[
                { v: 0, l: t('common.off') },
                { v: 60, l: t('qm.h1') },
                { v: 90, l: t('qm.h1_5') },
                { v: 120, l: t('qm.h2') },
                { v: 180, l: t('qm.h3') },
                { v: 240, l: t('qm.h4') },
              ]}
              onChange={(v) => patch('perf.setBatteryGuard', { targetPlaytimeMinutes: v })}
              wrap
            />
          )}
          {boot.displayAudio.brightnessSupported && (
            <Toggle label={t('perf.dockScenario')} sub={t('perf.dockScenarioSub')} checked={perf.autoPowerScenarioEnabled} onChange={(v) => patch('perf.setBatteryGuard', { autoPowerScenarioEnabled: v })} />
          )}
          <Toggle label={t('perf.lowBattWarn')} sub={t('perf.lowBattWarnSub')} checked={perf.lowBatteryWarning} onChange={(v) => patch('perf.set', { lowBatteryWarning: v })} />
          <Toggle label={t('perf.overheatWarn')} checked={perf.overheatWarning} onChange={(v) => patch('perf.set', { overheatWarning: v })} />
        </Group>
      )}

      <Group title={t('perf.upscaleGroup')} note={magpie ? undefined : t('perf.magpieMissing')}>
        <Toggle label={t('perf.autoUpscale')} checked={config.upscaler.autoUpscaleEnabled} onChange={(v) => patch('upscaler.set', { autoUpscaleEnabled: v })} />
        <Choice
          label={t('perf.filter')}
          value={config.upscaler.filter}
          options={[{ v: 'FSR', l: 'FSR' }, { v: 'NIS', l: 'NIS' }, { v: 'Lanczos', l: 'Lanczos' }, { v: 'Anime4K', l: 'Anime4K' }, { v: 'Nearest', l: t('perf.filterPixel') }]}
          onChange={(v) => patch('upscaler.set', { filter: v })}
          wrap
        />
        <Action label={t('perf.upscaleNow')} sub={t('perf.upscaleNowSub')} onClick={() => rpc('upscaler.triggerNow').catch(() => {})} />
      </Group>
    </div>
  );
}
