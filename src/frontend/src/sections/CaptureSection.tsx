import { useEffect, useRef, useState } from 'react';
import { Play, Share2, Copy, FolderOpen, Trash2, X } from 'lucide-react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import { useNavHandler } from '../nav';
import { useRestoreFocus } from '../hooks/useRestoreFocus';
import type { MediaItem, RecorderStatus } from '../types';
import { Action, Btn, Choice, Group, Toggle } from './controls';
import { useToolInstall } from './useToolInstall';

const fmtDur = (s: number) => `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;

// Release offscreen video decoders even on WebView2 versions without native media lazy loading.
function ClipPreview({ src }: { src: string }) {
  const ref = useRef<HTMLSpanElement>(null);
  const [near, setNear] = useState(false);
  useEffect(() => {
    const observer = new IntersectionObserver(([entry]) => setNear(entry.isIntersecting), { rootMargin: '120px' });
    observer.observe(ref.current!);
    return () => observer.disconnect();
  }, []);
  return <span ref={ref} className="album-preview">{near && <video src={src} muted preload="metadata" />}</span>;
}

export function CaptureSection() {
  const { config, boot, patch, setRecorder, toast } = useApp();
  const { t } = useI18n();
  const rec = boot.recorder;
  const r = config.recorder;
  const { install, progressFor } = useToolInstall();
  const ffProgress = progressFor('ffmpeg');
  const [media, setMedia] = useState<MediaItem[]>([]);
  const [viewer, setViewer] = useState<MediaItem | null>(null);

  const reload = () => rpc<MediaItem[]>('media.list').then(setMedia).catch(() => {});
  useEffect(() => { reload(); }, [rec.lastSavedFile]);

  const shot = async () => {
    try {
      const res = await rpc<{ file: string | null; status: RecorderStatus }>('recorder.screenshot');
      if (res?.status) setRecorder(res.status);
      toast(res?.file ? t('app.screenshotSaved') : t('qm.screenshotFailed'), res?.file ? 'success' : 'error');
      reload();
    } catch (e: any) { toast(t('cap.screenshotFail', { msg: e?.message ?? '' }), 'error'); }
  };
  const setRec = (p: Promise<RecorderStatus>) => p.then((s) => { if (s) setRecorder(s); }).catch((e: any) => toast(t('cap.recFail', { msg: e?.message ?? '' }), 'error'));

  return (
    <div className="sys-section" data-section="capture">
      {!rec.ffmpegAvailable && (
        <div className="hw-banner" role="status">
          <span>{t('cap.ffmpegBanner')}</span>
          <button type="button" className="sys-btn" data-tone="primary" aria-disabled={!!ffProgress || undefined} onClick={() => { if (!ffProgress) install('ffmpeg'); }}>
            {ffProgress ? (ffProgress.percent >= 0 ? `${ffProgress.percent}%` : ffProgress.message) : t('cap.installFfmpeg')}
          </button>
          {ffProgress && ffProgress.percent >= 0 && (
            <span className="sys-progress"><span style={{ width: `${ffProgress.percent}%` }} /></span>
          )}
        </div>
      )}

      <Group title={t('cap.nowGroup')}>
        <Action label={t('cap.screenshot')} sub={r.hotkeys?.Screenshot} onClick={shot} />
        <Action
          label={rec.isRecording ? t('cap.recordingDur', { dur: fmtDur(rec.elapsedSeconds) }) : t('cap.startRecord')}
          sub={rec.isRecording ? t('cap.stopRecordSub') : rec.ffmpegAvailable ? r.hotkeys?.RecordToggle : t('cap.needFfmpegSub')}
          tone={rec.isRecording ? 'danger' : undefined}
          disabled={!rec.ffmpegAvailable}
          onClick={() => setRec(rpc<RecorderStatus>('recorder.toggleRecord'))}
        >
          {rec.isRecording ? t('common.stop') : '›'}
        </Action>
        <Toggle
          label={t('cap.replayBuffer')}
          sub={t('cap.replayBufferSub', { s: r.replayDurationSeconds })}
          checked={rec.isReplayActive}
          disabled={!rec.ffmpegAvailable}
          onChange={(v) => setRec(rpc<RecorderStatus>('recorder.setReplay', { enabled: v }))}
        />
        {rec.isReplayActive && (
          <Action
            label={t('cap.saveReplay')}
            sub={r.hotkeys?.SaveReplay}
            onClick={async () => {
              try {
                const res = await rpc<{ file: string | null; status: RecorderStatus }>('recorder.saveReplay');
                if (res?.status) setRecorder(res.status);
                toast(res?.file ? t('qm.replaySaved') : t('qm.replayEmpty'), res?.file ? 'success' : 'error');
                reload();
              } catch (e: any) { toast(t('cap.replayFailDetail', { msg: e?.message ?? '' }), 'error'); }
            }}
          />
        )}
        {rec.lastError && <p className="sys-note sys-note-error">{rec.lastError}</p>}
      </Group>

      <Group title={t('cap.albumGroup')}>
        {media.length === 0 ? (
          <p className="sys-empty">{t('cap.albumEmpty')}</p>
        ) : (
          <div className="album-grid">
            {media.slice(0, 48).map((m) => (
              <button key={m.id} type="button" className="album-item" onClick={() => setViewer(m)} aria-label={`${m.gameFolder} ${t(m.type === 'video' ? 'cap.video' : 'cap.photo')}`}>
                {m.type === 'video' ? <ClipPreview src={m.mediaUrl} /> : <img src={m.mediaUrl} alt="" loading="lazy" decoding="async" />}
                {m.type === 'video' && <span className="album-badge"><Play /></span>}
                <span className="album-caption">{m.gameFolder}</span>
              </button>
            ))}
          </div>
        )}
      </Group>

      <Group title={t('cap.settingsGroup')}>
        <Choice label={t('cap.fps')} value={r.videoFps} options={[{ v: 30, l: '30fps' }, { v: 60, l: '60fps' }]} onChange={(v) => patch('recorder.setConfig', { videoFps: v })} />
        <Choice
          label={t('cap.quality')}
          value={r.bitrateMbps}
          options={[{ v: 8, l: t('cap.qualityMedium') }, { v: 16, l: t('cap.qualityHigh') }, { v: 30, l: t('cap.qualityUltra') }]}
          onChange={(v) => patch('recorder.setConfig', { bitrateMbps: v })}
        />
        <Choice
          label={t('cap.encoder')}
          sub={rec.activeEncoder ? t('cap.encoderActive', { enc: rec.activeEncoder }) : undefined}
          value={r.encoderPreference}
          options={[{ v: 'auto', l: t('common.auto') }, { v: 'amf', l: 'AMD' }, { v: 'qsv', l: 'Intel' }, { v: 'x264', l: 'CPU' }]}
          onChange={(v) => patch('recorder.setConfig', { encoderPreference: v })}
        />
        <Toggle label={t('cap.recordAudio')} checked={r.recordSystemAudio} onChange={(v) => patch('recorder.setConfig', { recordSystemAudio: v })} />
        <Choice
          label={t('cap.replayLength')}
          value={r.replayDurationSeconds}
          options={[{ v: 15, l: t('cap.sec15') }, { v: 30, l: t('cap.sec30') }, { v: 60, l: t('cap.min1') }, { v: 120, l: t('cap.min2') }]}
          onChange={(v) => patch('recorder.setConfig', { replayDurationSeconds: v })}
        />
      </Group>

      {viewer && <MediaViewer item={viewer} onClose={() => setViewer(null)} onDeleted={() => { setViewer(null); reload(); }} />}
    </div>
  );
}

function MediaViewer({ item, onClose, onDeleted }: { item: MediaItem; onClose: () => void; onDeleted: () => void }) {
  const { toast } = useApp();
  const { locale, t } = useI18n();
  const [armed, setArmed] = useState(false);
  const fail = (what: string) => (e: any) => toast(`${what}. ${e?.message ?? ''}`, 'error');
  useRestoreFocus();
  useNavHandler((k) => {
    if (k === 'b') { onClose(); return true; }
    return false;
  });
  return (
    <div className="media-viewer" role="dialog" aria-modal="true" aria-label={t('cap.viewerAria')} data-nav-root onClick={onClose}>
      <div className="media-viewer-body" onClick={(e) => e.stopPropagation()}>
        {item.type === 'video' ? <video src={item.mediaUrl} controls autoPlay /> : <img src={item.mediaUrl} alt="" />}
        <div className="media-viewer-bar">
          <span className="media-viewer-title">{item.gameFolder} · {new Date(item.createdAtIso).toLocaleString(locale === 'ko' ? 'ko-KR' : 'en-US')}</span>
          <Btn onClick={() => rpc('media.share', { paths: [item.fullPath], quickShare: false }).catch(() => {})}><Share2 /> {t('cap.share')}</Btn>
          {item.type === 'image' && (
            <Btn onClick={() => rpc('media.copy', { path: item.fullPath }).then(() => toast(t('cap.copied'))).catch(fail(t('cap.copyFail')))}><Copy /> {t('cap.copy')}</Btn>
          )}
          <Btn onClick={() => rpc('media.reveal', { path: item.fullPath }).catch(fail(t('cap.folderFail')))}><FolderOpen /> {t('cap.folder')}</Btn>
          <Btn tone="danger" onClick={() => {
            if (!armed) { setArmed(true); window.setTimeout(() => setArmed(false), 3000); return; }
            rpc('media.delete', { paths: [item.fullPath] }).then(() => { toast(t('cap.movedToTrash')); onDeleted(); }).catch(fail(t('cap.deleteFail')));
          }}><Trash2 /> {armed ? t('cap.deleteConfirm') : t('common.delete')}</Btn>
          <Btn onClick={onClose} title={t('common.close')}><X /></Btn>
        </div>
      </div>
    </div>
  );
}
