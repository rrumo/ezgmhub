import { useEffect, useState } from 'react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useT } from '../telemetry';
import { BackupGroup, BluetoothGroup, IntegrationsGroup, QuickMenuGroup, UpdateGroup, WidgetsGroup } from './SettingsExtras';
import type { DisplayAudioState } from '../types';
import { Action, Choice, Group, Info, Slider, Toggle } from './controls';

const RES_LABEL = (r: string) => r.replace('x', ' × ');

export function SettingsSection() {
  const { config, boot, capabilities, patch, setDisplay, command, toast } = useApp();
  const { t } = useI18n();
  const tel = useT((x) => ({ deviceModel: x.deviceModel, isElevated: x.isElevated, cpuName: x.cpuName }));
  const th = config.theme;
  const [da, setDa] = useState<DisplayAudioState>(boot.displayAudio);
  useEffect(() => setDa(boot.displayAudio), [boot.displayAudio]);
  useEffect(() => { rpc<DisplayAudioState>('display.getState').then((d) => { setDa(d); setDisplay(d); }).catch(() => {}); }, []);

  const setDisp = async (method: string, params: object) => {
    try {
      const d = await rpc<DisplayAudioState>(method, params);
      if (!d) return;
      setDa(d);
      setDisplay(d);
    } catch (e: any) {
      setDa({ ...boot.displayAudio });
      toast(t('app.changeFailed', { msg: e?.message ?? '' }), 'error');
    }
  };

  const resOptions = [...new Set([da.currentResolution, ...da.availableResolutions.slice(0, 4)].filter(Boolean))];
  const hwCapable = capabilities.supportsTdp || capabilities.supportsFanControl || capabilities.supportsRgb;
  const deviceLabel = capabilities.modelName || tel.deviceModel || t('set.genericPc');
  const langVal = config.general.language === 'en' ? 'en' : config.general.language === 'ko' ? 'ko' : 'auto';

  return (
    <div className="sys-section" data-section="settings">
      <Group title={t('set.appearanceGroup')}>
        <Choice
          label={t('set.language')}
          sub={t('set.languageSub')}
          value={langVal}
          options={[
            { v: 'auto', l: t('set.langAuto') },
            { v: 'en', l: t('set.langEn') },
            { v: 'ko', l: t('set.langKo') },
          ]}
          onChange={(v) => patch('config.setGeneral', { language: v })}
        />
        <Choice
          label={t('set.colorScheme')}
          sub={t('set.colorSchemeSub')}
          value={th.colorScheme === 'light' ? 'light' : th.colorScheme === 'auto' ? 'auto' : 'dark'}
          options={[
            { v: 'dark', l: t('set.schemeDark') },
            { v: 'light', l: t('set.schemeLight') },
            { v: 'auto', l: t('common.auto') },
          ]}
          onChange={(v) => patch('config.setTheme', { colorScheme: v })}
        />
        <Toggle label={t('set.ambient')} sub={t('set.ambientSub')} checked={th.ambientEnabled ?? true} onChange={(v) => patch('config.setTheme', { ambientEnabled: v })} />
        <Toggle label={t('set.reduceMotion')} sub={t('set.reduceMotionSub')} checked={th.reduceMotion ?? false} onChange={(v) => patch('config.setTheme', { reduceMotion: v })} />
        <Toggle label={t('set.bootIntro')} checked={th.bootIntroEnabled} onChange={(v) => patch('config.setTheme', { bootIntroEnabled: v })} />
        <Toggle label={t('set.dynamicTint')} sub={t('set.dynamicTintSub')} checked={th.dynamicAccentEnabled} onChange={(v) => patch('config.setTheme', { dynamicAccentEnabled: v })} />
      </Group>

      <QuickMenuGroup />
      <WidgetsGroup />

      <Group title={t('set.audioGroup')}>
        <Toggle label={t('set.sfx')} checked={th.soundEnabled} onChange={(v) => patch('config.setTheme', { soundEnabled: v })} />
        <Toggle
          label={t('set.bgm')}
          sub={boot.customBgmUrl ? t('set.bgmSubCustom') : t('set.bgmSubDefault')}
          checked={th.bgmEnabled}
          onChange={(v) => patch('config.setTheme', { bgmEnabled: v })}
        />
        {th.bgmEnabled && (
          <>
            <Slider label={t('set.bgmVolume')} value={th.bgmVolume} min={0} max={100} unit="%" onCommit={(v) => patch('config.setTheme', { bgmVolume: v })} />
            <Action
              label={t('set.bgmPick')}
              sub={th.customBgmPath ? th.customBgmPath.split('\\').pop() : 'MP3 · WAV · OGG · FLAC'}
              onClick={async () => {
                try {
                  const res = await rpc<any>('bgm.pickCustomFile');
                  if (res?.config) patch('config.setTheme', {});
                } catch (e: any) { toast(t('set.bgmPickFail', { msg: e?.message ?? '' }), 'error'); }
              }}
            />
          </>
        )}
      </Group>

      <Group title={t('set.displayGroup')}>
        {da.brightnessSupported && (
          <Slider label={t('qm.brightness')} value={da.brightness} min={5} max={100} unit="%" onCommit={(v) => setDisp('display.setBrightness', { value: v })} />
        )}
        <Slider label={t('qm.volume')} value={da.volume} min={0} max={100} unit="%" onCommit={(v) => setDisp('audio.setVolume', { value: v })} />
        {da.availableResolutions.length > 1 && (
          <Choice
            label={t('set.resolution')}
            value={da.currentResolution}
            options={resOptions.map((r) => ({ v: r, l: RES_LABEL(r) }))}
            onChange={(v) => {
              const [w, h] = v.split('x').map(Number);
              setDisp('display.setMode', { width: w, height: h, hz: da.currentRefreshRate });
            }}
            wrap
          />
        )}
        {da.availableRefreshRates.length > 1 && (
          <Choice
            label={t('qm.refreshRate')}
            sub={capabilities.hasBattery ? t('set.refreshSub') : undefined}
            value={da.currentRefreshRate}
            options={da.availableRefreshRates.map((hz) => ({ v: hz, l: `${hz}Hz` }))}
            onChange={(v) => {
              const [w, h] = da.currentResolution.split('x').map(Number);
              setDisp('display.setMode', { width: w, height: h, hz: v });
            }}
          />
        )}
        <Choice
          label={t('set.hud')}
          sub={t('set.hudSub')}
          value={config.hud.style}
          options={[
            { v: 'off', l: t('common.off') },
            { v: 'pill', l: t('set.hudPill') },
            { v: 'oneline', l: t('set.hudOneLine') },
            { v: 'twoline', l: t('set.hudTwoLine') },
          ]}
          onChange={(v) => patch('config.setHud', { style: v })}
        />
        {config.hud.style !== 'off' && (
          <Choice
            label={t('set.hudPos')}
            value={config.hud.position}
            options={[
              { v: 'top-left', l: t('set.posTL') },
              { v: 'top-right', l: t('set.posTR') },
              { v: 'bottom-left', l: t('set.posBL') },
              { v: 'bottom-right', l: t('set.posBR') },
            ]}
            onChange={(v) => patch('config.setHud', { position: v })}
            wrap
          />
        )}
      </Group>

      <BluetoothGroup />

      <Group title={t('set.consoleModeGroup')} note={t('set.consoleModeNote')}>
        <Toggle label={t('set.startWithWindows')} checked={config.general.startWithWindows} onChange={(v) => patch('config.setGeneral', { startWithWindows: v })} />
        {config.general.startWithWindows && (
          <Toggle label={t('set.startMinimized')} sub={t('set.startMinimizedSub')} checked={config.general.startMinimizedToTray} onChange={(v) => patch('config.setGeneral', { startMinimizedToTray: v })} />
        )}
        <Toggle label={t('set.hideWhilePlaying')} sub={t('set.hideWhilePlayingSub')} checked={config.general.hideWhilePlaying ?? true} onChange={(v) => patch('config.setGeneral', { hideWhilePlaying: v })} />
        <Toggle label={t('set.autoAddDesktop')} sub={t('set.autoAddDesktopSub')} checked={config.library?.autoAddDesktop ?? true} onChange={(v) => patch('config.setLibrary', { autoAddDesktop: v })} />
        <Toggle label={t('set.returnAfterGame')} sub={t('set.returnAfterGameSub')} checked={config.general.returnAfterGame ?? true} onChange={(v) => patch('config.setGeneral', { returnAfterGame: v })} />
      </Group>

      {(hwCapable || capabilities.hasBattery) && (
        <Group title={t('set.sleepGroup')}>
          {hwCapable && (
            <Toggle label={t('set.wakeupHealer')} sub={t('set.wakeupHealerSub')} checked={config.general.wakeupHealerEnabled} onChange={(v) => patch('config.setGeneral', { wakeupHealerEnabled: v })} />
          )}
          {capabilities.hasBattery && (
            <Choice
              label={t('set.autoHibernate')}
              value={config.general.autoHibernateIdleMinutes}
              options={[
                { v: 0, l: t('common.off') },
                { v: 10, l: t('set.min10') },
                { v: 20, l: t('set.min20') },
                { v: 30, l: t('set.min30') },
                { v: 60, l: t('qm.h1') },
              ]}
              onChange={(v) => patch('config.setGeneral', { autoHibernateIdleMinutes: v })}
              wrap
            />
          )}
        </Group>
      )}

      <IntegrationsGroup />
      <BackupGroup />
      <UpdateGroup />

      <Group title={t('set.deviceGroup')}>
        <Info label={deviceLabel} value={tel.isElevated ? t('set.admin') : t('set.standardUser')} sub={tel.cpuName} />
        {!tel.isElevated && hwCapable && (
          <Action label={t('hw.restartAdmin')} sub={t('set.restartAdminSub')} onClick={() => command('restart_admin')} />
        )}
        {!capabilities.isAyaneoDevice && capabilities.isAmdApu && (
          <Toggle
            label={t('set.forceHw')}
            sub={t('set.forceHwSub')}
            checked={config.general.forceHardwareMode}
            onChange={(v) => patch('config.setGeneral', { forceHardwareMode: v })}
          />
        )}
        <Action label={t('set.exitApp')} tone="danger" onClick={() => command('exit')} />
      </Group>
    </div>
  );
}
