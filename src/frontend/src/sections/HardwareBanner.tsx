import { useState } from 'react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useTelemetry } from '../telemetry';

/**
 * Shown only on hardware that supports EC/TDP control when a concrete prerequisite (admin or PawnIO or EC conflict) is missing.
 * On standard Windows desktop/laptop PCs without handheld EC control, returns null cleanly without alarming warnings.
 */
export function HardwareBanner() {
  const { command, setTools, toast, toolProgress, capabilities } = useApp();
  const { t } = useI18n();
  const tel = useTelemetry();
  const [busy, setBusy] = useState(false);

  const hwCapable = capabilities.supportsTdp || capabilities.supportsFanControl || capabilities.supportsRgb;
  if (!hwCapable) return null;
  if (!tel.simulationMode && tel.fanWriteVerified !== false) return null;

  let text = '';
  let action: { label: string; run: () => void } | null = null;

  if (!tel.isElevated) {
    text = t('hw.needAdmin');
    action = { label: t('hw.restartAdmin'), run: () => command('restart_admin') };
  } else if (!tel.pawnIoReady && (capabilities.supportsFanControl || capabilities.supportsTdp)) {
    text = t('hw.needPawnIo');
    action = {
      label: busy ? (toolProgress?.message || t('hw.downloading')) : t('hw.installPawnIo'),
      run: async () => {
        if (busy) return;
        setBusy(true);
        try {
          const res = await rpc<{ ok: boolean; message: string; tools: any[] }>('tools.install', { toolId: 'pawnio' });
          if (Array.isArray(res?.tools)) setTools(res.tools);
          toast(res?.message || (res?.ok ? t('hw.pawnIoOk') : t('hw.pawnIoFail')), res?.ok ? 'success' : 'error');
        } catch (e: any) {
          toast(t('hw.pawnIoFailDetail', { msg: e?.message ?? '' }), 'error');
        } finally {
          setBusy(false);
        }
      },
    };
  } else if (capabilities.supportsFanControl && tel.fanWriteVerified === false) {
    text = t('hw.ecConflict');
  } else {
    return null;
  }

  return (
    <div className="hw-banner" role="status">
      <span>{text}</span>
      {action && (
        <button type="button" className="sys-btn" data-tone="primary" aria-disabled={busy || undefined} onClick={action.run}>
          {action.label}
        </button>
      )}
    </div>
  );
}
