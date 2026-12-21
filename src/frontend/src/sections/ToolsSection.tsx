import { useState } from 'react';
import { Check, AlertTriangle, XCircle, MinusCircle } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import type { DiagnosticItem, StorageBatteryHealthReport } from '../types';
import { Action, Btn, Group, Info } from './controls';
import { useToolInstall } from './useToolInstall';
import { CleanupGroup, StorageGroup } from './ToolsExtras';

const STATUS_ICON = { pass: Check, warn: AlertTriangle, fail: XCircle, sim: MinusCircle };

export function ToolsSection() {
  const { boot, capabilities, command, toast } = useApp();
  const { t } = useI18n();
  const { install, busyId, progressFor } = useToolInstall();
  const [diag, setDiag] = useState<DiagnosticItem[] | null>(null);
  const [diagBusy, setDiagBusy] = useState(false);
  const [health, setHealth] = useState<StorageBatteryHealthReport | null>(null);
  const [upd, setUpd] = useState<any>(null);

  const hwCapable = capabilities.supportsTdp || capabilities.supportsFanControl || capabilities.supportsRgb;

  const runDiag = async () => {
    setDiagBusy(true);
    try {
      setDiag(await rpc<DiagnosticItem[]>('diagnostics.run'));
      setHealth(await rpc<StorageBatteryHealthReport>('diagnostics.getHealth'));
    } catch (e: any) {
      toast(t('tools.diagFail', { msg: e.message }), 'error');
    } finally {
      setDiagBusy(false);
    }
  };

  const fixAction = (id: string) => {
    if (id === 'restart_admin') command('restart_admin');
    else if (id.startsWith('install_')) install(id.slice(8));
  };

  const visibleTools = boot.tools.filter((tool) => hwCapable || tool.id !== 'pawnio');

  return (
    <div className="sys-section" data-section="tools">
      <Group title={t('tools.driversGroup')}>
        {visibleTools.map((tool) => {
          const p = progressFor(tool.id);
          return (
            <div key={tool.id} className="sys-row tool-row" data-installed={tool.installed}>
              <span className="sys-row-text">
                <span className="sys-label">{tool.name} <span className="tool-cat">{tool.category}</span></span>
                <span className="sys-sub">{p ? p.message : `${tool.description} · ${tool.installedVersion}`}</span>
                {p && p.percent >= 0 && <span className="sys-progress"><span style={{ width: `${p.percent}%` }} /></span>}
              </span>
              <Btn
                tone={tool.installed ? undefined : 'primary'}
                busy={!!busyId}
                onClick={() => install(tool.id)}
              >
                {p ? t('common.installing') : tool.installMethod === 'manual' ? t('common.openSite') : tool.installed ? t('common.reinstall') : t('common.install')}
              </Btn>
            </div>
          );
        })}
      </Group>

      <Group title={t('tools.diagGroup')}>
        <Action label={diag ? t('tools.rerunDiag') : t('tools.runDiag')} sub={t('tools.diagSub')} busy={diagBusy} onClick={runDiag} />
        {diag?.map((d) => {
          const Icon = STATUS_ICON[d.status] ?? MinusCircle;
          return (
            <div key={d.id} className="sys-row diag-row" data-status={d.status}>
              <Icon className="diag-icon" aria-label={d.status} />
              <span className="sys-row-text">
                <span className="sys-label">{d.name}</span>
                <span className="sys-sub">{d.detail}</span>
              </span>
              {d.actionId && d.actionLabel && <Btn tone="primary" onClick={() => fixAction(d.actionId!)}>{d.actionLabel}</Btn>}
            </div>
          );
        })}
        {hwCapable && (
          <Action
            label={t('tools.reapply')}
            sub={t('tools.reapplySub')}
            onClick={async () => {
              try {
                await rpc('healer.healNow');
                toast(t('tools.reapplyOk'), 'success');
              } catch (e: any) { toast(t('tools.reapplyFail', { msg: e?.message ?? '' }), 'error'); }
            }}
          />
        )}
      </Group>

      <CleanupGroup />
      <StorageGroup />

      {health && (
        <Group title={t('tools.healthGroup')}>
          {capabilities.hasBattery && health.batteryDesignWh > 0 && (
            <Info
              label={t('tools.battHealth')}
              value={`${health.batteryHealthPercent.toFixed(0)}%`}
              sub={t('tools.battCycles', { full: health.batteryFullWh.toFixed(1), design: health.batteryDesignWh.toFixed(1), cycles: health.batteryCycleCount })}
              tone={health.batteryHealthPercent < 70 ? 'warn' : 'ok'}
            />
          )}
          {health.drives.map((d) => (
            <Info
              key={d.driveLetter + d.model}
              label={`${d.driveLetter} ${d.model}`}
              value={t('tools.driveFree', { gb: d.freeGb.toFixed(0) })}
              sub={[d.temperatureC != null ? `${d.temperatureC}°C` : '', d.wearPercent != null ? t('tools.driveWear', { pct: d.wearPercent }) : '', d.healthStatus].filter(Boolean).join(' · ')}
              tone={d.usedPercent > 92 ? 'warn' : 'ok'}
            />
          ))}
        </Group>
      )}

      <Group title={t('tools.versionGroup')}>
        <Info label={t('app.name')} value={boot.appVersion || t('common.unknown')} />
        <Info label={t('tools.gpuDriver')} value={boot.telemetry.gpuDriverVersion || t('common.unknown')} sub={boot.telemetry.gpuName} />
        {upd && <Info label={t('tools.latestTools')} value={`${upd.pawnIoLatest} / ${upd.magpieLatest}`} />}
        <div className="sys-inline-actions">
          <Btn onClick={() => rpc('updates.check').then(setUpd).catch((e: any) => toast(t('tools.checkFail', { msg: e?.message ?? '' }), 'error'))}>{t('tools.checkUpdates')}</Btn>
          {upd?.amdDriverUrl && <Btn onClick={() => window.open(upd.amdDriverUrl, '_blank')}>{t('tools.amdDriverPage')}</Btn>}
        </div>
      </Group>
    </div>
  );
}
