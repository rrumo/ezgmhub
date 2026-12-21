import { useEffect, useState } from 'react';
import { rpc } from '../bridge';
import { useI18n } from '../i18n';
import { useApp } from '../store';
import type { PlayStatsSummary } from '../types';
import { Group } from './controls';
import { GameArt, minutesText } from '../themes/common';

export function StatsSection() {
  const { boot, games, setPlayStats } = useApp();
  const { locale, t } = useI18n();
  const [stats, setStats] = useState<PlayStatsSummary>(boot.playStats);
  useEffect(() => {
    rpc<PlayStatsSummary>('stats.getSummary').then((s) => { if (s?.daily7Days) { setStats(s); setPlayStats(s); } }).catch(() => {});
  }, []);
  const days = stats.daily7Days ?? [];
  const max = Math.max(30, ...days.map((d) => d.minutes || 0));

  return (
    <div className="sys-section" data-section="stats">
      <div className="stats-hero">
        <div><span className="stats-big">{minutesText(stats.totalMinutes7Days, locale)}</span><span className="stats-cap">{t('stats.last7Days')}</span></div>
        <div><span className="stats-big">{t('stats.streakDays', { n: stats.streakDays })}</span><span className="stats-cap">{t('stats.streak')}</span></div>
        <div><span className="stats-big">{stats.favoriteGenre || '—'}</span><span className="stats-cap">{t('stats.topGenre')}</span></div>
      </div>

      <Group title={t('stats.last7Days')}>
        <div className="stats-bars" role="img" aria-label={t('stats.chartAria')}>
          {days.map((d) => (
            <div key={d.dateKey} className="stats-bar">
              <span className="stats-bar-fill" style={{ height: `${(d.minutes / max) * 100}%` }} title={minutesText(d.minutes, locale)} />
              <span className="stats-bar-label">{d.label}</span>
            </div>
          ))}
        </div>
      </Group>

      <Group title={t('stats.mostPlayed')}>
        {(stats.topGames ?? []).length === 0 ? (
          <p className="sys-empty">{t('stats.empty')}</p>
        ) : (
          stats.topGames.map((g, i) => {
            const game = games.find((x) => x.id === g.id);
            return (
              <div key={g.id} className="sys-row sys-row-info stats-top">
                <span className="stats-rank">{i + 1}</span>
                {game ? <GameArt game={game} kind="header" className="stats-thumb" /> : <span className="stats-thumb" />}
                <span className="sys-row-text"><span className="sys-label">{g.title}</span><span className="sys-sub">{g.genres}</span></span>
                <span className="sys-info-val">{minutesText(g.minutes, locale)}</span>
              </div>
            );
          })
        )}
      </Group>
    </div>
  );
}
