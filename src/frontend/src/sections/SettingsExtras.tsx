import { useEffect, useState } from 'react';
import { Headphones, RefreshCw } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { Action, Btn, Choice, Group, Info, Slider, TextField, Toggle } from './controls';

export function QuickMenuGroup() {
  const { config, patch, command } = useApp();
  const { t } = useI18n();
  return (
    <Group title={t('set.quickMenuGroup')}>
      <Slider
        label={t('set.panelOpacity')}
        sub={t('set.panelOpacitySub')}
        value={config.theme.quickMenuOpacity}
        min={30}
        max={100}
        step={5}
        unit="%"
        onCommit={(v) => patch('config.setTheme', { quickMenuOpacity: v })}
      />
      <Choice
        label={t('set.dockPos')}
        value={config.theme.quickMenuDock}
        options={[
          { v: 'auto', l: t('set.dockAuto') },
          { v: 'right', l: t('set.dockRight') },
          { v: 'bottom', l: t('set.dockBottom') },
        ]}
        onChange={(v) => patch('config.setTheme', { quickMenuDock: v })}
      />
      <Action label={t('set.openNow')} onClick={() => command('toggle_sidebar')} />
    </Group>
  );
}

export function WidgetsGroup() {
  const { config, patch } = useApp();
  const { t } = useI18n();
  const w = config.widgets;
  return (
    <Group title={t('set.widgetsGroup')} note={t('set.widgetsNote')}>
      <Toggle label={t('set.weather')} checked={w.weatherEnabled} onChange={(v) => patch('config.setHomeWidgets', { weatherEnabled: v })} />
      {w.weatherEnabled && (
        <TextField label={t('set.city')} value={w.weatherCity} placeholder={t('set.cityPlaceholder')} onCommit={(v) => patch('config.setHomeWidgets', { weatherCity: v })} />
      )}
      <Toggle label={t('set.calendar')} checked={w.calendarEnabled} onChange={(v) => patch('config.setHomeWidgets', { calendarEnabled: v })} />
      {w.calendarEnabled && (
        <TextField label={t('set.icalUrl')} value={w.icalUrl} placeholder="https://calendar.google.com/…/basic.ics" secret onCommit={(v) => patch('config.setHomeWidgets', { icalUrl: v })} />
      )}
    </Group>
  );
}

type BtDevice = { id: string; name: string; connected: boolean };

export function BluetoothGroup() {
  const { toast } = useApp();
  const { t } = useI18n();
  const [list, setList] = useState<BtDevice[] | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const load = () => rpc<BtDevice[]>('bluetooth.list').then(setList).catch(() => setList([]));
  useEffect(() => { load(); }, []);

  const toggle = async (d: BtDevice) => {
    setBusy(d.id);
    try {
      const r = await rpc<{ ok: boolean; devices: BtDevice[] }>('bluetooth.connect', { id: d.id, connect: !d.connected });
      const devices = Array.isArray(r?.devices) ? r.devices : list ?? [];
      setList(devices);
      const now = devices.find((x) => x.id === d.id)?.connected;
      if (!r?.ok || now === d.connected) toast(t(d.connected ? 'qm.btDisconnectFailed' : 'qm.btConnectFailed', { name: d.name }), 'error');
    } catch (e: any) {
      toast(t('qm.btConnectError', { name: d.name, msg: e?.message ?? '' }), 'error');
    } finally {
      setBusy(null);
    }
  };

  return (
    <Group title={t('set.btGroup')} note={t('set.btNote')}>
      {list === null && <p className="sys-empty">{t('set.btScanning')}</p>}
      {list?.length === 0 && <p className="sys-empty">{t('set.btEmpty')}</p>}
      {list?.map((d) => (
        <div key={d.id} className="sys-row bt-row" data-connected={d.connected}>
          <Headphones className="bt-icon" aria-hidden />
          <span className="sys-row-text">
            <span className="sys-label">{d.name}</span>
            <span className="sys-sub">{busy === d.id ? t(d.connected ? 'set.btDisconnecting' : 'set.btConnecting') : t(d.connected ? 'qm.btConnected' : 'set.btNotConnected')}</span>
          </span>
          <Btn tone={d.connected ? undefined : 'primary'} busy={!!busy} onClick={() => toggle(d)}>{t(d.connected ? 'set.btDisconnect' : 'qm.btConnect')}</Btn>
        </div>
      ))}
      <div className="sys-inline-actions">
        <Btn onClick={load}><RefreshCw /> {t('common.refresh')}</Btn>
        <Btn onClick={() => rpc('system.powerAction', { action: 'bluetooth_settings' }).catch(() => toast(t('set.btSettingsFail'), 'error'))}>{t('set.btSettings')}</Btn>
      </div>
    </Group>
  );
}

