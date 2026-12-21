import { useState } from 'react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import type { ToolStatusItem } from '../types';

export function useToolInstall() {
  const { setTools, toast, toolProgress } = useApp();
  const { t } = useI18n();
  const [busyId, setBusyId] = useState<string | null>(null);

  const install = async (toolId: string) => {
    if (busyId) return;
    setBusyId(toolId);
    try {
      const res = await rpc<{ ok: boolean; message: string; tools: ToolStatusItem[] }>('tools.install', { toolId });
      if (Array.isArray(res?.tools)) setTools(res.tools);
      toast(res?.message || (res?.ok ? t('common.installed') : t('common.installFailed')), res?.ok ? 'success' : 'error');
    } catch (e: any) {
      toast(t('common.installFailedDetail', { msg: e?.message ?? '' }), 'error');
    } finally {
      setBusyId(null);
    }
  };

  const progressFor = (toolId: string) =>
    busyId === toolId ? (toolProgress?.toolId === toolId ? toolProgress : { toolId, percent: -1, message: t('common.preparing') }) : null;

  return { install, busyId, progressFor };
}
