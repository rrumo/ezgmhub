import { Component, lazy, Suspense, type ReactNode } from 'react';
import { tGlobal } from '../i18n';
import type { SectionId } from '../types';

const loadBodies = () => import('./bodies');
let Bodies = lazy(loadBodies);
const loadOptions = () => import('./GameOptions');
export const LazyGameOptions = lazy(() => loadOptions().then((m) => ({ default: m.GameOptions })));

export function prefetchSections() {
  loadBodies().catch(() => {});
  loadOptions().catch(() => {});
}

class ChunkBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false };
  static getDerivedStateFromError() { return { failed: true }; }
  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <div className="sys-group">
        <button
          type="button"
          className="sys-row sys-row-action"
          onClick={() => { Bodies = lazy(loadBodies); this.setState({ failed: false }); }}
        >
          <span className="sys-row-text">
            <span className="sys-label">{tGlobal('sec.chunkFailed')}</span>
            <span className="sys-sub">{tGlobal('sec.chunkRetry')}</span>
          </span>
        </button>
      </div>
    );
  }
}

export function SectionBody({ id }: { id: SectionId }) {
  return (
    <ChunkBoundary>
      <Suspense fallback={<div className="sec-loading" aria-hidden />}>
        <Bodies id={id} />
      </Suspense>
    </ChunkBoundary>
  );
}