export function IntegrationsGroup() {
  const { config, patch } = useApp();
  const { t } = useI18n();
  const i = config.integrations;
  return (
    <Group title={t('set.integrationsGroup')}>
      <TextField
        label={t('set.sgdbKey')}
        sub={t('set.sgdbKeySub')}
        value={i.steamGridDbApiKey}
        secret
        placeholder={t('set.sgdbPlaceholder')}
        onCommit={(v) => patch('config.setIntegrations', { steamGridDbApiKey: v })}
      />
      <Toggle label={t('set.achievements')} sub={t('set.achievementsSub')} checked={i.achievementsEnabled} onChange={(v) => patch('config.setIntegrations', { achievementsEnabled: v })} />
    </Group>
  );
}

export function BackupGroup() {
  const { toast } = useApp();
  const { t } = useI18n();
  return (
    <Group title={t('set.backupGroup')}>
      <Action
        label={t('set.backupSave')}
        sub={t('set.backupSaveSub')}
        onClick={async () => {
          try {
            const r = await rpc<{ saved: boolean; path?: string }>('backup.save');
            if (r?.saved) toast(r.path ? t('set.backupSavedFile', { file: r.path.split('\\').pop() ?? '' }) : t('set.backupSaved'), 'success');
          } catch (e: any) { toast(t('set.backupSaveFail', { msg: e?.message ?? '' }), 'error'); }
        }}
      />
      <Action
        label={t('set.backupRestore')}
        sub={t('set.backupRestoreSub')}
        onClick={async () => {
          try {
            const r = await rpc<{ ok: boolean; message: string }>('backup.restore');
            if (r?.message) toast(r.message, r.ok ? 'success' : 'error');
          } catch (e: any) { toast(t('set.backupRestoreFail', { msg: e?.message ?? '' }), 'error'); }
        }}
      />
    </Group>
  );
}

type UpdateInfo = { configured?: boolean; latest?: string; current?: string; newer?: boolean; asset?: string; error?: string };

export function UpdateGroup() {
  const { config, patch, boot, toast, toolProgress } = useApp();
  const { t } = useI18n();
  const [info, setInfo] = useState<UpdateInfo | null>(null);
  const [busy, setBusy] = useState(false);
  const progress = toolProgress?.toolId === 'update' ? toolProgress : null;
  useEffect(() => setInfo(null), [config.integrations.updateRepo]);

  const check = async () => {
    setBusy(true);
    try { setInfo(await rpc<UpdateInfo>('update.check')); }
    catch (e: any) { setInfo({ error: t('tools.checkFail', { msg: e?.message ?? '' }) }); }
    finally { setBusy(false); }
  };
  const apply = async (args: object) => {
    setBusy(true);
    try {
      const r = await rpc<{ ok: boolean; message: string }>('update.apply', args);
      if (r?.message) toast(r.message, r.ok ? 'success' : 'error');
    } catch (e: any) { toast(t('set.updateFail', { msg: e?.message ?? '' }), 'error'); }
    finally { setBusy(false); }
  };

  return (
    <Group title={t('set.updateGroup')}>
      <Info label={t('set.currentVersion')} value={boot.appVersion ?? ''} />
      <TextField
        label={t('set.updateRepo')}
        sub={t('set.updateRepoSub')}
        value={config.integrations.updateRepo}
        placeholder="owner/repo"
        onCommit={(v) => patch('config.setIntegrations', { updateRepo: v })}
      />
      {config.integrations.updateRepo && (
        <Action label={busy && !progress ? t('set.checking') : t('set.checkNew')} busy={busy} onClick={check}>
          {info?.latest ? (info.newer ? t('set.updateAvailable', { ver: info.latest }) : t('set.upToDate')) : '›'}
        </Action>
      )}
      {info?.error && <p className="sys-note sys-note-error">{info.error}</p>}
      {info?.newer && info.asset && (
        <Action label={progress ? progress.message : t('set.updateTo', { ver: info.latest ?? '' })} tone="primary" busy={busy} onClick={() => apply({ url: info.asset })} />
      )}
      <Action label={t('set.updateZip')} sub={t('set.updateZipSub')} busy={busy} onClick={() => apply({ local: true })} />
    </Group>
  );
}
